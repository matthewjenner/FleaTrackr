using AwesomeAssertions;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.Core.Tests;

public class SweetSpotTests
{
    private const double NoDiscount = 1.0; // m = 1 - discount

    [Theory]
    [InlineData(10, 8.79, 1.21)]
    [InlineData(40, 27.95, 12.05)]
    [InlineData(100, 43.78, 56.22)]
    public void Net_and_fee_match_reference_values_in_base_value_units(double r, double net, double fee)
    {
        SweetSpot.NetUnits(r, NoDiscount).Should().BeApproximately(net, 0.01);
        SweetSpot.FeeUnits(r, NoDiscount).Should().BeApproximately(fee, 0.01);
    }

    [Fact]
    public void Peak_without_discount_matches_reference_values()
    {
        double peak = SweetSpot.PeakRatio(NoDiscount)!.Value;

        peak.Should().BeApproximately(107.9, 0.1);
        SweetSpot.NetUnits(peak, NoDiscount).Should().BeApproximately(43.98, 0.01);
        (SweetSpot.FeeUnits(peak, NoDiscount) / peak).Should().BeApproximately(0.59, 0.005);
    }

    [Fact]
    public void Higher_discount_gives_a_higher_peak_ratio()
    {
        double none = SweetSpot.PeakRatio(SweetSpot.Multiplier(0))!.Value;
        double thirty = SweetSpot.PeakRatio(SweetSpot.Multiplier(30))!.Value;
        double fortyFive = SweetSpot.PeakRatio(SweetSpot.Multiplier(45))!.Value;

        thirty.Should().BeGreaterThan(none);
        fortyFive.Should().BeGreaterThan(thirty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(95)]
    public void Net_at_the_peak_beats_half_and_double_the_peak(double discount)
    {
        double m = SweetSpot.Multiplier(discount);
        double peak = SweetSpot.PeakRatio(m)!.Value;

        SweetSpot.NetUnits(peak, m).Should().BeGreaterThan(SweetSpot.NetUnits(peak * 0.5, m));
        SweetSpot.NetUnits(peak, m).Should().BeGreaterThan(SweetSpot.NetUnits(peak * 2, m));
    }

    [Fact]
    public void Full_discount_has_no_peak()
    {
        SweetSpot.PeakRatio(0).Should().BeNull();

        SweetSpotResult result = SweetSpot.Calculate(10_000, discountPercent: 100)!;
        result.Peak.Should().BeNull();
        result.Recommended.Should().BeNull();
        result.Reason.Should().Be(RecommendationReason.NoFeeNoPeak);
    }

    [Fact]
    public void Calculate_scales_the_peak_to_roubles()
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, discountPercent: 0)!;

        result.Peak!.ListPrice.Should().BeCloseTo(1_079_000, 1_000);
        result.Peak.Net.Should().BeCloseTo(439_800, 500);
        result.Peak.FeeShare.Should().BeApproximately(0.59, 0.005);
        result.Recommended.Should().Be(result.Peak);
        result.Reason.Should().Be(RecommendationReason.Peak);
    }

    [Fact]
    public void Flat_band_brackets_the_peak_within_two_percent()
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, discountPercent: 0)!;
        PriceBand band = result.FlatBand!;
        long maxNet = result.Peak!.Net;

        band.Low.Should().BeLessThan(result.Peak.ListPrice);
        band.High.Should().BeGreaterThan(result.Peak.ListPrice);
        SweetSpot.Evaluate(10_000, band.Low, 0).Net.Should().BeGreaterThanOrEqualTo((long)(maxNet * 0.98) - 1);
        SweetSpot.Evaluate(10_000, band.High, 0).Net.Should().BeGreaterThanOrEqualTo((long)(maxNet * 0.98) - 1);
        // Just outside the band falls below the threshold.
        SweetSpot.Evaluate(10_000, (long)(band.Low * 0.95), 0).Net.Should().BeLessThan((long)(maxNet * 0.98));
        SweetSpot.Evaluate(10_000, (long)(band.High * 1.05), 0).Net.Should().BeLessThan((long)(maxNet * 0.98));
    }

    [Theory]
    [InlineData(300_000)]   // below the ~1.08M peak
    [InlineData(5_000_000)] // above it
    public void Recommendation_is_the_lower_of_ceiling_and_peak(long ceiling)
    {
        SweetSpotResult result = SweetSpot.Calculate(basePrice: 10_000, discountPercent: 0, ceiling: ceiling)!;

        result.Recommended!.ListPrice.Should().Be(Math.Min(ceiling, result.Peak!.ListPrice));
    }

    [Fact]
    public void Ceiling_below_peak_recommends_the_ceiling()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 0, ceiling: 300_000)!;

        result.Reason.Should().Be(RecommendationReason.CeilingBelowPeak);
        result.Recommended!.ListPrice.Should().Be(300_000);
    }

    [Fact]
    public void Ceiling_above_peak_recommends_the_peak_and_the_ceiling_nets_less()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 0, ceiling: 5_000_000)!;

        result.Reason.Should().Be(RecommendationReason.PeakBelowCeiling);
        result.Recommended.Should().Be(result.Peak);
        result.CeilingPoint!.Net.Should().BeLessThan(result.Peak!.Net);
    }

    [Fact]
    public void Considered_price_reports_its_shortfall_against_the_recommendation()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 0, considered: 400_000)!;

        result.Considered!.ListPrice.Should().Be(400_000);
        result.Considered.Net.Should().Be(400_000 - result.Considered.Fee);
        result.ConsideredShortfall.Should().Be(result.Recommended!.Net - result.Considered.Net);
        result.ConsideredShortfall.Should().BePositive();
    }

    [Fact]
    public void Stack_net_is_per_item_net_times_quantity()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 30, considered: 400_000, quantity: 7)!;

        result.RecommendedStackNet.Should().Be(result.Recommended!.Net * 7);
        result.ConsideredStackNet.Should().Be(result.Considered!.Net * 7);
    }

    [Fact]
    public void Fee_agrees_with_the_existing_flea_fee_estimate()
    {
        // Same formula as FleaFee, so the new tab and the existing profit numbers never disagree.
        SweetSpot.Evaluate(50_000, 500_000, 30).Fee
            .Should().BeCloseTo(FleaFee.Calculate(50_000, 500_000, 30), 1);
        SweetSpot.Evaluate(40_000, 20_000, 0).Fee
            .Should().BeCloseTo(FleaFee.Calculate(40_000, 20_000), 1);
    }

    [Fact]
    public void Ladder_is_sorted_by_price_and_marks_only_the_peak()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 0)!;

        result.Ladder.Select(r => r.Label).Should().Equal("5x", "10x", "25x", "50x", "75x", "100x", "Peak", "1.5x peak");
        result.Ladder.Select(r => r.Point.ListPrice).Should().BeInAscendingOrder();
        result.Ladder.Should().ContainSingle(r => r.IsPeak).Which.Point.Should().Be(result.Peak);
    }

    [Fact]
    public void Unknown_base_value_yields_no_result()
    {
        SweetSpot.Calculate(basePrice: 0, discountPercent: 0).Should().BeNull();
    }

    [Fact]
    public void Curve_peaks_near_the_sweet_spot()
    {
        SweetSpotResult result = SweetSpot.Calculate(10_000, 0)!;
        IReadOnlyList<PricePoint> curve = SweetSpot.Curve(10_000, 0, maxPrice: 2_500_000);

        PricePoint best = curve.MaxBy(p => p.Net)!;
        best.ListPrice.Should().BeCloseTo(result.Peak!.ListPrice, 20_000);
    }
}
