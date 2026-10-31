using AwesomeAssertions;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.Core.Tests;

public class SweetSpotTests
{
    private const double NoDiscount = 1.0; // m = 1 - discount

    /// <summary>The live fee rates when this was written (game data: sellOfferFeeRate / sellRequirementFeeRate).</summary>
    private static readonly FleaFeeRates Live = new(0.05, 0.05);

    // ---- At the live rates ----

    [Fact]
    public void Net_and_fee_at_live_rates()
    {
        SweetSpot.NetUnits(10, NoDiscount, Live).Should().BeApproximately(7.99, 0.01);
        SweetSpot.FeeUnits(10, NoDiscount, Live).Should().BeApproximately(2.01, 0.01);
    }

    [Fact]
    public void Peak_at_live_rates_is_about_51_times_base_value()
    {
        double peak = SweetSpot.PeakRatio(NoDiscount, Live)!.Value;

        peak.Should().BeApproximately(51.53, 0.05);
        SweetSpot.NetUnits(peak, NoDiscount, Live).Should().BeApproximately(20.83, 0.01);
        (SweetSpot.FeeUnits(peak, NoDiscount, Live) / peak).Should().BeApproximately(0.596, 0.005);
    }

    [Fact]
    public void Higher_fee_rates_give_a_lower_peak_ratio()
    {
        SweetSpot.PeakRatio(NoDiscount, Live)!.Value
            .Should().BeLessThan(SweetSpot.PeakRatio(NoDiscount, new FleaFeeRates(0.03, 0.03))!.Value);
    }

    [Fact]
    public void Higher_discount_gives_a_higher_peak_ratio()
    {
        double none = SweetSpot.PeakRatio(SweetSpot.Multiplier(0), Live)!.Value;
        double thirty = SweetSpot.PeakRatio(SweetSpot.Multiplier(30), Live)!.Value;
        double fortyFive = SweetSpot.PeakRatio(SweetSpot.Multiplier(45.3), Live)!.Value;

        thirty.Should().BeGreaterThan(none);
        fortyFive.Should().BeGreaterThan(thirty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(45.3)]
    [InlineData(95)]
    public void Net_at_the_peak_beats_half_and_double_the_peak(double discount)
    {
        double m = SweetSpot.Multiplier(discount);
        double peak = SweetSpot.PeakRatio(m, Live)!.Value;

        SweetSpot.NetUnits(peak, m, Live).Should().BeGreaterThan(SweetSpot.NetUnits(peak * 0.5, m, Live));
        SweetSpot.NetUnits(peak, m, Live).Should().BeGreaterThan(SweetSpot.NetUnits(peak * 2, m, Live));
    }

    [Fact]
    public void No_fee_means_no_peak()
    {
        SweetSpot.PeakRatio(0, Live).Should().BeNull("a 100% discount removes the fee");
        SweetSpot.PeakRatio(NoDiscount, new FleaFeeRates(0, 0)).Should().BeNull("a no-fee event removes it too");

        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, discountPercent: 100)!;
        result.Peak.Should().BeNull();
        result.Recommended.Should().BeNull();
        result.Reason.Should().Be(RecommendationReason.NoFeeNoPeak);
    }

    [Fact]
    public void Calculate_scales_the_peak_to_roubles()
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, Live, discountPercent: 0)!;

        result.Peak!.ListPrice.Should().BeCloseTo(515_300, 500);
        result.Peak.Net.Should().BeCloseTo(208_280, 300);
        result.Peak.FeeShare.Should().BeApproximately(0.596, 0.005);
        result.Recommended.Should().Be(result.Peak);
        result.Reason.Should().Be(RecommendationReason.Peak);
        result.Rates.Should().Be(Live);
    }

    [Fact]
    public void Rouble_figures_come_from_the_fee_module()
    {
        // One fee implementation: the sweet spot's figures are FleaFee's, rounding included.
        SweetSpot.Evaluate(10_000, 100_000, Live, 30).Fee
            .Should().Be(FleaFee.Calculate(10_000, 100_000, Live, 30));
    }

    [Fact]
    public void Flat_band_brackets_the_peak_within_two_percent()
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, Live, discountPercent: 0)!;
        PriceBand band = result.FlatBand!;
        long maxNet = result.Peak!.Net;

        band.Low.Should().BeLessThan(result.Peak.ListPrice);
        band.High.Should().BeGreaterThan(result.Peak.ListPrice);
        SweetSpot.Evaluate(10_000, band.Low, Live, 0).Net.Should().BeGreaterThanOrEqualTo((long)(maxNet * 0.98) - 1);
        SweetSpot.Evaluate(10_000, band.High, Live, 0).Net.Should().BeGreaterThanOrEqualTo((long)(maxNet * 0.98) - 1);
        // Just outside the band falls below the threshold.
        SweetSpot.Evaluate(10_000, (long)(band.Low * 0.95), Live, 0).Net.Should().BeLessThan((long)(maxNet * 0.98));
        SweetSpot.Evaluate(10_000, (long)(band.High * 1.05), Live, 0).Net.Should().BeLessThan((long)(maxNet * 0.98));
    }

    [Theory]
    [InlineData(300_000)]   // below the ~515k peak
    [InlineData(5_000_000)] // above it
    public void Recommendation_is_the_lower_of_ceiling_and_peak(long ceiling)
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, Live, discountPercent: 0, ceiling: ceiling)!;

        result.Recommended!.ListPrice.Should().Be(Math.Min(ceiling, result.Peak!.ListPrice));
    }

    [Fact]
    public void Ceiling_below_peak_recommends_the_ceiling()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 0, ceiling: 300_000)!;

        result.Reason.Should().Be(RecommendationReason.CeilingBelowPeak);
        result.Recommended!.ListPrice.Should().Be(300_000);
    }

    [Fact]
    public void Ceiling_above_peak_recommends_the_peak_and_the_ceiling_nets_less()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 0, ceiling: 5_000_000)!;

        result.Reason.Should().Be(RecommendationReason.PeakBelowCeiling);
        result.Recommended.Should().Be(result.Peak);
        result.CeilingPoint!.Net.Should().BeLessThan(result.Peak!.Net);
    }

    [Fact]
    public void Considered_price_reports_its_shortfall_against_the_recommendation()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 0, considered: 400_000)!;

        result.Considered!.ListPrice.Should().Be(400_000);
        result.Considered.Net.Should().Be(400_000 - result.Considered.Fee);
        result.ConsideredShortfall.Should().Be(result.Recommended!.Net - result.Considered.Net);
        result.ConsideredShortfall.Should().BePositive();
    }

    [Fact]
    public void Stack_net_rounds_the_stack_fee_once()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 30, considered: 400_000, quantity: 7)!;

        result.RecommendedStackNet.Should().Be(FleaFee.NetSale(10_000, result.Recommended!.ListPrice, Live, 30, 7));
        result.ConsideredStackNet.Should().Be(FleaFee.NetSale(10_000, 400_000, Live, 30, 7));
        result.ConsideredStackNet!.Value.Should().BeCloseTo(result.Considered!.Net * 7, 7, "per-item and stack rounding differ by at most a rouble per item");
    }

    [Fact]
    public void Ladder_is_sorted_by_price_and_marks_only_the_peak()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 0)!;

        result.Ladder.Select(r => r.Label).Should().Equal("5x", "10x", "25x", "50x", "Peak", "75x", "1.5x peak", "100x");
        result.Ladder.Select(r => r.Point.ListPrice).Should().BeInAscendingOrder();
        result.Ladder.Should().ContainSingle(r => r.IsPeak).Which.Point.Should().Be(result.Peak);
    }

    [Fact]
    public void Unknown_base_value_yields_no_result()
    {
        SweetSpot.Calculate(basePrice: 0, Live, discountPercent: 0).Should().BeNull();
    }

    [Fact]
    public void Curve_peaks_near_the_sweet_spot()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, Live, 0)!;
        IReadOnlyList<PricePoint> curve = SweetSpot.Curve(10_000, Live, 0, maxPrice: 1_300_000);

        PricePoint best = curve.MaxBy(p => p.Net)!;
        best.ListPrice.Should().BeCloseTo(result.Peak!.ListPrice, 10_000);
    }
}
