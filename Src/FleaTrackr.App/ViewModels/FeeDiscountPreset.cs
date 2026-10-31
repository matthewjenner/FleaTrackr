using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// A selectable flea-fee discount for the Settings dropdown. <see cref="Percent"/> of null is the
/// "Custom" entry, which reveals a free-entry box instead of setting a fixed value. The fixed
/// presets come from <see cref="FleaFee.IntelligenceCenterDiscountPercent"/>: Intelligence Center
/// level 3 gives 30% at Hideout Management 0, rising to 45.3% at the elite level 51.
/// </summary>
public sealed record FeeDiscountPreset(string Label, double? Percent)
{
    public static readonly FeeDiscountPreset Custom = new("Custom...", null);

    /// <summary>The presets offered, smallest discount first, with Custom last.</summary>
    public static readonly IReadOnlyList<FeeDiscountPreset> All =
    [
        new("None (0%)", 0),
        new("30% - Intelligence Center level 3", FleaFee.IntelligenceCenterDiscountPercent(0)),
        new("45.3% - Intelligence Center 3 + elite Hideout Management", FleaFee.IntelligenceCenterDiscountPercent(51)),
        Custom,
    ];

    /// <summary>The fixed preset matching <paramref name="percent"/>, or <see cref="Custom"/>.</summary>
    public static FeeDiscountPreset ForPercent(double percent) =>
        All.FirstOrDefault(p => p.Percent is { } v && Math.Abs(v - percent) < 0.001) ?? Custom;
}
