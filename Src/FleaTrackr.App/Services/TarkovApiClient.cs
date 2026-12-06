using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FleaTrackr.Core;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.Services;

/// <summary>
/// The live <see cref="ITarkovApi"/> implementation over the tarkov.dev JSON API
/// (<c>https://json.tarkov.dev</c>). tarkov.dev put its GraphQL API into maintenance mode and points
/// clients here instead.
///
/// The JSON API serves whole datasets per game mode via plain GETs rather than per-query results,
/// so this client keeps an in-memory <b>snapshot</b>: the full item list (with flea and trader
/// prices) plus the English names for items and traders. Search, id lookups, watchlist batches, and
/// Flip Finder pages are all answered from it. The snapshot is revalidated at most once per
/// <c>cacheTtl</c> with a conditional GET (<c>If-None-Match</c>), which costs an empty 304 when
/// nothing changed; names, traders, barters, and crafts change rarely and are revalidated less
/// often. Concurrent callers share one load. HTTP 429 / transient 5xx are retried with exponential
/// backoff, as before.
/// </summary>
public sealed class TarkovApiClient : ITarkovApi, IDisposable
{
    private const string BaseUrl = "https://json.tarkov.dev/";
    private const int MaxRetries = 4;

    /// <summary>Datasets that rarely change (names, traders, stations, barters, crafts).</summary>
    private static readonly TimeSpan SlowTtl = TimeSpan.FromMinutes(10);

    /// <summary>Price history is per item and only grows; reuse it across chart range switches.</summary>
    private static readonly TimeSpan HistoryTtl = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeSpan _ttl;
    private readonly TimeProvider _time;

    // One gate for all loads: callers arriving mid-load wait for it and then reuse its result.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Resource> _resources = new(StringComparer.Ordinal);
    private readonly Dictionary<GameMode, Market> _markets = [];
    private readonly Dictionary<GameMode, Trades> _trades = [];

    /// <param name="http">Shared HttpClient; if null one is created (with response decompression) and owned here.</param>
    /// <param name="cacheTtl">How long the item snapshot is used before it is revalidated. Default 15s.</param>
    /// <param name="time">Clock, injectable for tests. Defaults to the system clock.</param>
    public TarkovApiClient(HttpClient? http = null, TimeSpan? cacheTtl = null, TimeProvider? time = null)
    {
        _ownsHttp = http is null;
        _http = http ?? CreateHttpClient();
        _ttl = cacheTtl ?? TimeSpan.FromSeconds(15);
        _time = time ?? TimeProvider.System;
    }

    private static HttpClient CreateHttpClient()
    {
        // The full item list is ~17 MB of JSON but ~1.4 MB brotli-compressed on the wire.
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FleaTrackr", AppVersion.Display.TrimStart('v')));
        return http;
    }

    public async Task<IReadOnlyList<Item>> SearchItemsAsync(
        string query, GameMode mode, int limit = 20, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        Market market = await GetMarketAsync(mode, ct);

        // Same rule the GraphQL API used: case-insensitive substring of the name or short name.
        string needle = query.Trim();
        return market.Items
            .Where(i => i.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        || i.ShortName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Take(Math.Max(0, limit))
            .ToList();
    }

    public async Task<Item?> GetItemAsync(string id, GameMode mode, CancellationToken ct = default)
    {
        Market market = await GetMarketAsync(mode, ct);
        return market.ById.GetValueOrDefault(id);
    }

    public async Task<IReadOnlyList<Item>> GetItemsByIdsAsync(
        IReadOnlyList<string> ids, GameMode mode, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        Market market = await GetMarketAsync(mode, ct);
        return ids.Select(id => market.ById.GetValueOrDefault(id)).OfType<Item>().ToList();
    }

    public async Task<IReadOnlyList<Item>> GetItemsPageAsync(
        int limit, int offset, GameMode mode, CancellationToken ct = default)
    {
        Market market = await GetMarketAsync(mode, ct);
        return market.Items.Skip(Math.Max(0, offset)).Take(Math.Max(0, limit)).ToList();
    }

    public async Task<FleaFeeRates> GetFleaFeeRatesAsync(GameMode mode, CancellationToken ct = default)
    {
        Market market = await GetMarketAsync(mode, ct);
        return market.FeeRates;
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetQuestDemandAsync(
        GameMode mode, CancellationToken ct = default)
    {
        string m = mode.ToApiValue();
        await _gate.WaitAsync(ct);
        try
        {
            Task<Fetched<Envelope<TasksPayload>>> tasks = GetResourceAsync<Envelope<TasksPayload>>($"{m}/tasks", SlowTtl, ct);
            Task<Fetched<Envelope<Dictionary<string, string>>>> names =
                GetResourceAsync<Envelope<Dictionary<string, string>>>($"{m}/tasks_en", SlowTtl, ct);
            await Task.WhenAll(tasks, names);
            return TarkovDataMapper.ToQuestDemand(tasks.Result.Value?.Data?.Tasks, names.Result.Value?.Data);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ItemTrades> GetItemTradesAsync(string id, GameMode mode, CancellationToken ct = default)
    {
        Trades trades = await GetTradesAsync(mode, ct);
        return new ItemTrades(
            trades.BartersFor.GetValueOrDefault(id) ?? [],
            trades.CraftsFor.GetValueOrDefault(id) ?? [],
            trades.BartersUsing.GetValueOrDefault(id) ?? [],
            trades.CraftsUsing.GetValueOrDefault(id) ?? []);
    }

    public async Task<IReadOnlyList<HistoricalPricePoint>> GetPriceHistoryAsync(
        string id, int days, GameMode mode, CancellationToken ct = default)
    {
        // The endpoint returns the item's whole history; trim to the requested window here.
        Fetched<Envelope<List<HistPointDto>>> fetched;
        await _gate.WaitAsync(ct);
        try
        {
            fetched = await GetResourceAsync<Envelope<List<HistPointDto>>>(
                $"{mode.ToApiValue()}/prices/{Uri.EscapeDataString(id)}", HistoryTtl, ct, notFoundIsEmpty: true);
        }
        finally
        {
            _gate.Release();
        }

        DateTimeOffset cutoff = _time.GetUtcNow() - TimeSpan.FromDays(days);
        return (fetched.Value?.Data ?? [])
            .Select(p => p.ToModel())
            .Where(p => p.Timestamp >= cutoff)
            .OrderBy(p => p.Timestamp)
            .ToList();
    }

    // ---- Snapshots ----

    /// <summary>All items for one game mode, with names resolved and flea/trader offers attached, plus the live fee rates.</summary>
    private sealed record Market(
        IReadOnlyList<Item> Items, IReadOnlyDictionary<string, Item> ById, FleaFeeRates FeeRates, string Versions);

    /// <summary>Barters and crafts indexed by the item they produce and the items they consume.</summary>
    private sealed record Trades(
        Dictionary<string, List<Barter>> BartersFor,
        Dictionary<string, List<Craft>> CraftsFor,
        Dictionary<string, List<Barter>> BartersUsing,
        Dictionary<string, List<Craft>> CraftsUsing,
        string Versions);

    private async Task<Market> GetMarketAsync(GameMode mode, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await LoadMarketAsync(mode, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Revalidates the market's sources and rebuilds it only if one of them changed. Caller holds the gate.</summary>
    private async Task<Market> LoadMarketAsync(GameMode mode, CancellationToken ct)
    {
        string m = mode.ToApiValue();
        Task<Fetched<Envelope<ItemsPayload>>> items = GetResourceAsync<Envelope<ItemsPayload>>($"{m}/items", _ttl, ct);
        Task<Fetched<Envelope<Dictionary<string, string>>>> itemNames =
            GetResourceAsync<Envelope<Dictionary<string, string>>>($"{m}/items_en", SlowTtl, ct);
        Task<Fetched<Envelope<Dictionary<string, NamedDto>>>> traders =
            GetResourceAsync<Envelope<Dictionary<string, NamedDto>>>($"{m}/traders", SlowTtl, ct);
        Task<Fetched<Envelope<Dictionary<string, string>>>> traderNames =
            GetResourceAsync<Envelope<Dictionary<string, string>>>($"{m}/traders_en", SlowTtl, ct);
        await Task.WhenAll(items, itemNames, traders, traderNames);

        string versions = $"{items.Result.Version}/{itemNames.Result.Version}/{traders.Result.Version}/{traderNames.Result.Version}";
        if (_markets.TryGetValue(mode, out Market? current) && current.Versions == versions) return current;

        Dictionary<string, string> names = itemNames.Result.Value?.Data ?? [];
        Dictionary<string, string> traderNameById = TarkovDataMapper.ResolveNames(
            traders.Result.Value?.Data, traderNames.Result.Value?.Data);

        ItemsPayload? payload = items.Result.Value?.Data;
        List<Item> list = (payload?.Items ?? [])
            .Values.Select(dto => TarkovDataMapper.ToItem(dto, names, traderNameById))
            .ToList();
        var market = new Market(list, list.ToDictionary(i => i.Id, StringComparer.Ordinal),
            TarkovDataMapper.ToFeeRates(payload?.FleaMarket), versions);
        _markets[mode] = market;
        return market;
    }

    private async Task<Trades> GetTradesAsync(GameMode mode, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Market market = await LoadMarketAsync(mode, ct);

            string m = mode.ToApiValue();
            Task<Fetched<Envelope<List<BarterDto>>>> barters = GetResourceAsync<Envelope<List<BarterDto>>>($"{m}/barters", SlowTtl, ct);
            Task<Fetched<Envelope<List<CraftDto>>>> crafts = GetResourceAsync<Envelope<List<CraftDto>>>($"{m}/crafts", SlowTtl, ct);
            Task<Fetched<Envelope<Dictionary<string, NamedDto>>>> stations =
                GetResourceAsync<Envelope<Dictionary<string, NamedDto>>>($"{m}/hideout", SlowTtl, ct);
            Task<Fetched<Envelope<Dictionary<string, string>>>> stationNames =
                GetResourceAsync<Envelope<Dictionary<string, string>>>($"{m}/hideout_en", SlowTtl, ct);
            Task<Fetched<Envelope<Dictionary<string, NamedDto>>>> traders =
                GetResourceAsync<Envelope<Dictionary<string, NamedDto>>>($"{m}/traders", SlowTtl, ct);
            Task<Fetched<Envelope<Dictionary<string, string>>>> traderNames =
                GetResourceAsync<Envelope<Dictionary<string, string>>>($"{m}/traders_en", SlowTtl, ct);
            await Task.WhenAll(barters, crafts, stations, stationNames, traders, traderNames);

            // Rebuild when prices move too, so trade rows carry current item prices.
            string versions = $"{market.Versions}|{barters.Result.Version}/{crafts.Result.Version}/{stations.Result.Version}/{stationNames.Result.Version}";
            if (_trades.TryGetValue(mode, out Trades? current) && current.Versions == versions) return current;

            Dictionary<string, string> traderNameById = TarkovDataMapper.ResolveNames(
                traders.Result.Value?.Data, traderNames.Result.Value?.Data);
            Dictionary<string, string> stationNameById = TarkovDataMapper.ResolveNames(
                stations.Result.Value?.Data, stationNames.Result.Value?.Data);

            var trades = new Trades([], [], [], [], versions);
            foreach (BarterDto dto in barters.Result.Value?.Data ?? [])
            {
                Barter barter = TarkovDataMapper.ToBarter(dto, market.ById, traderNameById);
                Index(trades.BartersFor, barter.RewardItems, barter);
                Index(trades.BartersUsing, barter.RequiredItems, barter);
            }
            foreach (CraftDto dto in crafts.Result.Value?.Data ?? [])
            {
                Craft craft = TarkovDataMapper.ToCraft(dto, market.ById, stationNameById);
                Index(trades.CraftsFor, craft.RewardItems, craft);
                Index(trades.CraftsUsing, craft.RequiredItems, craft);
            }

            _trades[mode] = trades;
            return trades;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Adds <paramref name="trade"/> under each distinct item in <paramref name="stacks"/>.</summary>
    private static void Index<T>(Dictionary<string, List<T>> index, IReadOnlyList<ItemStack> stacks, T trade)
    {
        foreach (string id in stacks.Select(s => s.Item.Id).Distinct())
        {
            if (!index.TryGetValue(id, out List<T>? list)) index[id] = list = [];
            list.Add(trade);
        }
    }

    // ---- HTTP: conditional, cached, retried GETs ----

    /// <summary>A cached response body for one URL, with its ETag and a version bumped on each change.</summary>
    private sealed class Resource
    {
        public string? ETag;
        public object? Value;
        public long Version;
        public DateTimeOffset CheckedAt;
    }

    private readonly record struct Fetched<T>(T? Value, long Version);

    /// <summary>
    /// Returns the parsed body of <paramref name="path"/>, reusing the cached copy if it was checked
    /// within <paramref name="maxAge"/>, otherwise revalidating with If-None-Match (a 304 keeps the
    /// cached copy). Caller holds the gate.
    /// </summary>
    private async Task<Fetched<T>> GetResourceAsync<T>(
        string path, TimeSpan maxAge, CancellationToken ct, bool notFoundIsEmpty = false) where T : class
    {
        Resource resource;
        lock (_resources)
        {
            if (!_resources.TryGetValue(path, out resource!)) _resources[path] = resource = new Resource();
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (resource.Value is not null && now - resource.CheckedAt < maxAge)
            return new Fetched<T>((T)resource.Value, resource.Version);

        using HttpResponseMessage response = await SendAsync(path, resource.Value is null ? null : resource.ETag, ct);

        if (response.StatusCode == HttpStatusCode.NotModified && resource.Value is not null)
        {
            resource.CheckedAt = now;
            return new Fetched<T>((T)resource.Value, resource.Version);
        }

        if (response.StatusCode == HttpStatusCode.NotFound && notFoundIsEmpty)
            return new Fetched<T>(null, 0);

        if (!response.IsSuccessStatusCode)
            throw await ErrorFromAsync(response, ct);

        await using Stream body = await response.Content.ReadAsStreamAsync(ct);
        T value = await JsonSerializer.DeserializeAsync<T>(body, JsonOptions, ct)
            ?? throw new TarkovApiException("tarkov.dev returned an empty response.");

        resource.Value = value;
        resource.ETag = response.Headers.ETag?.Tag;
        resource.Version++;
        resource.CheckedAt = now;
        return new Fetched<T>(value, resource.Version);
    }

    /// <summary>GETs <paramref name="path"/>, retrying 429 / transient 5xx / network errors with backoff.</summary>
    private async Task<HttpResponseMessage> SendAsync(string path, string? etag, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException) when (attempt < MaxRetries)
            {
                await BackoffAsync(attempt, retryAfter: null, ct);
                continue;
            }

            if (IsTransient(response.StatusCode) && attempt < MaxRetries)
            {
                TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
                response.Dispose();
                await BackoffAsync(attempt, retryAfter, ct);
                continue;
            }

            return response;
        }
    }

    /// <summary>Builds a readable error, preferring the API's own message when the body carries one.</summary>
    private static async Task<TarkovApiException> ErrorFromAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? detail = null;
        try
        {
            ErrorBody? body = await response.Content.ReadFromJsonAsync<ErrorBody>(JsonOptions, ct);
            if (body?.Errors is { Count: > 0 } errors) detail = string.Join("; ", errors);
        }
        catch (JsonException)
        {
            // Not a JSON error body - fall back to the status code alone.
        }

        int code = (int)response.StatusCode;
        return new TarkovApiException(detail is null
            ? $"tarkov.dev returned HTTP {code} ({response.ReasonPhrase})."
            : $"tarkov.dev returned HTTP {code}: {detail}");
    }

    private static bool IsTransient(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests || (int)code >= 500;

    private async Task BackoffAsync(int attempt, TimeSpan? retryAfter, CancellationToken ct)
    {
        // Honor a server-provided Retry-After, else exponential: 0.5s, 1s, 2s, 4s.
        TimeSpan delay = retryAfter ?? TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt));
        await Task.Delay(delay, _time, ct);
    }

    public void Dispose()
    {
        _gate.Dispose();
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>Raised when the tarkov.dev API returns an error or an unusable response.</summary>
public sealed class TarkovApiException(string message) : Exception(message);
