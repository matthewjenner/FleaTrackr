using System.Collections.Concurrent;
using FleaTrackr.Core;
using FleaTrackr.Core.Market;
using FleaTrackr.Core.Models;

namespace FleaTrackr.App.Services;

/// <summary>An item selling far above its normal price, and the quests that take it.</summary>
public sealed record FarmSpike(Item Item, SpikeSignal Signal, IReadOnlyList<string> Quests);

/// <summary>The outcome of one scan of the barter and food/drink market.</summary>
public sealed record FarmScanResult(
    GameMode Mode, DateTimeOffset At, int ItemsChecked, int ItemsWithHistory, IReadOnlyList<FarmSpike> Spikes);

/// <summary>Progress while building price history (the first scan fetches every item's history).</summary>
public sealed record FarmScanProgress(GameMode Mode, int Done, int Total);

/// <summary>
/// Watches flea-tradeable barter items and food/drink for prices far above normal - the sign that
/// a quest or event has created demand worth farming for (as with PAID and WD-40 in October 2026).
///
/// Each item's normal price comes from its price history, refreshed every
/// <c>historyRefresh</c> (the history itself only gains a reading every ~2 hours). The current price
/// comes from the item snapshot the API client already keeps fresh, so checks between history
/// refreshes cost one conditional request. History fetches are spaced by <c>requestGap</c> - about
/// 340 items, a few requests a minute - to stay a good citizen of the free API. The verdict is
/// <see cref="SpikeDetector"/>'s (pure, in Core).
///
/// <see cref="SpikeDetected"/> fires once per spike (remembered across restarts by
/// <see cref="FarmAlertStore"/>); a spike only counts as over after going unflagged for 12 hours. Events fire off the UI thread; subscribers marshal themselves.
/// <see cref="ScanAsync"/> runs exactly one cycle and is what the tests drive.
/// </summary>
public sealed class FarmScanner : IDisposable
{
    /// <summary>The item types watched: barter items, and food and drink.</summary>
    public static readonly IReadOnlySet<string> WatchedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "barter",
        "provisions",
    };

    private const int PageSize = 1000;

    /// <summary>
    /// How long an item must go unflagged before its spike counts as over, so a price hovering
    /// around the threshold does not notify on every dip.
    /// </summary>
    private static readonly TimeSpan SpikeEndsAfter = TimeSpan.FromHours(12);

    private sealed record History(IReadOnlyList<PriceReading> Readings, DateTimeOffset FetchedAt);

    private readonly ITarkovApi _api;
    private readonly Func<GameMode> _mode;
    private readonly Func<AppSettings> _settings;
    private readonly FarmAlertStore? _store;
    private readonly TimeProvider _time;
    private readonly TimeSpan _checkInterval;
    private readonly TimeSpan _historyRefresh;
    private readonly TimeSpan _requestGap;
    private readonly ConcurrentDictionary<string, History> _histories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _notified; // key -> last time flagged
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public FarmScanner(ITarkovApi api, Func<GameMode> mode, Func<AppSettings> settings,
        FarmAlertStore? store = null, TimeProvider? time = null,
        TimeSpan? checkInterval = null, TimeSpan? historyRefresh = null, TimeSpan? requestGap = null)
    {
        _api = api;
        _mode = mode;
        _settings = settings;
        _store = store;
        _time = time ?? TimeProvider.System;
        _checkInterval = checkInterval ?? TimeSpan.FromMinutes(10);
        _historyRefresh = historyRefresh ?? TimeSpan.FromHours(2);
        _requestGap = requestGap ?? TimeSpan.FromMilliseconds(300);
        _notified = store?.Load() ?? [];
    }

    /// <summary>A scan finished. Fired off the UI thread.</summary>
    public event Action<FarmScanResult>? Scanned;

    /// <summary>Price-history building progress. Fired off the UI thread.</summary>
    public event Action<FarmScanProgress>? Progress;

    /// <summary>A spike was found that the user has not been told about yet. Fired off the UI thread.</summary>
    public event Action<FarmSpike>? SpikeDetected;

    /// <summary>The most recent scan result, or null before the first scan completes.</summary>
    public FarmScanResult? Latest { get; private set; }

    /// <summary>The rules in force: the defaults with the user's multiple from Settings.</summary>
    public SpikeRules Rules => SpikeRules.Default with { Multiple = _settings().FarmSpikeMultiple };

    /// <summary>Starts the background loop (scans now, then every check interval). Idempotent.</summary>
    public void Start() => _loop ??= Task.Run(() => RunLoopAsync(_cts.Token));

    /// <summary>Asks the loop to scan now rather than at the next interval (e.g. after a mode or setting change).</summary>
    public void ScanSoon()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ScanAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // A failed scan (API down, network blip) is retried at the next interval.
            }

            try
            {
                await _wake.WaitAsync(_checkInterval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Runs one scan of the current economy: refresh stale histories, then check every watched item.</summary>
    public async Task<FarmScanResult> ScanAsync(CancellationToken ct = default)
    {
        await _scanGate.WaitAsync(ct);
        try
        {
            GameMode mode = _mode();
            List<Item> watched = await LoadWatchedItemsAsync(mode, ct);

            await RefreshHistoriesAsync(mode, watched, ct);

            IReadOnlyDictionary<string, IReadOnlyList<string>> quests;
            try
            {
                quests = await _api.GetQuestDemandAsync(mode, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                quests = new Dictionary<string, IReadOnlyList<string>>(); // quests are context, not essential
            }

            DateTimeOffset now = _time.GetUtcNow();
            SpikeRules rules = Rules;
            var spikes = new List<FarmSpike>();
            int withHistory = 0;
            foreach (Item item in watched)
            {
                if (!_histories.TryGetValue(Key(mode, item.Id), out History? history)) continue;
                withHistory++;

                SpikeSignal? signal = SpikeDetector.Detect(history.Readings, LiveReading(item, now), now, rules);
                if (signal is not null)
                    spikes.Add(new FarmSpike(item, signal, quests.GetValueOrDefault(item.Id) ?? []));
            }

            spikes.Sort((a, b) => b.Signal.Multiple.CompareTo(a.Signal.Multiple));
            var result = new FarmScanResult(mode, now, watched.Count, withHistory, spikes);
            Latest = result;

            List<FarmSpike> fresh = UpdateNotified(mode, spikes, now);
            Scanned?.Invoke(result);
            foreach (FarmSpike spike in fresh) SpikeDetected?.Invoke(spike);
            return result;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async Task<List<Item>> LoadWatchedItemsAsync(GameMode mode, CancellationToken ct)
    {
        var watched = new List<Item>();
        for (int offset = 0; ; offset += PageSize)
        {
            IReadOnlyList<Item> page = await _api.GetItemsPageAsync(PageSize, offset, mode, ct);
            watched.AddRange(page.Where(IsWatched));
            if (page.Count < PageSize) break;
        }
        return watched;
    }

    /// <summary>A barter or food/drink item that can be sold on the flea market right now.</summary>
    private static bool IsWatched(Item item) =>
        item.FleaSell is not null && item.Types.Any(WatchedTypes.Contains);

    private async Task RefreshHistoriesAsync(GameMode mode, List<Item> watched, CancellationToken ct)
    {
        DateTimeOffset now = _time.GetUtcNow();
        List<Item> stale = watched
            .Where(i => !_histories.TryGetValue(Key(mode, i.Id), out History? h) || now - h.FetchedAt >= _historyRefresh)
            .ToList();
        if (stale.Count == 0) return;

        SpikeRules rules = Rules;
        int days = rules.BaselineDays + rules.BaselineSkipDays + 3;
        for (int i = 0; i < stale.Count; i++)
        {
            Item item = stale[i];
            try
            {
                IReadOnlyList<HistoricalPricePoint> points = await _api.GetPriceHistoryAsync(item.Id, days, mode, ct);
                _histories[Key(mode, item.Id)] = new History(
                    points.Select(p => new PriceReading(p.Timestamp, p.PriceMin, p.OfferCount)).ToList(),
                    _time.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep any older copy; this item is retried on the next refresh.
            }

            if ((i + 1) % 10 == 0 || i == stale.Count - 1)
                Progress?.Invoke(new FarmScanProgress(mode, i + 1, stale.Count));
            if (i < stale.Count - 1 && _requestGap > TimeSpan.Zero)
                await Task.Delay(_requestGap, _time, ct);
        }
    }

    /// <summary>The item's current market from the live snapshot: lowest listing and offer count.</summary>
    private static PriceReading? LiveReading(Item item, DateTimeOffset now)
    {
        int? price = item.FleaSell?.PriceRub ?? item.LastLowPrice;
        if (price is not > 0) return null;
        DateTimeOffset at = item.Updated is { } updated && updated <= now ? updated : now;
        return new PriceReading(at, price.Value, item.LastOfferCount);
    }

    /// <summary>
    /// Records which spikes are running for <paramref name="mode"/> and returns the ones not notified
    /// before. A spike unflagged for <see cref="SpikeEndsAfter"/> is forgotten, so a later spike on
    /// the same item notifies again - but a brief dip does not.
    /// </summary>
    private List<FarmSpike> UpdateNotified(GameMode mode, List<FarmSpike> spikes, DateTimeOffset now)
    {
        string prefix = mode.ToApiValue() + ":";
        var fresh = new List<FarmSpike>();
        lock (_notified)
        {
            foreach (FarmSpike spike in spikes)
            {
                string key = Key(mode, spike.Item.Id);
                if (!_notified.ContainsKey(key)) fresh.Add(spike);
                _notified[key] = now;
            }

            List<string> ended = _notified
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && now - kv.Value >= SpikeEndsAfter)
                .Select(kv => kv.Key)
                .ToList();
            foreach (string key in ended) _notified.Remove(key);

            try
            {
                _store?.Save(_notified);
            }
            catch
            {
                // Failing to persist only risks a repeated notification after a restart.
            }
        }
        return fresh;
    }

    private static string Key(GameMode mode, string itemId) => $"{mode.ToApiValue()}:{itemId}";

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Shutting down - a loop that does not stop in time is abandoned.
        }
        _cts.Dispose();
    }
}
