using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleaTrackr.App.Services;
using FleaTrackr.Core;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// Backs the Search tab: a debounced item search against the tarkov.dev API, a results list, and a
/// detail pane (price breakdown, icon, and a price-history sparkline) for the selected item. Re-runs
/// the active search and reloads the open item whenever the app-wide PVP/PVE mode changes.
/// </summary>
public sealed partial class SearchViewModel : ViewModelBase
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(300);

    private const string PriceFormatDash = "-";

    private readonly ITarkovApi _api;
    private readonly Func<GameMode> _mode;
    private readonly WatchlistService? _watchlist;
    private readonly Func<AppSettings> _settings;
    private CancellationTokenSource? _searchCts;
    private List<string> _apiOrder = [];

    /// <summary>Production constructor: wires to the app's API, PVP/PVE toggle, and watchlist.</summary>
    public SearchViewModel(AppHost host)
        : this(host.Api, () => host.GameMode, host.Watchlist, () => host.Settings)
    {
        host.GameModeChanged += _ => OnGameModeChanged();
        host.SettingsChanged += _ => SweetSpot.Recompute();
    }

    /// <summary>Core constructor, injectable for tests (fake API + fixed mode; watchlist optional).</summary>
    public SearchViewModel(ITarkovApi api, Func<GameMode> mode,
        WatchlistService? watchlist = null, Func<AppSettings>? settings = null)
    {
        _api = api;
        _mode = mode;
        _watchlist = watchlist;
        _settings = settings ?? (() => new AppSettings());
        SweetSpot = new SweetSpotViewModel(_settings);
        if (_watchlist is not null)
        {
            _watchlist.Added += _ => RefreshWatchState();
            _watchlist.Removed += _ => RefreshWatchState();
        }
    }

    public ObservableCollection<ItemRowViewModel> Results { get; } = [];

    /// <summary>The sweet-spot listing price calculator for the selected item.</summary>
    public SweetSpotViewModel SweetSpot { get; }

    public IReadOnlyList<SearchSortOption> SortOptions => SearchSortOption.All;

    [ObservableProperty]
    private SearchSortOption _selectedSort = SearchSortOption.All[0];

    partial void OnSelectedSortChanged(SearchSortOption value) => ApplySort();

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    private ItemRowViewModel? _selectedResult;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private IReadOnlyList<int>? _sparklinePoints;

    /// <summary>Chart summary labels for the selected range (high, low, and latest price).</summary>
    [ObservableProperty] private string _chartHighText = PriceFormatDash;
    [ObservableProperty] private string _chartLowText = PriceFormatDash;
    [ObservableProperty] private string _chartLastText = PriceFormatDash;

    public IReadOnlyList<HistoryRange> HistoryRanges => HistoryRange.All;

    [ObservableProperty]
    private HistoryRange _selectedHistoryRange = HistoryRange.All[0];

    partial void OnSelectedHistoryRangeChanged(HistoryRange value)
    {
        if (SelectedResult is { } row) _ = LoadHistoryAsync(row);
    }

    [ObservableProperty]
    private Bitmap? _selectedIcon;

    /// <summary>True once a search has run and returned nothing, to show an empty-state hint.</summary>
    [ObservableProperty]
    private bool _isEmptyResult;

    /// <summary>Text for the Add-to-Watchlist button, reflecting whether the item is already watched.</summary>
    [ObservableProperty]
    private string _addToWatchlistText = "Add to watchlist";

    /// <summary>Whether the selected item can be added (a selection exists and is not already watched).</summary>
    [ObservableProperty]
    private bool _canAddToWatchlist;

    partial void OnQueryChanged(string value) => _ = DebouncedSearchAsync(value);

    /// <summary>Set when the selected item requires a higher flea level than the player has.</summary>
    [ObservableProperty]
    private string? _fleaLockText;

    partial void OnSelectedResultChanged(ItemRowViewModel? value)
    {
        _ = LoadDetailAsync(value);
        RefreshWatchState();
        UpdateFleaLock(value);
        SweetSpot.LoadItem(value?.Item);
    }

    private void UpdateFleaLock(ItemRowViewModel? row)
    {
        int? required = row?.Item.MinLevelForFlea;
        int playerLevel = _settings().PlayerFleaLevel;
        FleaLockText = required is { } r && r > playerLevel
            ? $"Locked: needs character level {r} to trade on the flea market (your level is set to {playerLevel} in Settings)"
            : null;
    }

    private void RefreshWatchState()
    {
        string? id = SelectedResult?.Item.Id;
        bool watched = id is not null && _watchlist?.IsWatched(id) == true;
        CanAddToWatchlist = _watchlist is not null && id is not null && !watched;
        AddToWatchlistText = watched ? "On your watchlist" : "Add to watchlist";
    }

    [RelayCommand]
    private void AddToWatchlist()
    {
        if (SelectedResult is { } row && _watchlist is not null && !_watchlist.IsWatched(row.Item.Id))
            _watchlist.AddFromItem(row.Item, _settings().DefaultRefreshSeconds);
        RefreshWatchState();
    }

    private async Task DebouncedSearchAsync(string query)
    {
        // Cancel any in-flight/pending search; only the latest keystroke should hit the API.
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        if (string.IsNullOrWhiteSpace(query))
        {
            Results.Clear();
            IsEmptyResult = false;
            StatusMessage = null;
            return;
        }

        try
        {
            await Task.Delay(DebounceDelay, cts.Token);
            await RunSearchAsync(query, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer query - ignore.
        }
    }

    private string? _pendingSelectId;

    /// <summary>Restores the last search query and (best-effort) selection from a previous session.</summary>
    public void RestoreSession(string query, string? selectedId)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        _pendingSelectId = selectedId;
        Query = query; // triggers a debounced search; selection is applied once results load
    }

    /// <summary>
    /// Searches for <paramref name="item"/> by name and selects it once results arrive (or at once
    /// if it is already in the list). Used by other tabs to open an item here.
    /// </summary>
    public void ShowItem(Item item)
    {
        if (Results.FirstOrDefault(r => r.Item.Id == item.Id) is { } row)
        {
            SelectedResult = row;
            return;
        }

        _pendingSelectId = item.Id;
        if (Query == item.Name) _ = DebouncedSearchAsync(Query);
        else Query = item.Name; // triggers the search; the pending selection is applied on results
    }

    /// <summary>Runs the search for the current <see cref="Query"/> immediately (no debounce).</summary>
    public Task SearchAsync(CancellationToken ct = default) => RunSearchAsync(Query, ct);

    private async Task RunSearchAsync(string query, CancellationToken ct)
    {
        IsBusy = true;
        StatusMessage = null;
        try
        {
            IReadOnlyList<Item> items = await _api.SearchItemsAsync(query, _mode(), limit: 30, ct);
            ct.ThrowIfCancellationRequested();

            Results.Clear();
            _apiOrder = items.Select(i => i.Id).ToList();
            foreach (Item item in items)
                Results.Add(new ItemRowViewModel(item));

            ApplySort();
            IsEmptyResult = Results.Count == 0;

            // Reapply a restored selection once its row exists.
            if (_pendingSelectId is { } id)
            {
                SelectedResult = Results.FirstOrDefault(r => r.Item.Id == id);
                _pendingSelectId = null;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Search failed: {ex.Message}";
        }
        finally
        {
            if (_searchCts?.IsCancellationRequested != true)
                IsBusy = false;
        }
    }

    private async Task LoadDetailAsync(ItemRowViewModel? row)
    {
        SelectedIcon = null;
        if (row is null)
        {
            ClearChart();
            return;
        }

        // Icon, fee rates, and history are independent; load each, tolerating failure of any.
        SelectedIcon = await ImageLoader.LoadAsync(row.IconLink);
        await LoadFeeRatesAsync();
        await LoadHistoryAsync(row);
    }

    /// <summary>Gives the sweet-spot calculator the live fee rates for the current economy.</summary>
    private async Task LoadFeeRatesAsync()
    {
        try
        {
            SweetSpot.Rates = await _api.GetFleaFeeRatesAsync(_mode());
        }
        catch
        {
            // Keep the previous (or last-known) rates; the item data itself already loaded.
        }
    }

    private async Task LoadHistoryAsync(ItemRowViewModel row)
    {
        try
        {
            IReadOnlyList<HistoricalPricePoint> history =
                await _api.GetPriceHistoryAsync(row.Item.Id, SelectedHistoryRange.Days, _mode());

            if (history.Count == 0)
            {
                ClearChart();
                return;
            }

            List<int> prices = history.Select(p => p.Price).ToList();
            SparklinePoints = prices;
            ChartHighText = PriceFormat.Rub(prices.Max());
            ChartLowText = PriceFormat.Rub(prices.Min());
            ChartLastText = PriceFormat.Rub(prices[^1]);
        }
        catch
        {
            // A missing history just means no chart - not an error worth surfacing.
            ClearChart();
        }
    }

    private void ClearChart()
    {
        SparklinePoints = null;
        ChartHighText = ChartLowText = ChartLastText = PriceFormatDash;
    }

    /// <summary>Reorders <see cref="Results"/> in place per the selected sort, preserving selection.</summary>
    private void ApplySort()
    {
        if (Results.Count < 2) return;

        static int FleaValue(ItemRowViewModel r) => r.Item.FleaSell?.PriceRub ?? r.Item.LastLowPrice ?? 0;

        List<ItemRowViewModel> ordered = SelectedSort.Sort switch
        {
            SearchSort.PriceHighToLow => Results.OrderByDescending(FleaValue).ToList(),
            SearchSort.ChangeHighToLow => Results.OrderByDescending(r => r.ChangeValue).ToList(),
            SearchSort.NameAToZ => Results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            // Relevance: restore the order the API returned.
            _ => Results.OrderBy(r => _apiOrder.IndexOf(r.Item.Id)).ToList(),
        };

        // Move rows into their new positions (Move keeps the selected item selected).
        for (int i = 0; i < ordered.Count; i++)
        {
            int current = Results.IndexOf(ordered[i]);
            if (current != i) Results.Move(current, i);
        }
    }

    private void OnGameModeChanged()
    {
        // Reprice the current results and the open detail for the newly selected economy.
        if (!string.IsNullOrWhiteSpace(Query))
            _ = DebouncedSearchAsync(Query);
        if (SelectedResult is { } row)
            _ = LoadDetailAsync(row);
    }

    [RelayCommand]
    private void OpenWiki()
    {
        string? url = SelectedResult?.WikiLink;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            StatusMessage = "Could not open the wiki link.";
        }
    }
}
