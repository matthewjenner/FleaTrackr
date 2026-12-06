using System.Globalization;
using AwesomeAssertions;
using FleaTrackr.Core.Market;

namespace FleaTrackr.Core.Tests;

/// <summary>
/// The spike detector against real October 2026 flea histories (the seasonal-quest spike in PAID
/// and WD-40) and against synthetic cases for each rule.
/// </summary>
public class SpikeDetectorTests
{
    private static readonly SpikeRules Rules = SpikeRules.Default;
    private static readonly DateTimeOffset Onset = new(2026, 10, 29, 17, 0, 0, TimeSpan.Zero);

    // ---- Real data ----

    [Fact]
    public void Wd40_is_flagged_within_hours_of_the_october_spike_and_not_before()
    {
        DateTimeOffset? first = FirstFlag(LoadFixture("wd40-100ml.csv"));

        first.Should().NotBeNull();
        first!.Value.Should().BeOnOrAfter(Onset, "nothing before the quest spike is a 2.5x move");
        first.Value.Should().BeBefore(Onset.AddHours(6), "WD-40 jumped 19k -> 96k in one reading on Oct 29");
    }

    [Fact]
    public void Paid_is_flagged_once_its_spike_is_confirmed()
    {
        // PAID's history has a 14-hour gap right after it started climbing (no readings between
        // Oct 29 17:38 and Oct 30 07:38), so the second confirming reading is the morning one.
        DateTimeOffset? first = FirstFlag(LoadFixture("paid.csv"));

        first.Should().NotBeNull();
        first!.Value.Should().BeOnOrAfter(Onset);
        first.Value.Should().BeOnOrBefore(new DateTimeOffset(2026, 10, 30, 8, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Paid_today_still_shows_as_a_spike_even_as_it_cools()
    {
        IReadOnlyList<PriceReading> history = LoadFixture("paid.csv");
        DateTimeOffset now = history[^1].Time;

        SpikeSignal spike = SpikeDetector.Detect(history, live: null, now, Rules)!;

        spike.Should().NotBeNull();
        spike.NormalPrice.Should().BeInRange(20_000, 35_000, "PAID normally sold for about 25-30k");
        spike.Multiple.Should().BeGreaterThan(Rules.Multiple);
        spike.Trend.Should().Be(SpikeTrend.Cooling, "it peaked near 1,000,000 and supply has returned");
    }

    // ---- Rules ----

    [Fact]
    public void A_single_high_reading_is_not_a_spike()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset now = history[^1].Time.AddHours(2);
        history.Add(new PriceReading(now, 40_000, 20));

        SpikeDetector.Detect(history, live: null, now, Rules).Should().BeNull("one listing can be a typo or a troll");
    }

    [Fact]
    public void Two_high_readings_in_a_row_are_a_spike()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset now = history[^1].Time.AddHours(4);
        history.Add(new PriceReading(now.AddHours(-2), 40_000, 20));
        history.Add(new PriceReading(now, 42_000, 15));

        SpikeSignal spike = SpikeDetector.Detect(history, live: null, now, Rules)!;

        spike.NormalPrice.Should().Be(10_000);
        spike.CurrentPrice.Should().Be(42_000);
        spike.Multiple.Should().BeApproximately(4.2, 0.001);
        spike.Since.Should().Be(now.AddHours(-2));
        spike.CurrentOffers.Should().Be(15);
        spike.TypicalOffers.Should().Be(20);
    }

    [Fact]
    public void The_live_reading_counts_as_the_latest_reading()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset lastReading = history[^1].Time.AddHours(2);
        history.Add(new PriceReading(lastReading, 30_000, 20));
        var live = new PriceReading(lastReading.AddMinutes(20), 31_000, 12);

        SpikeSignal spike = SpikeDetector.Detect(history, live, live.Time, Rules)!;

        spike.CurrentPrice.Should().Be(31_000);
        spike.CurrentOffers.Should().Be(12);
    }

    [Fact]
    public void A_lone_dip_does_not_restart_the_spike()
    {
        // As WD-40 did on Nov 2: one cheap listing between high readings.
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset t = history[^1].Time;
        DateTimeOffset onset = t.AddHours(2);
        int[] prices = [40_000, 45_000, 20_000, 42_000, 44_000];
        foreach (int price in prices)
        {
            t = t.AddHours(2);
            history.Add(new PriceReading(t, price, 20));
        }

        SpikeDetector.Detect(history, live: null, t, Rules)!.Since.Should().Be(onset);
    }

    [Fact]
    public void Two_low_readings_in_a_row_do_end_the_spike()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset t = history[^1].Time;
        int[] prices = [40_000, 45_000, 20_000, 18_000, 42_000, 44_000];
        foreach (int price in prices)
        {
            t = t.AddHours(2);
            history.Add(new PriceReading(t, price, 20));
        }

        SpikeDetector.Detect(history, live: null, t, Rules)!.Since.Should().Be(t.AddHours(-2));
    }

    [Fact]
    public void Below_the_multiple_is_not_a_spike()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset now = history[^1].Time.AddHours(4);
        history.Add(new PriceReading(now.AddHours(-2), 24_000, 20));
        history.Add(new PriceReading(now, 24_900, 20));

        SpikeDetector.Detect(history, live: null, now, Rules).Should().BeNull();
        SpikeDetector.Detect(history, live: null, now, Rules with { Multiple = 2 }).Should().NotBeNull(
            "the multiple is a setting");
    }

    [Fact]
    public void Thinly_traded_items_are_ignored()
    {
        List<PriceReading> history = Steady(days: 20, price: 50_000, offers: 6);
        DateTimeOffset now = history[^1].Time.AddHours(4);
        history.Add(new PriceReading(now.AddHours(-2), 300_000, 2));
        history.Add(new PriceReading(now, 300_000, 2));

        SpikeDetector.Detect(history, live: null, now, Rules).Should().BeNull(
            "with a handful of listings one seller can set the price");
    }

    [Fact]
    public void Too_little_history_gives_no_verdict()
    {
        List<PriceReading> history = Steady(days: 5, price: 10_000, offers: 20);
        DateTimeOffset now = history[^1].Time.AddHours(4);
        history.Add(new PriceReading(now.AddHours(-2), 50_000, 20));
        history.Add(new PriceReading(now, 50_000, 20));

        SpikeDetector.Detect(history, live: null, now, Rules).Should().BeNull();
    }

    [Fact]
    public void The_latest_days_are_left_out_of_normal_so_a_spike_cannot_hide_itself()
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset start = history[^1].Time;
        for (int h = 2; h <= 40; h += 2) history.Add(new PriceReading(start.AddHours(h), 60_000, 20));
        DateTimeOffset now = start.AddHours(40);

        SpikeDetector.NormalPrice(history, now, Rules).Should().Be(10_000);
        SpikeDetector.Detect(history, live: null, now, Rules)!.Multiple.Should().Be(6);
    }

    [Fact]
    public void Daily_and_two_hourly_history_give_the_same_normal()
    {
        // Older history is one reading a day, recent is every two hours; the median of daily medians
        // must not be dragged toward whichever period has more readings.
        var history = new List<PriceReading>();
        DateTimeOffset t0 = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        for (int d = 0; d < 10; d++) history.Add(new PriceReading(t0.AddDays(d), 10_000, 20));
        for (int d = 10; d < 20; d++)
            for (int h = 0; h < 24; h += 2) history.Add(new PriceReading(t0.AddDays(d).AddHours(h), 12_000, 20));

        SpikeDetector.NormalPrice(history, t0.AddDays(22), Rules).Should().Be(11_000);
    }

    [Theory]
    [InlineData(new[] { 40_000, 44_000, 48_000, 52_000 }, SpikeTrend.Rising)]
    [InlineData(new[] { 40_000, 41_000, 40_500, 40_800 }, SpikeTrend.Holding)]
    [InlineData(new[] { 80_000, 60_000, 50_000, 45_000 }, SpikeTrend.Cooling)]
    public void Trend_follows_the_recent_readings(int[] prices, SpikeTrend expected)
    {
        List<PriceReading> history = Steady(days: 20, price: 10_000, offers: 20);
        DateTimeOffset t = history[^1].Time;
        foreach (int price in prices)
        {
            t = t.AddHours(3);
            history.Add(new PriceReading(t, price, 20));
        }

        SpikeDetector.Detect(history, live: null, t, Rules)!.Trend.Should().Be(expected);
    }

    // ---- Helpers ----

    /// <summary>Replays a history reading by reading and returns when the item is first flagged.</summary>
    private static DateTimeOffset? FirstFlag(IReadOnlyList<PriceReading> history)
    {
        for (int i = 0; i < history.Count; i++)
        {
            DateTimeOffset now = history[i].Time;
            if (SpikeDetector.Detect(history.Take(i + 1).ToList(), live: null, now, Rules) is not null)
                return now;
        }
        return null;
    }

    /// <summary>One reading every two hours for <paramref name="days"/> days at a flat price.</summary>
    private static List<PriceReading> Steady(int days, int price, int offers)
    {
        var list = new List<PriceReading>();
        DateTimeOffset t0 = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        for (int h = 0; h < days * 24; h += 2) list.Add(new PriceReading(t0.AddHours(h), price, offers));
        return list;
    }

    private static IReadOnlyList<PriceReading> LoadFixture(string file) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", file))
            .Where(line => !line.StartsWith('#') && line.Length > 0)
            .Select(line => line.Split(','))
            .Select(f => new PriceReading(
                DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(f[0], CultureInfo.InvariantCulture)),
                int.Parse(f[1], CultureInfo.InvariantCulture),
                f[2].Length == 0 ? null : int.Parse(f[2], CultureInfo.InvariantCulture)))
            .ToList();
}
