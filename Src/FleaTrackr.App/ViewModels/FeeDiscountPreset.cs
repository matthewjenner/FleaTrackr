namespace FleaTrackr.App.ViewModels;

/// <summary>
/// A selectable flea-fee discount for the Settings dropdown. <see cref="Percent"/> of null is the
/// "Custom" entry, which reveals a free-entry box instead of setting a fixed value.
/// </summary>
public sealed record FeeDiscountPreset(string Label, double? Percent)
{
    public static readonly FeeDiscountPreset Custom = new("Custom...", null);

    /// <summary>The presets offered, smallest discount first, with Custom last.</summary>
    public static readonly IReadOnlyList<FeeDiscountPreset> All =
    [
        new("None (0%)", 0),
        new("30% - Intelligence Center level 3", 30),
        new("45% - Intelligence Center 3 + high Hideout Management", 45),
        Custom,
    ];

    /// <summary>The fixed preset matching <paramref name="percent"/>, or <see cref="Custom"/>.</summary>
    public static FeeDiscountPreset ForPercent(double percent) =>
        All.FirstOrDefault(p => p.Percent is { } v && Math.Abs(v - percent) < 0.001) ?? Custom;
}
