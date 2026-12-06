using FleaTrackr.Core;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.Tests;

/// <summary>Programmable in-memory <see cref="ITarkovApi"/> for App-side scheduler/service tests.</summary>
public sealed class FakeApi : ITarkovApi
{
    private readonly Dictionary<string, Item> _items = new();
    private readonly Dictionary<string, List<Barter>> _barters = new();
    private readonly Dictionary<string, List<Craft>> _crafts = new();
    private readonly Dictionary<string, List<Barter>> _bartersUsing = new();
    private readonly Dictionary<string, List<Craft>> _craftsUsing = new();

    public int BatchCallCount { get; private set; }

    /// <summary>Adds or replaces an item (call again between ticks to change its price).</summary>
    public FakeApi SetItem(Item item)
    {
        _items[item.Id] = item;
        return this;
    }

    public FakeApi SetBarters(string id, params Barter[] barters)
    {
        _barters[id] = barters.ToList();
        return this;
    }

    public FakeApi SetCrafts(string id, params Craft[] crafts)
    {
        _crafts[id] = crafts.ToList();
        return this;
    }

    public FakeApi SetBartersUsing(string id, params Barter[] barters)
    {
        _bartersUsing[id] = barters.ToList();
        return this;
    }

    public FakeApi SetCraftsUsing(string id, params Craft[] crafts)
    {
        _craftsUsing[id] = crafts.ToList();
        return this;
    }

    /// <summary>The fee rates the fake reports; defaults to the last-known live rates.</summary>
    public FleaFeeRates FeeRates { get; set; } = FleaFeeRates.LastKnown;

    public Task<FleaFeeRates> GetFleaFeeRatesAsync(GameMode mode, CancellationToken ct = default) =>
        Task.FromResult(FeeRates);

    /// <summary>Item id -> quest names the fake reports as wanting it.</summary>
    public Dictionary<string, IReadOnlyList<string>> QuestDemand { get; } = new();

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetQuestDemandAsync(GameMode mode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(QuestDemand);

    public Task<IReadOnlyList<Item>> SearchItemsAsync(string query, GameMode mode, int limit = 20, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Item>>(_items.Values.Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList());

    public Task<Item?> GetItemAsync(string id, GameMode mode, CancellationToken ct = default) =>
        Task.FromResult(_items.GetValueOrDefault(id));

    public Task<IReadOnlyList<Item>> GetItemsByIdsAsync(IReadOnlyList<string> ids, GameMode mode, CancellationToken ct = default)
    {
        BatchCallCount++;
        return Task.FromResult<IReadOnlyList<Item>>(ids.Where(_items.ContainsKey).Select(id => _items[id]).ToList());
    }

    public Task<IReadOnlyList<Item>> GetItemsPageAsync(int limit, int offset, GameMode mode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Item>>(_items.Values.Skip(offset).Take(limit).ToList());

    public Task<ItemTrades> GetItemTradesAsync(string id, GameMode mode, CancellationToken ct = default) =>
        Task.FromResult(new ItemTrades(
            _barters.GetValueOrDefault(id) ?? [],
            _crafts.GetValueOrDefault(id) ?? [],
            _bartersUsing.GetValueOrDefault(id) ?? [],
            _craftsUsing.GetValueOrDefault(id) ?? []));

    private readonly Dictionary<string, List<HistoricalPricePoint>> _history = new();

    /// <summary>Item ids whose price history has been requested, in order (for cadence assertions).</summary>
    public List<string> HistoryRequests { get; } = [];

    /// <summary>Sets the price history the fake returns for an item.</summary>
    public FakeApi SetHistory(string id, IEnumerable<HistoricalPricePoint> points)
    {
        _history[id] = points.ToList();
        return this;
    }

    public Task<IReadOnlyList<HistoricalPricePoint>> GetPriceHistoryAsync(string id, int days, GameMode mode, CancellationToken ct = default)
    {
        HistoryRequests.Add(id);
        return Task.FromResult<IReadOnlyList<HistoricalPricePoint>>(_history.GetValueOrDefault(id) ?? []);
    }
}

/// <summary>A <see cref="TimeProvider"/> whose clock is set manually, for deterministic tick tests.</summary>
public sealed class ControllableTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
}
