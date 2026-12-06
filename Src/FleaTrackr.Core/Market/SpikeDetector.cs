namespace FleaTrackr.Core.Market;

/// <summary>
/// The rules for calling a price a spike. The defaults come from backtesting every flea-tradeable
/// barter and food/drink item over October 2026, when a seasonal quest sent PAID AntiRoach spray
/// and WD-40 (100ml) to 8-50x their normal price. At these settings both are flagged within hours
/// of the move, and about one unrelated item a day is flagged in normal trading (several of those
/// being early movers for the same quest). A plain 2x with no confirmation flagged two to three
/// times as many.
/// </summary>
/// <param name="Multiple">How far above its normal price an item must be (2.5 = 2.5x).</param>
/// <param name="ConfirmReadings">How many consecutive readings must be that high - filters one-off listings.</param>
/// <param name="MinTypicalOffers">Ignore items that normally have fewer listings than this - thin markets swing wildly.</param>
/// <param name="BaselineDays">How many days of history make up "normal".</param>
/// <param name="BaselineSkipDays">The most recent days left out of "normal", so a spike does not hide itself.</param>
/// <param name="MinBaselineDays">Days of history needed before an item can be judged at all.</param>
public sealed record SpikeRules(
    double Multiple = 2.5,
    int ConfirmReadings = 2,
    int MinTypicalOffers = 10,
    int BaselineDays = 30,
    int BaselineSkipDays = 2,
    int MinBaselineDays = 10)
{
    public static readonly SpikeRules Default = new();
}

/// <summary>One observation of an item's flea market: the lowest listing price and how many listings there were.</summary>
public sealed record PriceReading(DateTimeOffset Time, int LowestPrice, int? Offers);

/// <summary>Which way a spike is heading.</summary>
public enum SpikeTrend
{
    /// <summary>Still climbing: at least 10% above where it was six hours ago (or since it started).</summary>
    Rising,

    /// <summary>Elevated and roughly flat.</summary>
    Holding,

    /// <summary>Fallen at least 25% from the spike's peak - supply is catching up, but it may still pay.</summary>
    Cooling,
}

/// <summary>A detected spike in one item's price.</summary>
/// <param name="NormalPrice">The item's normal lowest-listing price (median of the baseline days).</param>
/// <param name="CurrentPrice">The latest lowest-listing price.</param>
/// <param name="TypicalOffers">How many listings the item normally has.</param>
/// <param name="CurrentOffers">How many listings it has now, if known.</param>
/// <param name="Since">When the current run of high readings began.</param>
/// <param name="PeakPrice">The highest lowest-listing price seen during this spike.</param>
public sealed record SpikeSignal(
    int NormalPrice,
    int CurrentPrice,
    int TypicalOffers,
    int? CurrentOffers,
    DateTimeOffset Since,
    int PeakPrice,
    SpikeTrend Trend)
{
    /// <summary>Current price as a multiple of normal (8.3 = 8.3x).</summary>
    public double Multiple => NormalPrice > 0 ? (double)CurrentPrice / NormalPrice : 0;

    /// <summary>The spike's peak as a multiple of normal.</summary>
    public double PeakMultiple => NormalPrice > 0 ? (double)PeakPrice / NormalPrice : 0;
}

/// <summary>
/// Spots items selling far above their own normal price - the early sign that something (a quest,
/// an event, a new barter) has created demand worth farming for. Compares each item against its
/// <b>own</b> recent history rather than its base value, because many items always sell at a large
/// multiple of base value. Uses the lowest listing price, which is what a seller actually competes
/// with and is far steadier than the average (one silly listing inflates an average). Pure: history
/// in, verdict out.
/// </summary>
public static class SpikeDetector
{
    private static readonly TimeSpan TrendLookback = TimeSpan.FromHours(6);
    private const double RisingFactor = 1.10;
    private const double CoolingFactor = 0.75;

    /// <summary>
    /// The item's normal price: the median of its daily median lowest prices over the baseline
    /// window (ending <see cref="SpikeRules.BaselineSkipDays"/> before <paramref name="now"/>).
    /// Daily medians first, so the result does not depend on how often the history was sampled
    /// (it is daily for older data, two-hourly for recent). Null when there are too few days.
    /// </summary>
    public static int? NormalPrice(IReadOnlyList<PriceReading> history, DateTimeOffset now, SpikeRules rules)
    {
        List<PriceReading> window = BaselineWindow(history, now, rules);
        List<double> dailyMedians = window
            .GroupBy(r => r.Time.UtcDateTime.Date)
            .Select(g => Median(g.Select(r => (double)r.LowestPrice)))
            .ToList();
        return dailyMedians.Count >= rules.MinBaselineDays ? (int)Math.Round(Median(dailyMedians)) : null;
    }

    /// <summary>
    /// The spike on this item right now, or null if there is none (or not enough history to say).
    /// <paramref name="live"/> is the current market reading, appended after the history when newer.
    /// </summary>
    public static SpikeSignal? Detect(
        IReadOnlyList<PriceReading> history, PriceReading? live, DateTimeOffset now, SpikeRules rules)
    {
        if (NormalPrice(history, now, rules) is not { } normal || normal <= 0) return null;

        List<int> baselineOffers = BaselineWindow(history, now, rules)
            .Where(r => r.Offers is not null).Select(r => r.Offers!.Value).ToList();
        if (baselineOffers.Count == 0) return null; // no way to tell a liquid market from a thin one
        int typicalOffers = (int)Math.Round(Median(baselineOffers.Select(o => (double)o)));
        if (typicalOffers < rules.MinTypicalOffers) return null;

        List<PriceReading> readings = history.Where(r => r.Time <= now).OrderBy(r => r.Time).ToList();
        if (live is not null && live.LowestPrice > 0 && (readings.Count == 0 || live.Time > readings[^1].Time))
            readings.Add(live);

        double threshold = rules.Multiple * normal;
        bool Hot(int i) => readings[i].LowestPrice >= threshold;

        // Confirmation needs the latest readings to be high back to back.
        int runStart = readings.Count;
        while (runStart > 0 && Hot(runStart - 1)) runStart--;
        if (readings.Count - runStart < Math.Max(1, rules.ConfirmReadings)) return null;

        // The spike's start, though, tolerates a lone low reading between high ones (one cheap
        // listing during a spike) - otherwise every dip would make the spike look brand new.
        while (true)
        {
            if (runStart > 0 && Hot(runStart - 1)) runStart--;
            else if (runStart >= 2 && Hot(runStart - 2)) runStart -= 2; // skip a lone dip
            else break;
        }
        int runLength = readings.Count - runStart;

        List<PriceReading> run = readings.GetRange(runStart, runLength);
        PriceReading current = run[^1];
        int peak = run.Max(r => r.LowestPrice);

        return new SpikeSignal(normal, current.LowestPrice, typicalOffers, current.Offers,
            run[0].Time, peak, TrendOf(run, current, peak));
    }

    private static SpikeTrend TrendOf(List<PriceReading> run, PriceReading current, int peak)
    {
        if (current.LowestPrice <= CoolingFactor * peak) return SpikeTrend.Cooling;

        // Compare with six hours ago, or with the start of the spike if it is younger than that.
        PriceReading reference = run.LastOrDefault(r => r.Time <= current.Time - TrendLookback) ?? run[0];
        return current.LowestPrice >= RisingFactor * reference.LowestPrice ? SpikeTrend.Rising : SpikeTrend.Holding;
    }

    private static List<PriceReading> BaselineWindow(IReadOnlyList<PriceReading> history, DateTimeOffset now, SpikeRules rules)
    {
        DateTimeOffset end = now - TimeSpan.FromDays(rules.BaselineSkipDays);
        DateTimeOffset start = end - TimeSpan.FromDays(rules.BaselineDays);
        return history.Where(r => r.Time > start && r.Time <= end && r.LowestPrice > 0).ToList();
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return 0;
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
