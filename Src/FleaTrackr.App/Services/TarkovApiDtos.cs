using System.Text.Json.Serialization;
using FleaTrackr.Core.Models;

namespace FleaTrackr.App.Services;

// Wire-format DTOs for the tarkov.dev JSON API (json.tarkov.dev). Kept internal and separate from
// the Core models so the domain never depends on the API's exact JSON shape; TarkovDataMapper does
// the one-way mapping. Only the fields FleaTrackr uses are declared - the rest of each (large)
// payload is skipped by the deserializer.
//
// Every endpoint wraps its payload in {"data": ...}. Display names are not inline: an item's "name"
// is a translation key (e.g. "<id> Name") resolved through the sibling "<endpoint>_en" file, whose
// data is a flat key -> string map. The same applies to trader and hideout-station names.

internal sealed class Envelope<T>
{
    [JsonPropertyName("data")] public T? Data { get; set; }
}

/// <summary><c>/{mode}/items</c>: every item keyed by id, plus flea-market settings.</summary>
internal sealed class ItemsPayload
{
    [JsonPropertyName("items")] public Dictionary<string, ItemDto>? Items { get; set; }
    [JsonPropertyName("fleaMarket")] public FleaMarketDto? FleaMarket { get; set; }
}

/// <summary>The flea market's live settings; the two fee rates are the Ti/Tr of the fee formula.</summary>
internal sealed class FleaMarketDto
{
    [JsonPropertyName("sellOfferFeeRate")] public double? SellOfferFeeRate { get; set; }
    [JsonPropertyName("sellRequirementFeeRate")] public double? SellRequirementFeeRate { get; set; }
}

internal sealed class ItemDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("shortName")] public string? ShortName { get; set; }
    [JsonPropertyName("types")] public List<string>? Types { get; set; }
    [JsonPropertyName("basePrice")] public int BasePrice { get; set; }
    [JsonPropertyName("avg24hPrice")] public int? Avg24hPrice { get; set; }
    [JsonPropertyName("lastLowPrice")] public int? LastLowPrice { get; set; }
    [JsonPropertyName("low24hPrice")] public int? Low24hPrice { get; set; }
    [JsonPropertyName("high24hPrice")] public int? High24hPrice { get; set; }
    [JsonPropertyName("changeLast48hPercent")] public double? ChangeLast48hPercent { get; set; }
    [JsonPropertyName("lastOfferCount")] public int? LastOfferCount { get; set; }
    [JsonPropertyName("minLevelForFlea")] public int? MinLevelForFlea { get; set; }
    [JsonPropertyName("updated")] public string? Updated { get; set; }
    [JsonPropertyName("iconLink")] public string? IconLink { get; set; }
    [JsonPropertyName("wikiLink")] public string? WikiLink { get; set; }
    [JsonPropertyName("buyFromTrader")] public List<TraderPriceDto>? BuyFromTrader { get; set; }
    [JsonPropertyName("sellToTrader")] public List<TraderPriceDto>? SellToTrader { get; set; }
}

/// <summary>A trader cash offer; <see cref="Trader"/> is the trader's id.</summary>
internal sealed class TraderPriceDto
{
    [JsonPropertyName("trader")] public string? Trader { get; set; }
    [JsonPropertyName("price")] public int Price { get; set; }
    [JsonPropertyName("currency")] public string? Currency { get; set; }
    [JsonPropertyName("priceRUB")] public int PriceRub { get; set; }
}

/// <summary>A trader or hideout station; <see cref="Name"/> is a translation key.</summary>
internal sealed class NamedDto
{
    [JsonPropertyName("name")] public string? Name { get; set; }
}

/// <summary>An item reference with a quantity, as used by barters and crafts.</summary>
internal sealed class StackDto
{
    [JsonPropertyName("item")] public string? Item { get; set; }
    [JsonPropertyName("count")] public double Count { get; set; }
}

internal sealed class BarterDto
{
    [JsonPropertyName("trader")] public string? Trader { get; set; }
    [JsonPropertyName("minTraderLevel")] public int MinTraderLevel { get; set; }
    [JsonPropertyName("requiredItems")] public List<StackDto>? RequiredItems { get; set; }
    [JsonPropertyName("offeredItem")] public StackDto? OfferedItem { get; set; }
}

internal sealed class CraftDto
{
    [JsonPropertyName("station")] public string? Station { get; set; }
    [JsonPropertyName("level")] public int Level { get; set; }

    /// <summary>Craft time in seconds.</summary>
    [JsonPropertyName("duration")] public int Duration { get; set; }

    [JsonPropertyName("requiredItems")] public List<StackDto>? RequiredItems { get; set; }
    [JsonPropertyName("productItem")] public StackDto? ProductItem { get; set; }
}

/// <summary><c>/{mode}/tasks</c>: every quest keyed by id (only what quest demand needs).</summary>
internal sealed class TasksPayload
{
    [JsonPropertyName("tasks")] public Dictionary<string, TaskDto>? Tasks { get; set; }
}

internal sealed class TaskDto
{
    /// <summary>A translation key, resolved via <c>tasks_en</c>.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("objectives")] public List<ObjectiveDto>? Objectives { get; set; }
}

internal sealed class ObjectiveDto
{
    /// <summary>e.g. "giveItem", "findItem", "visit", "shoot".</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }

    /// <summary>For item objectives, the item ids that satisfy it (any one of them). Other objective
    /// types can carry other shapes here, so it is read loosely.</summary>
    [JsonPropertyName("items")] public List<System.Text.Json.JsonElement>? Items { get; set; }
}

/// <summary>One point of <c>/{mode}/prices/{id}</c>; <see cref="Timestamp"/> is Unix milliseconds.</summary>
internal sealed class HistPointDto
{
    [JsonPropertyName("price")] public int Price { get; set; }
    [JsonPropertyName("priceMin")] public int PriceMin { get; set; }
    [JsonPropertyName("offerCount")] public int? OfferCount { get; set; }
    [JsonPropertyName("timestamp")] public long Timestamp { get; set; }

    public HistoricalPricePoint ToModel() =>
        new(DateTimeOffset.FromUnixTimeMilliseconds(Timestamp), Price, PriceMin, OfferCount);
}

/// <summary>An error body some endpoints return, e.g. <c>{"errors":["... unavailable ..."]}</c>.</summary>
internal sealed class ErrorBody
{
    [JsonPropertyName("errors")] public List<string>? Errors { get; set; }
}
