using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.Services;

/// <summary>
/// Maps tarkov.dev JSON API DTOs to Core models, resolving translation-key names to English and
/// trader/station ids to display names. Reproduces how the old GraphQL API presented an item, so
/// the rest of the app sees exactly the same shape it always did.
/// </summary>
internal static class TarkovDataMapper
{
    /// <summary>The item type tag for things that cannot be traded on the flea market.</summary>
    private const string NoFleaType = "noFlea";

    /// <summary>
    /// Builds a Core <see cref="Item"/>. The JSON API has no "Flea Market" vendor entries, so they
    /// are synthesized the same way the GraphQL API did: when the item is flea-tradeable and has a
    /// last low price, selling on flea yields <c>lastLowPrice</c> and buying costs
    /// <c>avg24hPrice</c> (falling back to <c>lastLowPrice</c>). Trader offers follow.
    /// </summary>
    public static Item ToItem(
        ItemDto dto, IReadOnlyDictionary<string, string> names, IReadOnlyDictionary<string, string> traderNames)
    {
        var buyFor = new List<VendorPrice>();
        var sellFor = new List<VendorPrice>();

        bool fleaTradeable = dto.Types?.Contains(NoFleaType) != true;
        if (fleaTradeable && dto.LastLowPrice is > 0 and int low)
        {
            sellFor.Add(new VendorPrice(VendorPrice.FleaMarketVendorName, low, "RUB", low));
            int buy = dto.Avg24hPrice is > 0 and int avg ? avg : low;
            buyFor.Add(new VendorPrice(VendorPrice.FleaMarketVendorName, buy, "RUB", buy));
        }

        sellFor.AddRange(ToVendorPrices(dto.SellToTrader, traderNames));
        buyFor.AddRange(ToVendorPrices(dto.BuyFromTrader, traderNames));

        return new Item
        {
            Id = dto.Id,
            Name = Translate(dto.Name, names),
            ShortName = Translate(dto.ShortName, names),
            BasePrice = dto.BasePrice,
            Avg24hPrice = dto.Avg24hPrice,
            LastLowPrice = dto.LastLowPrice,
            Low24hPrice = dto.Low24hPrice,
            High24hPrice = dto.High24hPrice,
            ChangeLast48hPercent = dto.ChangeLast48hPercent,
            LastOfferCount = dto.LastOfferCount,
            MinLevelForFlea = dto.MinLevelForFlea,
            Updated = DateTimeOffset.TryParse(dto.Updated, out DateTimeOffset updated) ? updated : null,
            IconLink = dto.IconLink,
            WikiLink = dto.WikiLink,
            BuyFor = buyFor,
            SellFor = sellFor,
        };
    }

    /// <summary>
    /// The live fee rates from the flea-market settings. Falls back to the last-known rates only if
    /// the API omits the settings entirely; a rate that is present (even 0, as in a no-fee event) is
    /// used as-is.
    /// </summary>
    public static FleaFeeRates ToFeeRates(FleaMarketDto? dto) =>
        dto is null
            ? FleaFeeRates.LastKnown
            : new FleaFeeRates(dto.SellOfferFeeRate ?? 0, dto.SellRequirementFeeRate ?? 0);

    /// <summary>A barter; the JSON API has a single offered item, which becomes the one reward.</summary>
    public static Barter ToBarter(
        BarterDto dto, IReadOnlyDictionary<string, Item> items, IReadOnlyDictionary<string, string> traderNames) => new()
    {
        TraderName = traderNames.GetValueOrDefault(dto.Trader ?? "", ""),
        TraderLevel = dto.MinTraderLevel,
        RequiredItems = ToStacks(dto.RequiredItems, items),
        RewardItems = ToStacks(dto.OfferedItem is null ? null : [dto.OfferedItem], items),
    };

    /// <summary>A hideout craft; the JSON API has a single product item, which becomes the one reward.</summary>
    public static Craft ToCraft(
        CraftDto dto, IReadOnlyDictionary<string, Item> items, IReadOnlyDictionary<string, string> stationNames) => new()
    {
        StationName = stationNames.GetValueOrDefault(dto.Station ?? "", ""),
        StationLevel = dto.Level,
        Duration = TimeSpan.FromSeconds(dto.Duration),
        RequiredItems = ToStacks(dto.RequiredItems, items),
        RewardItems = ToStacks(dto.ProductItem is null ? null : [dto.ProductItem], items),
    };

    /// <summary>Maps entity id -> English display name, given the entities and their translation table.</summary>
    public static Dictionary<string, string> ResolveNames(
        IReadOnlyDictionary<string, NamedDto>? entities, IReadOnlyDictionary<string, string>? translations)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string id, NamedDto entity) in entities ?? new Dictionary<string, NamedDto>())
            result[id] = Translate(entity.Name, translations);
        return result;
    }

    /// <summary>Looks a translation key up, falling back to the key itself so nothing renders blank.</summary>
    private static string Translate(string? key, IReadOnlyDictionary<string, string>? translations) =>
        key is null ? "" : translations?.GetValueOrDefault(key) ?? key;

    private static IEnumerable<VendorPrice> ToVendorPrices(
        List<TraderPriceDto>? dtos, IReadOnlyDictionary<string, string> traderNames) =>
        (dtos ?? []).Select(d => new VendorPrice(
            traderNames.GetValueOrDefault(d.Trader ?? "", d.Trader ?? ""), d.Price, d.Currency ?? "RUB", d.PriceRub));

    /// <summary>Resolves stack item ids against the snapshot, dropping any the snapshot does not know.</summary>
    private static IReadOnlyList<ItemStack> ToStacks(List<StackDto>? dtos, IReadOnlyDictionary<string, Item> items) =>
        (dtos ?? [])
            .Where(d => d.Item is not null && items.ContainsKey(d.Item))
            .Select(d => new ItemStack(items[d.Item!], d.Count))
            .ToList();
}
