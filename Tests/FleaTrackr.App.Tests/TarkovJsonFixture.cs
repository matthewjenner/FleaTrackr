namespace FleaTrackr.App.Tests;

/// <summary>
/// Canned tarkov.dev JSON API payloads in the real wire shape: items keyed by id with
/// translation-key names, a separate English translation table, and traders/stations by id.
/// </summary>
public static class TarkovJsonFixture
{
    public const string MechanicId = "5a7c2eca46aef81a7ca2145d";
    public const string TherapistId = "54cb57776803fa99248b456e";
    public const string WorkbenchId = "5d484fc0654e76006657e0ab";

    /// <summary>A flea-tradeable GPU (flea + two trader offers) and a used GPU with no flea price.</summary>
    public const string Items = """
        {"items":{
          "gpu1":{"id":"gpu1","name":"gpu1 Name","shortName":"gpu1 ShortName","types":["barter"],
            "basePrice":42000,"avg24hPrice":150000,"lastLowPrice":148000,"low24hPrice":140000,"high24hPrice":160000,
            "changeLast48hPercent":-2.5,"lastOfferCount":312,"minLevelForFlea":15,
            "updated":"2026-01-02T03:04:05.000Z","iconLink":"http://x/i.png","wikiLink":"http://wiki/gpu",
            "buyFromTrader":[{"trader":"5a7c2eca46aef81a7ca2145d","price":180000,"currency":"RUB","priceRUB":180000}],
            "sellToTrader":[
              {"trader":"5a7c2eca46aef81a7ca2145d","price":110000,"currency":"RUB","priceRUB":110000},
              {"trader":"54cb57776803fa99248b456e","price":95000,"currency":"RUB","priceRUB":95000}]},
          "gpu2":{"id":"gpu2","name":"gpu2 Name","shortName":"gpu2 ShortName","types":["barter","noFlea"],
            "basePrice":30000,"avg24hPrice":null,"lastLowPrice":null,"minLevelForFlea":15,
            "sellToTrader":[{"trader":"5a7c2eca46aef81a7ca2145d","price":90000,"currency":"RUB","priceRUB":90000}]},
          "bat":{"id":"bat","name":"bat Name","shortName":"bat ShortName","types":["barter"],
            "basePrice":10000,"avg24hPrice":null,"lastLowPrice":20000,"minLevelForFlea":15}
        }}
        """;

    /// <summary><see cref="Items"/> plus a <c>fleaMarket</c> settings object (the live fee rates).</summary>
    public static string ItemsWithFleaMarket(string fleaMarketJson) =>
        Items.TrimEnd()[..^1] + $",\"fleaMarket\":{fleaMarketJson}}}";

    public const string ItemNames = """
        {"gpu1 Name":"Graphics card","gpu1 ShortName":"GPU",
         "gpu2 Name":"Graphics card (used)","gpu2 ShortName":"GPU",
         "bat Name":"Car battery","bat ShortName":"Battery"}
        """;

    public const string Traders = """
        {"5a7c2eca46aef81a7ca2145d":{"id":"5a7c2eca46aef81a7ca2145d","name":"5a7c2eca46aef81a7ca2145d Nickname"},
         "54cb57776803fa99248b456e":{"id":"54cb57776803fa99248b456e","name":"54cb57776803fa99248b456e Nickname"}}
        """;

    public const string TraderNames = """
        {"5a7c2eca46aef81a7ca2145d Nickname":"Mechanic","54cb57776803fa99248b456e Nickname":"Therapist"}
        """;

    /// <summary>Mechanic swaps 7 batteries for a GPU; a workbench craft consumes a GPU to make 2 batteries.</summary>
    public const string Barters = """
        [{"id":"b1","trader":"5a7c2eca46aef81a7ca2145d","minTraderLevel":3,
          "requiredItems":[{"item":"bat","count":7}],"offeredItem":{"item":"gpu1","count":1}}]
        """;

    public const string Crafts = """
        [{"id":"c1","station":"5d484fc0654e76006657e0ab","level":2,"duration":3600,
          "requiredItems":[{"item":"gpu1","count":1}],"productItem":{"item":"bat","count":2}}]
        """;

    public const string Stations = """
        {"5d484fc0654e76006657e0ab":{"id":"5d484fc0654e76006657e0ab","name":"hideout_area_10_name"}}
        """;

    public const string StationNames = """{"hideout_area_10_name":"Workbench"}""";

    /// <summary>Stubs the four market datasets for <paramref name="mode"/> ("regular" or "pve").</summary>
    public static StubHttpMessageHandler WithMarket(this StubHttpMessageHandler handler, string mode = "regular", string items = Items) =>
        handler
            .OnData($"{mode}/items", items, etag: "\"items-v1\"")
            .OnData($"{mode}/items_en", ItemNames)
            .OnData($"{mode}/traders", Traders)
            .OnData($"{mode}/traders_en", TraderNames);

    /// <summary>Stubs the barter/craft datasets for <paramref name="mode"/>.</summary>
    public static StubHttpMessageHandler WithTrades(this StubHttpMessageHandler handler, string mode = "regular") =>
        handler
            .OnData($"{mode}/barters", Barters)
            .OnData($"{mode}/crafts", Crafts)
            .OnData($"{mode}/hideout", Stations)
            .OnData($"{mode}/hideout_en", StationNames);
}
