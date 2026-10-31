using AwesomeAssertions;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.Core.Tests;

/// <summary>
/// Fees read from the in-game flea listing window (game 1.2, PVP, 2026-10-31, no hideout fee
/// discount), with the base values and fee rates tarkov.dev reported that day (5% / 5%). These are
/// the ground truth <see cref="FleaFee"/> is checked against - if one fails after a change, the
/// change is wrong, not the observation. Re-record them (with the date) if a patch changes fees.
/// </summary>
public class InGameFeeObservationTests
{
    private static readonly FleaFeeRates Live = new(0.05, 0.05);

    private const int BoltsBase = 11_000;
    private const int PliersBase = 8_000;
    private const int DryFuelBase = 42_175;

    [Theory]
    [InlineData(BoltsBase, 11_000, 1_100)]   // at base value
    [InlineData(BoltsBase, 5_500, 985)]      // below base value (the PO^1.08 branch)
    [InlineData(BoltsBase, 27_000, 2_549)]   // raw 2,549.17: rounds to nearest, not up
    [InlineData(BoltsBase, 110_000, 22_138)] // far above base value
    [InlineData(PliersBase, 8_000, 800)]
    [InlineData(PliersBase, 80_000, 16_100)]
    public void Single_item_fees_match_the_game(int basePrice, long listPrice, long gameFee)
    {
        FleaFee.Calculate(basePrice, listPrice, Live).Should().Be(gameFee);
    }

    [Theory]
    [InlineData(126_525, 12_653)] // raw 12,652.5
    [InlineData(90_000, 11_209)]  // raw 11,209.33: rounding up would give 11,210
    public void A_pack_of_three_is_charged_once_on_the_total_price(long boxTotal, long gameFee)
    {
        // The listing box takes the total for all 3; the fee is the per-item price's fee for 3 items,
        // rounded once for the pack.
        FleaFee.Calculate(DryFuelBase, boxTotal / 3, Live, count: 3).Should().Be(gameFee);
    }
}
