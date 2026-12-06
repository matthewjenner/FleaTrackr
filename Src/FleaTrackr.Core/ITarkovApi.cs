using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.Core;

/// <summary>
/// The network contract for the tarkov.dev API, defined in Core as an interface only so
/// that all consuming logic (search, watchlist refresh, profit, flips) is testable against an
/// in-memory fake with no live API. The real implementation (<c>TarkovApiClient</c>) lives in the
/// App project. Every method takes a <see cref="GameMode"/> because the API serves separate
/// PVP/PVE economies.
/// </summary>
public interface ITarkovApi
{
    /// <summary>Searches items by (partial) name, returning up to <paramref name="limit"/> matches.</summary>
    Task<IReadOnlyList<Item>> SearchItemsAsync(
        string query, GameMode mode, int limit = 20, CancellationToken ct = default);

    /// <summary>Fetches a single item by its API id, or null if not found.</summary>
    Task<Item?> GetItemAsync(string id, GameMode mode, CancellationToken ct = default);

    /// <summary>
    /// Fetches many items by id in one request. Used by the watchlist refresh to coalesce all
    /// items due at the same time into a single query and stay under the API rate limit.
    /// </summary>
    Task<IReadOnlyList<Item>> GetItemsByIdsAsync(
        IReadOnlyList<string> ids, GameMode mode, CancellationToken ct = default);

    /// <summary>
    /// Fetches one page of the full item list (with prices), for the Flip Finder's bounded market
    /// scan. Returns fewer than <paramref name="limit"/> items when the end is reached.
    /// </summary>
    Task<IReadOnlyList<Item>> GetItemsPageAsync(
        int limit, int offset, GameMode mode, CancellationToken ct = default);

    /// <summary>
    /// The barters and crafts related to the given item, both those that produce it and those that
    /// consume it, fetched in a single request.
    /// </summary>
    Task<ItemTrades> GetItemTradesAsync(string id, GameMode mode, CancellationToken ct = default);

    /// <summary>
    /// The flea market's current listing-fee rates for the economy. Live game data - they change
    /// between patches and during no-fee events - so fee estimates must use these, never constants.
    /// </summary>
    Task<FleaFeeRates> GetFleaFeeRatesAsync(GameMode mode, CancellationToken ct = default);

    /// <summary>
    /// Which quests ask the player to hand in or find each item: item id -> quest names. An item
    /// that many quests want is likely to be in demand.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetQuestDemandAsync(GameMode mode, CancellationToken ct = default);

    /// <summary>Flea price history for the given item over the last <paramref name="days"/> days.</summary>
    Task<IReadOnlyList<HistoricalPricePoint>> GetPriceHistoryAsync(
        string id, int days, GameMode mode, CancellationToken ct = default);
}
