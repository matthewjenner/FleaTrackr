using AwesomeAssertions;
using FleaTrackr.App.Services;
using FleaTrackr.Core.Market;
using FleaTrackr.Core.Models;

namespace FleaTrackr.App.Tests;

/// <summary>
/// Verifies the Farm Finder scanner against the in-memory API: which items it watches, how often it
/// fetches history, and that each spike notifies exactly once (across restarts too).
/// </summary>
public class FarmScannerTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fleatrackr-tests", Guid.NewGuid().ToString("N"));
    private readonly ControllableTime _time = new(Start.AddDays(20));
    private AppSettings _settings = new();

    public FarmScannerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FarmScanner Scanner(FakeApi api, FarmAlertStore? store = null) =>
        new(api, () => GameMode.Pvp, () => _settings, store, _time, requestGap: TimeSpan.Zero);

    /// <summary>A flea-tradeable item whose cheapest listing is <paramref name="price"/>, updated "now".</summary>
    private Item Listed(string id, int price, int offers = 20, string type = "barter") => new()
    {
        Id = id,
        Name = id,
        Types = [type],
        LastLowPrice = price,
        LastOfferCount = offers,
        Updated = _time.Now,
        SellFor = [new VendorPrice(VendorPrice.FleaMarketVendorName, price, "RUB", price)],
    };

    /// <summary>Twenty days of readings every two hours at <paramref name="price"/>, ending just before now.</summary>
    private List<HistoricalPricePoint> Steady(int price, int offers = 20)
    {
        var points = new List<HistoricalPricePoint>();
        for (DateTimeOffset t = Start; t < _time.Now.AddHours(-1); t = t.AddHours(2))
            points.Add(new HistoricalPricePoint(t, price, price, offers));
        return points;
    }

    [Fact]
    public async Task Only_barter_and_food_items_that_can_go_on_the_flea_are_watched()
    {
        var api = new FakeApi()
            .SetItem(Listed("bolts", 20_000))
            .SetItem(Listed("tushonka", 30_000, type: "provisions"))
            .SetItem(Listed("rifle", 90_000, type: "gun"))
            .SetItem(new Item { Id = "quest-only", Name = "quest-only", Types = ["barter"] }); // not on the flea
        using FarmScanner scanner = Scanner(api);

        FarmScanResult result = await scanner.ScanAsync(Ct);

        api.HistoryRequests.Should().BeEquivalentTo(["bolts", "tushonka"]);
        result.ItemsChecked.Should().Be(2);
    }

    [Fact]
    public async Task A_spike_is_reported_with_its_quests_and_notified_once()
    {
        var api = new FakeApi().SetItem(Listed("paid", 120_000)).SetItem(Listed("bolts", 20_000));
        api.SetHistory("paid", Steady(25_000).Append(new HistoricalPricePoint(_time.Now.AddMinutes(-30), 80_000, 80_000, 4)));
        api.SetHistory("bolts", Steady(20_000));
        api.QuestDemand["paid"] = ["Fuel Shortage"];
        using FarmScanner scanner = Scanner(api);
        var notified = new List<FarmSpike>();
        scanner.SpikeDetected += notified.Add;

        FarmScanResult first = await scanner.ScanAsync(Ct);
        await scanner.ScanAsync(Ct);

        FarmSpike spike = first.Spikes.Should().ContainSingle().Subject;
        spike.Item.Id.Should().Be("paid");
        spike.Signal.NormalPrice.Should().Be(25_000);
        spike.Signal.CurrentPrice.Should().Be(120_000);
        spike.Quests.Should().Equal("Fuel Shortage");
        notified.Should().ContainSingle("a spike that is still running is not announced again");
    }

    [Fact]
    public async Task A_brief_dip_does_not_notify_again_but_a_new_spike_after_12_hours_does()
    {
        var api = new FakeApi();
        using FarmScanner scanner = Scanner(api);
        int notified = 0;
        scanner.SpikeDetected += _ => notified++;

        await ScanAt(_time.Now, price: 120_000);
        await ScanAt(_time.Now.AddMinutes(10), price: 26_000); // dips back to normal...
        (await ScanAt(_time.Now.AddMinutes(10), price: 110_000)).Spikes.Should().ContainSingle(); // ...and back up
        notified.Should().Be(1, "a dip of a few minutes is the same spike");

        await ScanAt(_time.Now.AddMinutes(10), price: 26_000);
        await ScanAt(_time.Now.AddHours(13), price: 26_000); // unflagged for over 12 hours: it ended
        await ScanAt(_time.Now.AddMinutes(10), price: 110_000);
        notified.Should().Be(2);

        async Task<FarmScanResult> ScanAt(DateTimeOffset at, int price)
        {
            _time.Now = at;
            // A high reading just before now, so the live price alone completes the two-reading confirmation.
            api.SetHistory("paid", Steady(25_000).Append(new HistoricalPricePoint(at.AddMinutes(-30), 80_000, 80_000, 4)));
            api.SetItem(Listed("paid", price));
            return await scanner.ScanAsync(Ct);
        }
    }

    [Fact]
    public async Task Notified_spikes_are_remembered_across_a_restart()
    {
        var store = new FarmAlertStore(Path.Combine(_dir, "farm-alerts.json"));
        var api = new FakeApi().SetItem(Listed("paid", 120_000));
        api.SetHistory("paid", Steady(25_000).Append(new HistoricalPricePoint(_time.Now.AddMinutes(-30), 80_000, 80_000, 4)));

        using (FarmScanner before = Scanner(api, store))
            await before.ScanAsync(Ct);

        using FarmScanner after = Scanner(api, store);
        int notified = 0;
        after.SpikeDetected += _ => notified++;
        await after.ScanAsync(Ct);

        notified.Should().Be(0);
    }

    [Fact]
    public async Task History_is_fetched_once_then_only_when_two_hours_old()
    {
        var api = new FakeApi().SetItem(Listed("bolts", 20_000));
        api.SetHistory("bolts", Steady(20_000));
        using FarmScanner scanner = Scanner(api);

        await scanner.ScanAsync(Ct);
        _time.Now = _time.Now.AddMinutes(10);
        await scanner.ScanAsync(Ct);
        api.HistoryRequests.Should().HaveCount(1, "between history refreshes the live price is enough");

        _time.Now = _time.Now.AddHours(2);
        await scanner.ScanAsync(Ct);
        api.HistoryRequests.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_multiple_comes_from_settings()
    {
        var api = new FakeApi().SetItem(Listed("paid", 105_000));
        api.SetHistory("paid", Steady(25_000).Append(new HistoricalPricePoint(_time.Now.AddMinutes(-30), 100_000, 100_000, 4)));
        using FarmScanner scanner = Scanner(api);

        (await scanner.ScanAsync(Ct)).Spikes.Should().ContainSingle("4.2x is over the default 2.5x");

        _settings = _settings with { FarmSpikeMultiple = 5 };
        (await scanner.ScanAsync(Ct)).Spikes.Should().BeEmpty("4.2x is under 5x");
        scanner.Rules.Should().Be(SpikeRules.Default with { Multiple = 5 });
    }
}
