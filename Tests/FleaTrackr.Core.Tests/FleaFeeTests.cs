using FleaTrackr.Core.Pricing;
using AwesomeAssertions;

namespace FleaTrackr.Core.Tests;

/// <summary>
/// The flea fee against hand-computed values of round((VO*Ti*4^PO + VR*Tr*4^PR) * Q * (1 - discount))
/// at the live rates (0.05 / 0.05 when written). The rounding cases pin this implementation's
/// choice (nearest, after the discount); the game's own rounding is unverified (see FleaFee).
/// </summary>
public class FleaFeeTests
{
    private static readonly FleaFeeRates Live = new(0.05, 0.05);

    [Fact]
    public void Matches_the_formula_at_ten_times_base_value()
    {
        // PO = log10(1/10) = -1, PR = log10(10)^1.08 = 1:
        // 10,000 * 0.05 * 4^-1 + 100,000 * 0.05 * 4^1 = 125 + 20,000.
        FleaFee.Calculate(10_000, 100_000, Live).Should().Be(20_125);
    }

    [Fact]
    public void Rounds_to_the_nearest_rouble()
    {
        // Raw fee 1,104.27 -> 1,104.
        FleaFee.Calculate(10_000, 12_000, Live).Should().Be(1_104);
    }

    [Fact]
    public void Listing_below_base_value_uses_the_1_08_exponent_on_the_base_term()
    {
        // VR < VO, so PO = log10(2)^1.08: raw 3,580.75 -> 3,581.
        FleaFee.Calculate(40_000, 20_000, Live).Should().Be(3_581);
    }

    [Fact]
    public void A_stack_is_rounded_once_not_per_item()
    {
        // round(3 * 1,104.27) = 3,313, not 3 * 1,104 = 3,312.
        FleaFee.Calculate(10_000, 12_000, Live, count: 3).Should().Be(3_313);
    }

    [Fact]
    public void Discount_applies_before_rounding()
    {
        // round(1,074.65 * 0.7) = 752; rounding first would give round(1,075 * 0.7) = 753.
        FleaFee.Calculate(10_000, 11_500, Live, discountPercent: 30).Should().Be(752);
        // 20,125 * 0.7 = 14,087.5 rounds half up.
        FleaFee.Calculate(10_000, 100_000, Live, discountPercent: 30).Should().Be(14_088);
    }

    [Fact]
    public void Fee_scales_with_the_live_rates()
    {
        FleaFee.Calculate(50_000, 500_000, Live).Should().Be(100_625);
        FleaFee.Calculate(50_000, 500_000, new FleaFeeRates(0.03, 0.03)).Should().Be(60_375);
        FleaFee.Calculate(50_000, 500_000, new FleaFeeRates(0, 0)).Should().Be(0, "a no-fee event charges nothing");
    }

    [Fact]
    public void Unknown_base_price_yields_no_fee()
    {
        FleaFee.Calculate(basePrice: 0, listPrice: 50_000, Live).Should().Be(0);
        FleaFee.NetSale(basePrice: 0, listPrice: 50_000, Live).Should().Be(50_000);
    }

    [Fact]
    public void Net_sale_is_stack_value_minus_the_stack_fee()
    {
        FleaFee.NetSale(10_000, 12_000, Live, count: 3).Should().Be(36_000 - 3_313);
    }

    [Theory]
    [InlineData(0, 30.0)]
    [InlineData(10, 33.0)]
    [InlineData(51, 45.3)]
    [InlineData(80, 45.3)] // clamped to the elite level
    public void Intelligence_center_discount_scales_with_hideout_management(int level, double percent)
    {
        FleaFee.IntelligenceCenterDiscountPercent(level).Should().BeApproximately(percent, 1e-9);
    }
}
