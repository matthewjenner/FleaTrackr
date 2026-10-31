using System.Net;
using FleaTrackr.App.Services;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;
using AwesomeAssertions;

namespace FleaTrackr.App.Tests;

/// <summary>
/// Offline tests for <see cref="TarkovApiClient"/> over the tarkov.dev JSON API: snapshot mapping
/// (names, synthesized flea offers, trader offers), game-mode paths, local search, conditional
/// revalidation, trades, price history, error messages, and the 429 retry path. No live API.
/// </summary>
public class TarkovApiClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static TarkovApiClient ClientWith(StubHttpMessageHandler handler, TimeProvider? time = null) =>
        new(new HttpClient(handler), time: time ?? new ControllableTime(Now));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Search_maps_names_and_flea_and_trader_prices()
    {
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket());

        IReadOnlyList<Item> items = await client.SearchItemsAsync("graphics", GameMode.Pvp, ct: Ct);

        items.Select(i => i.Name).Should().Equal("Graphics card", "Graphics card (used)");
        Item gpu = items[0];
        gpu.ShortName.Should().Be("GPU");
        gpu.BasePrice.Should().Be(42000);
        gpu.MinLevelForFlea.Should().Be(15);
        gpu.Updated.Should().Be(DateTimeOffset.Parse("2026-01-02T03:04:05.000Z"));
        gpu.FleaSell!.PriceRub.Should().Be(148000, "flea sell is the last low price, as GraphQL reported it");
        gpu.FleaBuy!.PriceRub.Should().Be(150000, "flea buy is the 24h average, as GraphQL reported it");
        gpu.BestTraderSell!.Vendor.Should().Be("Mechanic");
        gpu.BestTraderSell!.PriceRub.Should().Be(110000);
        gpu.BestTraderBuy!.Vendor.Should().Be("Mechanic");
    }

    [Fact]
    public async Task No_flea_items_get_no_flea_offers_and_buy_falls_back_to_last_low()
    {
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket());

        Item used = (await client.GetItemAsync("gpu2", GameMode.Pvp, Ct))!;
        Item battery = (await client.GetItemAsync("bat", GameMode.Pvp, Ct))!;

        used.FleaSell.Should().BeNull();
        used.FleaBuy.Should().BeNull();
        used.BestTraderSell!.PriceRub.Should().Be(90000);
        battery.FleaBuy!.PriceRub.Should().Be(20000, "with no 24h average, buying falls back to the last low price");
    }

    [Fact]
    public async Task Search_matches_short_names_case_insensitively_and_honors_the_limit()
    {
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket());

        (await client.SearchItemsAsync("battery", GameMode.Pvp, ct: Ct)).Should().ContainSingle()
            .Which.Name.Should().Be("Car battery");
        (await client.SearchItemsAsync("gPu", GameMode.Pvp, limit: 1, ct: Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task Pve_reads_the_pve_datasets()
    {
        var handler = new StubHttpMessageHandler().WithMarket("pve");
        using var client = ClientWith(handler);

        IReadOnlyList<Item> items = await client.SearchItemsAsync("gpu", GameMode.Pve, ct: Ct);

        items.Should().NotBeEmpty();
        handler.Paths.Should().OnlyContain(p => p.StartsWith("pve/"));
    }

    [Fact]
    public async Task Snapshot_is_reused_within_the_ttl_then_revalidated_with_its_etag()
    {
        var time = new ControllableTime(Now);
        var handler = new StubHttpMessageHandler().WithMarket()
            .On("regular/items", "", HttpStatusCode.NotModified);
        using var client = new TarkovApiClient(new HttpClient(handler), TimeSpan.FromSeconds(15), time);

        await client.SearchItemsAsync("gpu", GameMode.Pvp, ct: Ct);
        await client.GetItemsByIdsAsync(["gpu1", "bat"], GameMode.Pvp, Ct);
        handler.Paths.Count(p => p == "regular/items").Should().Be(1, "the second call is inside the TTL");

        time.Now = Now.AddSeconds(20);
        IReadOnlyList<Item> again = await client.GetItemsByIdsAsync(["gpu1", "bat"], GameMode.Pvp, Ct);

        again.Select(i => i.Id).Should().Equal("gpu1", "bat");
        handler.Requests.Where(r => r.Path == "regular/items").Select(r => r.IfNoneMatch)
            .Should().Equal(null, "\"items-v1\"");
    }

    [Theory]
    [InlineData("""{"sellOfferFeeRate":0.04,"sellRequirementFeeRate":0.06}""", 0.04, 0.06)]
    [InlineData("""{"sellOfferFeeRate":0,"sellRequirementFeeRate":0}""", 0.0, 0.0)] // no-fee event
    [InlineData(null, 0.05, 0.05)] // settings missing -> last-known rates
    public async Task Fee_rates_come_from_the_live_flea_market_settings(string? fleaMarket, double offer, double requirement)
    {
        string items = fleaMarket is null ? TarkovJsonFixture.Items : TarkovJsonFixture.ItemsWithFleaMarket(fleaMarket);
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket(items: items));

        FleaFeeRates rates = await client.GetFleaFeeRatesAsync(GameMode.Pvp, Ct);

        rates.Should().Be(new FleaFeeRates(offer, requirement));
    }

    [Fact]
    public async Task Items_page_slices_the_snapshot()
    {
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket());

        (await client.GetItemsPageAsync(2, 0, GameMode.Pvp, Ct)).Select(i => i.Id).Should().Equal("gpu1", "gpu2");
        (await client.GetItemsPageAsync(2, 2, GameMode.Pvp, Ct)).Select(i => i.Id).Should().Equal("bat");
    }

    [Fact]
    public async Task Trades_are_indexed_by_produced_and_consumed_item_with_names_resolved()
    {
        using var client = ClientWith(new StubHttpMessageHandler().WithMarket().WithTrades());

        ItemTrades gpu = await client.GetItemTradesAsync("gpu1", GameMode.Pvp, Ct);
        ItemTrades battery = await client.GetItemTradesAsync("bat", GameMode.Pvp, Ct);

        Barter barter = gpu.BartersFor.Should().ContainSingle().Subject;
        barter.TraderName.Should().Be("Mechanic");
        barter.TraderLevel.Should().Be(3);
        barter.RequiredItems.Should().ContainSingle().Which.Count.Should().Be(7);
        barter.RewardItems.Should().ContainSingle().Which.Item.FleaSell!.PriceRub.Should().Be(148000);

        Craft craft = gpu.CraftsUsing.Should().ContainSingle().Subject;
        craft.StationName.Should().Be("Workbench");
        craft.StationLevel.Should().Be(2);
        craft.Duration.Should().Be(TimeSpan.FromHours(1));

        battery.BartersUsing.Should().ContainSingle();
        battery.CraftsFor.Should().ContainSingle().Which.RewardItems[0].Count.Should().Be(2);
        gpu.CraftsFor.Should().BeEmpty();
    }

    [Fact]
    public async Task Price_history_is_trimmed_to_the_requested_window_and_missing_history_is_empty()
    {
        long Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();
        var handler = new StubHttpMessageHandler().OnData("regular/prices/gpu1", $$"""
            [{"price":100,"priceMin":90,"timestamp":{{Ms(Now.AddDays(-30))}}},
             {"price":120,"priceMin":110,"offerCount":5,"timestamp":{{Ms(Now.AddDays(-2))}}},
             {"price":130,"priceMin":125,"offerCount":7,"timestamp":{{Ms(Now.AddDays(-1))}}}]
            """);
        using var client = ClientWith(handler);

        IReadOnlyList<HistoricalPricePoint> week = await client.GetPriceHistoryAsync("gpu1", 7, GameMode.Pvp, Ct);
        IReadOnlyList<HistoricalPricePoint> none = await client.GetPriceHistoryAsync("nope", 7, GameMode.Pvp, Ct);

        week.Select(p => p.Price).Should().Equal(120, 130);
        week[^1].OfferCount.Should().Be(7);
        none.Should().BeEmpty("a 404 means the item has no price history");
    }

    [Fact]
    public async Task Api_errors_surface_the_servers_message()
    {
        var handler = new StubHttpMessageHandler()
            .On("regular/items", """{"errors":["Server unavailable. Try again later."]}""", HttpStatusCode.UnprocessableEntity);
        using var client = ClientWith(handler);

        Func<Task> act = () => client.SearchItemsAsync("gpu", GameMode.Pvp, ct: Ct);

        (await act.Should().ThrowAsync<TarkovApiException>())
            .WithMessage("*HTTP 422*Server unavailable. Try again later.*");
    }

    [Fact]
    public async Task Retries_on_429_then_succeeds()
    {
        var retrying = new StubHttpMessageHandler()
            .On("regular/items", "rate limited", HttpStatusCode.TooManyRequests)
            .OnData("regular/items", TarkovJsonFixture.Items)
            .OnData("regular/items_en", TarkovJsonFixture.ItemNames)
            .OnData("regular/traders", TarkovJsonFixture.Traders)
            .OnData("regular/traders_en", TarkovJsonFixture.TraderNames);
        using var client = new TarkovApiClient(new HttpClient(retrying));

        IReadOnlyList<Item> items = await client.SearchItemsAsync("gpu", GameMode.Pvp, ct: Ct);

        items.Should().NotBeEmpty();
        retrying.Paths.Count(p => p == "regular/items").Should().Be(2, "the first 429 should have been retried");
    }

    [Fact]
    public async Task Empty_query_short_circuits_without_calling_the_api()
    {
        var handler = new StubHttpMessageHandler();
        using var client = ClientWith(handler);

        IReadOnlyList<Item> items = await client.SearchItemsAsync("   ", GameMode.Pvp, ct: Ct);

        items.Should().BeEmpty();
        handler.Requests.Should().BeEmpty();
    }
}
