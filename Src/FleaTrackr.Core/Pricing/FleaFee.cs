namespace FleaTrackr.Core.Pricing;

/// <summary>
/// The flea market's two fee rates: <see cref="OfferRate"/> (Ti, applied to the item's value) and
/// <see cref="RequirementRate"/> (Tr, applied to the asking price). They are live game config -
/// <c>RagFair.communityItemTax</c> / <c>communityRequirementTax</c> (percent), which tarkov.dev
/// publishes divided by 100 as <c>fleaMarket.sellOfferFeeRate</c> / <c>sellRequirementFeeRate</c>.
/// They change between game builds (5% live in October 2026; older builds used 3%) and can drop
/// to 0 in no-fee events, so they are always passed in rather than hard-coded.
/// </summary>
public sealed record FleaFeeRates(double OfferRate, double RequirementRate)
{
    /// <summary>
    /// The rates as last seen in the game data (October 2026). Only a fallback for when the API
    /// omits the flea-market settings; normal operation always uses the live values.
    /// </summary>
    public static readonly FleaFeeRates LastKnown = new(0.05, 0.05);

    /// <summary>True when listing costs nothing (e.g. a no-fee event).</summary>
    public bool IsFree => OfferRate <= 0 && RequirementRate <= 0;
}

/// <summary>
/// Estimated Escape from Tarkov flea-market listing fee:
///
///   fee = round((VO*Ti*4^PO + VR*Tr*4^PR) * Q * (1 - discount))
///     VO = item base value, VR = list price per item, Q = quantity, Ti/Tr = live fee rates
///     PO = log10(VO/VR), PR = log10(VR/VO)
///     PO is raised to ^1.08 when VR &lt; VO; PR is raised to ^1.08 when VR &gt;= VO
///
/// Provenance, so the confidence of each part is clear:
/// - Ti/Tr are <b>live game config</b> (see <see cref="FleaFeeRates"/>), so they track the current
///   game build.
/// - <b>Verified in game</b> (1.2, 2026-10-31, see <c>InGameFeeObservationTests</c>): the formula
///   at, below, and far above base value; the 5% live rates; rounding to the nearest rouble (not
///   up, as tarkov.dev's calculator does); and packs - the listing box takes the total for the
///   pack, and the fee is the per-item price's fee for Q items, rounded once.
/// - <b>Not verified</b>: the discount. Intelligence Center level 3 takes 30% off, scaled up by
///   the Hideout Management skill (see <see cref="IntelligenceCenterDiscountPercent"/>); that rule
///   and applying it before rounding come from tarkov.dev's calculator and SPT respectively.
///
/// The game may also value a worn, partly used, or kitted item differently from its base value,
/// and a few items may carry a per-item fee modifier that tarkov.dev does not publish. The in-game
/// listing window is the authority; callers must label this an estimate.
/// </summary>
public static class FleaFee
{
    /// <summary>
    /// Estimated fee in roubles to list <paramref name="count"/> items of <paramref name="basePrice"/>
    /// at <paramref name="listPrice"/> each. Returns 0 when either price is unknown/non-positive, so a
    /// missing base price yields no fee rather than a wrong one. <paramref name="discountPercent"/>
    /// (0-100) is the hideout fee discount.
    /// </summary>
    public static long Calculate(
        int basePrice, long listPrice, FleaFeeRates rates, double discountPercent = 0, double count = 1)
    {
        if (basePrice <= 0 || listPrice <= 0 || count <= 0) return 0;

        double vo = basePrice;
        double vr = listPrice;
        double po = Math.Log10(vo / vr);
        double pr = Math.Log10(vr / vo);

        if (vr < vo) po = Math.Pow(po, 1.08);
        else pr = Math.Pow(pr, 1.08);

        double tax = vo * rates.OfferRate * Math.Pow(4, po) * count
                   + vr * rates.RequirementRate * Math.Pow(4, pr) * count;
        double fee = tax * (1 - Math.Clamp(discountPercent, 0, 100) / 100.0);

        return fee > 0 ? (long)Math.Round(fee, MidpointRounding.AwayFromZero) : 0;
    }

    /// <summary>Net roubles from listing: list price times quantity, minus the estimated fee.</summary>
    public static long NetSale(
        int basePrice, long listPrice, FleaFeeRates rates, double discountPercent = 0, int count = 1) =>
        listPrice * count - Calculate(basePrice, listPrice, rates, discountPercent, count);

    /// <summary>
    /// The fee discount from an Intelligence Center at level 3, as a percent: 30% scaled by the
    /// Hideout Management skill, <c>30 * (1 + level/100)</c> - 30% at level 0, 45.3% at the elite
    /// level 51. Without Intelligence Center level 3 there is no discount.
    /// </summary>
    public static double IntelligenceCenterDiscountPercent(int hideoutManagementLevel) =>
        30 * (1 + 0.01 * Math.Clamp(hideoutManagementLevel, 0, 51));
}
