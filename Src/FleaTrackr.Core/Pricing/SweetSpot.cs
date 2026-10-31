namespace FleaTrackr.Core.Pricing;

/// <summary>
/// Finds the flea listing price that nets the most roubles after the listing fee (the "sweet spot").
///
/// With VO = base value, VR = list price, r = VR/VO, m = 1 - discount, and the live fee rates
/// Ti/Tr, the fee per item is (see <see cref="FleaFee"/>, which this uses for every rouble figure)
///
///   fee = m * VO * (Ti * 4^PO + Tr * r * 4^PR)
///     PO = log10(1/r), raised to ^1.08 when r &lt; 1
///     PR = log10(r),   raised to ^1.08 when r &gt;= 1
///
/// The fee grows faster than the price at high markups, so net = VR - fee rises to a single peak
/// and then falls: past the peak, asking more keeps less. The peak search works in "units of base
/// value" (divide roubles by VO), where the peak ratio depends only on the discount and the rates;
/// rouble results then come from <see cref="FleaFee.Calculate"/>, including its rounding.
/// </summary>
public static class SweetSpot
{
    /// <summary>Net within this fraction of the maximum counts as the "flat band" around the peak.</summary>
    public const double FlatBandTolerance = 0.02;

    /// <summary>The upper search bound for the peak ratio, grown only if net is still rising there.</summary>
    private const double InitialSearchCeiling = 5000;

    /// <summary>Multipliers of base value shown in the price ladder, before the peak rows are added.</summary>
    private static readonly double[] LadderRatios = [5, 10, 25, 50, 75, 100];

    /// <summary>
    /// Fee for one item listed at ratio <paramref name="r"/>, in units of base value, before the
    /// fee is rounded. The continuous form the peak search needs.
    /// </summary>
    public static double FeeUnits(double r, double m, FleaFeeRates rates)
    {
        double x = Math.Log10(r);
        double po, pr;
        if (r >= 1)
        {
            po = Math.Log10(1 / r);
            pr = Math.Pow(x, 1.08);
        }
        else
        {
            po = Math.Pow(Math.Log10(1 / r), 1.08);
            pr = x;
        }
        return m * (rates.OfferRate * Math.Pow(4, po) + rates.RequirementRate * r * Math.Pow(4, pr));
    }

    /// <summary>Net for one item listed at ratio <paramref name="r"/>, in units of base value.</summary>
    public static double NetUnits(double r, double m, FleaFeeRates rates) => r - FeeUnits(r, m, rates);

    /// <summary>
    /// The ratio r (list price / base value) that maximizes net, or null when the price-driven part
    /// of the fee is zero (a 100% discount, or a no-fee event) - net then just grows with price, so
    /// there is no peak. Net is unimodal for r &gt;= 1, so a ternary search converges on it.
    /// </summary>
    public static double? PeakRatio(double m, FleaFeeRates rates)
    {
        if (m <= 0 || rates.RequirementRate <= 0) return null;

        // Low fees push the peak past the usual bound; widen until net is falling there.
        double hi = InitialSearchCeiling;
        while (NetUnits(hi, m, rates) > NetUnits(hi / 2, m, rates) && hi < 1e12) hi *= 10;

        double lo = 1;
        for (int i = 0; i < 200; i++)
        {
            double a = lo + (hi - lo) / 3, b = hi - (hi - lo) / 3;
            if (NetUnits(a, m, rates) < NetUnits(b, m, rates)) lo = a;
            else hi = b;
        }
        return (lo + hi) / 2;
    }

    /// <summary>The fee multiplier m = 1 - discount, from a 0-100 discount percent.</summary>
    public static double Multiplier(double discountPercent) => 1 - Math.Clamp(discountPercent, 0, 100) / 100.0;

    /// <summary>Fee, net, and fee share for one item of <paramref name="basePrice"/> listed at <paramref name="listPrice"/>.</summary>
    public static PricePoint Evaluate(int basePrice, long listPrice, FleaFeeRates rates, double discountPercent) =>
        new(listPrice, FleaFee.Calculate(basePrice, listPrice, rates, discountPercent));

    /// <summary>
    /// The full sweet-spot analysis for one item. Returns null when <paramref name="basePrice"/> is
    /// not positive (no base value means no fee estimate). <paramref name="ceiling"/> is the most
    /// buyers will pay, if known; <paramref name="considered"/> is a price the user is weighing.
    /// </summary>
    public static SweetSpotResult? Calculate(
        int basePrice, FleaFeeRates rates, double discountPercent,
        long? ceiling = null, long? considered = null, int quantity = 1)
    {
        if (basePrice <= 0) return null;
        quantity = Math.Max(1, quantity);
        double m = Multiplier(discountPercent);
        double? peakRatio = PeakRatio(m, rates);

        PricePoint? peak = null;
        PriceBand? band = null;
        if (peakRatio is { } pr)
        {
            peak = Evaluate(basePrice, (long)Math.Round(pr * basePrice), rates, discountPercent);
            band = FlatBand(basePrice, m, rates, pr);
        }

        long? validCeiling = ceiling is > 0 ? ceiling : null;
        (PricePoint? recommended, RecommendationReason reason) =
            Recommend(basePrice, rates, discountPercent, peak, validCeiling);

        PricePoint? consideredPoint = considered is > 0
            ? Evaluate(basePrice, considered.Value, rates, discountPercent)
            : null;

        // The fee formula rounds the whole stack's fee once, so stack totals are computed directly.
        long? StackNet(PricePoint? point) => point is null
            ? null
            : FleaFee.NetSale(basePrice, point.ListPrice, rates, discountPercent, quantity);

        return new SweetSpotResult
        {
            BasePrice = basePrice,
            Rates = rates,
            DiscountPercent = Math.Clamp(discountPercent, 0, 100),
            Quantity = quantity,
            Peak = peak,
            FlatBand = band,
            Ceiling = validCeiling,
            CeilingPoint = validCeiling is { } c ? Evaluate(basePrice, c, rates, discountPercent) : null,
            Recommended = recommended,
            Reason = reason,
            Considered = consideredPoint,
            RecommendedStackNet = StackNet(recommended),
            ConsideredStackNet = StackNet(consideredPoint),
            Ladder = BuildLadder(basePrice, rates, discountPercent, peak),
        };
    }

    /// <summary>
    /// Net-vs-price samples for charting, from base value up to <paramref name="maxPrice"/>. Evenly
    /// spaced in price so the curve's shape reads naturally on a linear axis.
    /// </summary>
    public static IReadOnlyList<PricePoint> Curve(
        int basePrice, FleaFeeRates rates, double discountPercent, long maxPrice, int samples = 160)
    {
        if (basePrice <= 0 || maxPrice <= basePrice || samples < 2) return [];
        var points = new List<PricePoint>(samples);
        for (int i = 0; i < samples; i++)
        {
            long price = basePrice + (long)Math.Round((maxPrice - basePrice) * (double)i / (samples - 1));
            points.Add(Evaluate(basePrice, price, rates, discountPercent));
        }
        return points;
    }

    private static (PricePoint?, RecommendationReason) Recommend(
        int basePrice, FleaFeeRates rates, double discountPercent, PricePoint? peak, long? ceiling)
    {
        if (peak is null)
            return ceiling is { } c
                ? (Evaluate(basePrice, c, rates, discountPercent), RecommendationReason.NoFeeUseCeiling)
                : (null, RecommendationReason.NoFeeNoPeak);

        if (ceiling is null) return (peak, RecommendationReason.Peak);
        if (ceiling.Value < peak.ListPrice)
            return (Evaluate(basePrice, ceiling.Value, rates, discountPercent), RecommendationReason.CeilingBelowPeak);
        return (peak, ceiling.Value > peak.ListPrice
            ? RecommendationReason.PeakBelowCeiling
            : RecommendationReason.Peak);
    }

    /// <summary>
    /// Prices whose net is within <see cref="FlatBandTolerance"/> of the maximum. Net is unimodal,
    /// so each edge is found by bisection on its side of the peak.
    /// </summary>
    private static PriceBand FlatBand(int basePrice, double m, FleaFeeRates rates, double peakRatio)
    {
        double threshold = NetUnits(peakRatio, m, rates) * (1 - FlatBandTolerance);

        // Lower edge: rising side, between r = 1 and the peak.
        double lo = 1, hi = peakRatio;
        for (int i = 0; i < 100; i++)
        {
            double mid = (lo + hi) / 2;
            if (NetUnits(mid, m, rates) < threshold) lo = mid; else hi = mid;
        }
        double low = hi;

        // Upper edge: falling side, past the peak (double out until net drops below the threshold).
        lo = peakRatio;
        hi = peakRatio * 2;
        while (NetUnits(hi, m, rates) >= threshold) hi *= 2;
        for (int i = 0; i < 100; i++)
        {
            double mid = (lo + hi) / 2;
            if (NetUnits(mid, m, rates) >= threshold) lo = mid; else hi = mid;
        }
        double high = lo;

        return new PriceBand((long)Math.Ceiling(low * basePrice), (long)Math.Floor(high * basePrice));
    }

    private static IReadOnlyList<LadderRow> BuildLadder(
        int basePrice, FleaFeeRates rates, double discountPercent, PricePoint? peak)
    {
        var rows = LadderRatios
            .Select(r => new LadderRow($"{r:0}x",
                Evaluate(basePrice, (long)Math.Round(r * basePrice), rates, discountPercent), false))
            .ToList();

        if (peak is not null)
        {
            rows.Add(new LadderRow("Peak", peak, true));
            long overPrice = (long)Math.Round(peak.ListPrice * 1.5);
            rows.Add(new LadderRow("1.5x peak", Evaluate(basePrice, overPrice, rates, discountPercent), false));
        }

        return rows.OrderBy(r => r.Point.ListPrice).ToList();
    }
}

/// <summary>One list price and its estimated fee for a single item, with the derived net and fee share.</summary>
public sealed record PricePoint(long ListPrice, long Fee)
{
    /// <summary>Roubles kept after the fee.</summary>
    public long Net => ListPrice - Fee;

    /// <summary>Fee as a fraction of the list price (0.59 = 59%), or 0 for a zero price.</summary>
    public double FeeShare => ListPrice > 0 ? (double)Fee / ListPrice : 0;
}

/// <summary>An inclusive rouble price range.</summary>
public sealed record PriceBand(long Low, long High);

/// <summary>A labeled row of the price ladder; <see cref="IsPeak"/> marks the sweet-spot row.</summary>
public sealed record LadderRow(string Label, PricePoint Point, bool IsPeak);

/// <summary>Why <see cref="SweetSpotResult.Recommended"/> is what it is.</summary>
public enum RecommendationReason
{
    /// <summary>List at the peak (no ceiling given, or the ceiling is the peak).</summary>
    Peak,

    /// <summary>Buyers will not pay the peak, so list at the ceiling - net still rises up to it.</summary>
    CeilingBelowPeak,

    /// <summary>List at the peak even though buyers would pay more: higher prices net less.</summary>
    PeakBelowCeiling,

    /// <summary>No price-driven fee (100% discount or a no-fee event): net just grows with price, so there is no peak.</summary>
    NoFeeNoPeak,

    /// <summary>No fee: list at whatever buyers will pay.</summary>
    NoFeeUseCeiling,
}

/// <summary>The output of <see cref="SweetSpot.Calculate"/>. Per-item values, plus stack totals for <see cref="Quantity"/>.</summary>
public sealed record SweetSpotResult
{
    public required int BasePrice { get; init; }

    /// <summary>The live fee rates the result was computed with.</summary>
    public required FleaFeeRates Rates { get; init; }

    public required double DiscountPercent { get; init; }
    public required int Quantity { get; init; }

    /// <summary>The net-maximizing list price, or null when there is no fee (and so no peak).</summary>
    public PricePoint? Peak { get; init; }

    /// <summary>Prices netting within 2% of the peak, or null with no peak.</summary>
    public PriceBand? FlatBand { get; init; }

    /// <summary>The market ceiling used, if one was given.</summary>
    public long? Ceiling { get; init; }

    /// <summary>Fee and net at the ceiling, if one was given.</summary>
    public PricePoint? CeilingPoint { get; init; }

    /// <summary>The price to list at: min(ceiling, peak). Null only with no fee and no ceiling.</summary>
    public PricePoint? Recommended { get; init; }

    public required RecommendationReason Reason { get; init; }

    /// <summary>Fee and net at the user's considered price, if one was given.</summary>
    public PricePoint? Considered { get; init; }

    /// <summary>How much more the recommended price nets than the considered price, per item.</summary>
    public long? ConsideredShortfall =>
        Recommended is { } r && Considered is { } c ? r.Net - c.Net : null;

    /// <summary>Total net for the whole stack at the recommended price (the stack's fee is rounded once).</summary>
    public long? RecommendedStackNet { get; init; }

    /// <summary>Total net for the whole stack at the considered price.</summary>
    public long? ConsideredStackNet { get; init; }

    public IReadOnlyList<LadderRow> Ladder { get; init; } = [];
}
