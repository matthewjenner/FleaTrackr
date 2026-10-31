using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FleaTrackr.App.Services;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// Backs the "Sweet spot listing price" section of the Search detail pane: the flea list price that
/// nets the most after the listing fee (<see cref="SweetSpot"/>). Inputs are free text so an empty
/// optional field simply means "not given"; the base value is prefilled from the selected item but
/// stays editable. The fee discount comes from Settings. All math lives in Core - this only parses
/// inputs and formats the result.
/// </summary>
public sealed partial class SweetSpotViewModel : ViewModelBase
{
    private const string Dash = "-";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly Func<AppSettings> _settings;

    public SweetSpotViewModel(Func<AppSettings>? settings = null)
    {
        _settings = settings ?? (() => new AppSettings());
        Recompute();
    }

    // ---- Inputs ----

    [ObservableProperty] private string _basePriceText = "";
    [ObservableProperty] private string _ceilingText = "";
    [ObservableProperty] private string _consideredText = "";
    [ObservableProperty] private string _quantityText = "1";

    partial void OnBasePriceTextChanged(string value) => Recompute();
    partial void OnCeilingTextChanged(string value) => Recompute();
    partial void OnConsideredTextChanged(string value) => Recompute();
    partial void OnQuantityTextChanged(string value) => Recompute();

    /// <summary>
    /// The flea market's live fee rates for the current economy, set by the Search tab once fetched.
    /// Until then the last-known rates stand in.
    /// </summary>
    [ObservableProperty] private FleaFeeRates _rates = FleaFeeRates.LastKnown;

    partial void OnRatesChanged(FleaFeeRates value) => Recompute();

    /// <summary>Hint for the ceiling box: the item's current flea price, as a starting point.</summary>
    [ObservableProperty] private string _ceilingPlaceholder = "Optional";

    // ---- Outputs ----

    /// <summary>The last computed result, or null when the inputs are not usable.</summary>
    [ObservableProperty] private SweetSpotResult? _result;

    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private string? _inputError;
    [ObservableProperty] private string _discountText = "";

    [ObservableProperty] private string _peakPriceText = Dash;
    [ObservableProperty] private string _peakFeeText = Dash;
    [ObservableProperty] private string _peakNetText = Dash;
    [ObservableProperty] private string _peakFeeShareText = Dash;
    [ObservableProperty] private string _flatBandText = Dash;

    [ObservableProperty] private string _recommendedPriceText = Dash;
    [ObservableProperty] private string _recommendationText = "";
    [ObservableProperty] private bool _isRecommendationWarning;
    [ObservableProperty] private string _stackText = "";

    [ObservableProperty] private bool _hasConsidered;
    [ObservableProperty] private string _consideredFeeText = Dash;
    [ObservableProperty] private string _consideredNetText = Dash;
    [ObservableProperty] private string _consideredCompareText = "";

    public ObservableCollection<LadderRowViewModel> Ladder { get; } = [];

    /// <summary>Net-vs-price samples for the chart, plus its markers and range labels.</summary>
    [ObservableProperty] private IReadOnlyList<PricePoint>? _curve;
    [ObservableProperty] private long? _chartPeakPrice;
    [ObservableProperty] private long? _chartMarkerPrice;
    [ObservableProperty] private long? _chartBandLow;
    [ObservableProperty] private long? _chartBandHigh;
    [ObservableProperty] private string _chartMinText = "";
    [ObservableProperty] private string _chartMaxText = "";

    /// <summary>
    /// Prefills the base value (and ceiling hint) from a newly selected item. The ceiling, considered
    /// price, and quantity belonged to the previous item, so they reset.
    /// </summary>
    public void LoadItem(Item? item)
    {
        int? flea = item?.FleaSell?.PriceRub ?? item?.LastLowPrice;
        CeilingPlaceholder = flea is { } f ? $"Optional (flea now {Rub(f)})" : "Optional";
        CeilingText = ConsideredText = "";
        QuantityText = "1";
        BasePriceText = item is { BasePrice: > 0 } i ? i.BasePrice.ToString(Invariant) : "";
    }

    /// <summary>Recalculates from the current inputs and discount setting (also called when Settings change).</summary>
    public void Recompute()
    {
        double discount = _settings().FleaFeeReductionPercent;
        DiscountText = $"Fee rates: {Percent(Rates.OfferRate)} of base value, {Percent(Rates.RequirementRate)} of price (live). "
            + $"Your discount: {discount.ToString("0.#", Invariant)}% (change it in Settings).";

        InputError = null;
        long? basePrice = ParsePrice(BasePriceText, out bool baseBad);
        long? ceiling = ParsePrice(CeilingText, out bool ceilingBad);
        long? considered = ParsePrice(ConsideredText, out bool consideredBad);
        long? quantity = ParsePrice(QuantityText, out bool quantityBad);

        if (baseBad || ceilingBad || consideredBad || quantityBad)
            InputError = "Enter whole numbers of roubles (commas are fine).";
        else if (basePrice is null)
            InputError = "Enter the item's base value to find its sweet spot.";
        else if (basePrice > int.MaxValue)
            InputError = "That base value is too large.";

        SweetSpotResult? result = InputError is null
            ? SweetSpot.Calculate((int)basePrice!.Value, Rates, discount, ceiling, considered,
                (int)Math.Clamp(quantity ?? 1, 1, 1_000_000))
            : null;
        Apply(result);
    }

    private void Apply(SweetSpotResult? r)
    {
        Result = r;
        HasResult = r is not null;
        Ladder.Clear();

        if (r is null)
        {
            PeakPriceText = PeakFeeText = PeakNetText = PeakFeeShareText = FlatBandText = RecommendedPriceText = Dash;
            RecommendationText = StackText = ConsideredCompareText = "";
            IsRecommendationWarning = HasConsidered = false;
            Curve = null;
            ChartPeakPrice = ChartMarkerPrice = ChartBandLow = ChartBandHigh = null;
            ChartMinText = ChartMaxText = "";
            return;
        }

        PeakPriceText = r.Peak is { } p ? RubWithUnit(p.ListPrice) : Dash;
        PeakFeeText = r.Peak is { } pf ? RubWithUnit(pf.Fee) : Dash;
        PeakNetText = r.Peak is { } pn ? RubWithUnit(pn.Net) : Dash;
        PeakFeeShareText = r.Peak is { } ps ? Share(ps.FeeShare) : Dash;
        FlatBandText = r.FlatBand is { } b ? $"{Rub(b.Low)} - {Rub(b.High)} RUB" : Dash;

        RecommendedPriceText = r.Recommended is { } rec ? RubWithUnit(rec.ListPrice) : Dash;
        RecommendationText = Explain(r);
        IsRecommendationWarning = r.Reason == RecommendationReason.PeakBelowCeiling;
        StackText = r.RecommendedStackNet is { } stack
            ? r.Quantity > 1
                ? $"Selling {r.Quantity:N0} in one listing: type {RubWithUnit(r.Recommended!.ListPrice * r.Quantity)} in the price box "
                  + $"(the box takes the total for all {r.Quantity:N0}). You keep {RubWithUnit(stack)} in total."
                : ""
            : "";

        HasConsidered = r.Considered is not null;
        if (r.Considered is { } c)
        {
            ConsideredFeeText = $"{RubWithUnit(c.Fee)} ({Share(c.FeeShare)} of the price)";
            ConsideredNetText = r.Quantity > 1
                ? $"{RubWithUnit(c.Net)} each, {RubWithUnit(r.ConsideredStackNet!.Value)} for the stack"
                : RubWithUnit(c.Net);
            ConsideredCompareText = r.ConsideredShortfall switch
            {
                null => "",
                > 0 and var s => $"Nets {RubWithUnit(s)} less per item than the recommended price.",
                < 0 and var s => $"Nets {RubWithUnit(-s)} more per item than the recommended price, but buyers may not pay it.",
                _ => "Nets the same as the recommended price.",
            };
        }
        else
        {
            ConsideredFeeText = ConsideredNetText = Dash;
            ConsideredCompareText = "";
        }

        foreach (LadderRow row in r.Ladder)
            Ladder.Add(new LadderRowViewModel(row));

        UpdateChart(r);
    }

    private void UpdateChart(SweetSpotResult r)
    {
        // Show the falloff past the peak, and stretch to include the user's prices if they sit beyond it.
        long reach = r.Peak is { } p ? (long)(p.ListPrice * 2.5) : r.BasePrice * 100L;
        if (r.Ceiling is { } c) reach = Math.Max(reach, (long)(c * 1.1));
        if (r.Considered is { } k) reach = Math.Max(reach, (long)(k.ListPrice * 1.1));

        Curve = SweetSpot.Curve(r.BasePrice, r.Rates, r.DiscountPercent, reach);
        ChartPeakPrice = r.Peak?.ListPrice;
        ChartMarkerPrice = r.Considered?.ListPrice;
        ChartBandLow = r.FlatBand?.Low;
        ChartBandHigh = r.FlatBand?.High;
        ChartMinText = Rub(r.BasePrice);
        ChartMaxText = Rub(reach);
    }

    private static string Explain(SweetSpotResult r) => r.Reason switch
    {
        RecommendationReason.Peak =>
            "List at the peak. Prices in the flat band net almost the same, so you can undercut a little and lose very little.",
        RecommendationReason.CeilingBelowPeak =>
            $"Buyers will not pay the {RubWithUnit(r.Peak!.ListPrice)} peak, so list at your ceiling. Below the peak, every extra rouble you ask still nets more.",
        RecommendationReason.PeakBelowCeiling => r.CeilingPoint!.Net < 0
            ? $"Do not list higher than the peak: above it the fee grows faster than the price. At your {RubWithUnit(r.Ceiling!.Value)} ceiling the fee would be more than the price - you would lose {RubWithUnit(-r.CeilingPoint.Net)} per item."
            : $"Do not list higher than the peak: above it the fee grows faster than the price. At your {RubWithUnit(r.Ceiling!.Value)} ceiling you would keep only {RubWithUnit(r.CeilingPoint.Net)}, which is {RubWithUnit(r.Peak!.Net - r.CeilingPoint.Net)} less per item.",
        RecommendationReason.NoFeeNoPeak =>
            "There is no price-based listing fee right now (a 100% discount or a no-fee event), so there is no peak - net simply grows with the price. Enter a ceiling to get a recommendation.",
        RecommendationReason.NoFeeUseCeiling =>
            "With no fee, list at the highest price buyers will pay.",
        _ => "",
    };

    /// <summary>Parses an optional whole-rouble amount. Empty means "not given"; bad sets <paramref name="invalid"/>.</summary>
    private static long? ParsePrice(string? text, out bool invalid)
    {
        invalid = false;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (long.TryParse(text.Trim(), NumberStyles.AllowThousands, Invariant, out long v) && v > 0) return v;
        invalid = true;
        return null;
    }

    private static string Rub(long value) => value.ToString("N0", Invariant);
    private static string RubWithUnit(long value) => $"{Rub(value)} RUB";
    private static string Percent(double rate) => (rate * 100).ToString("0.##", Invariant) + "%";
    private static string Share(double fraction) => (fraction * 100).ToString("0.0", Invariant) + "%";
}

/// <summary>One preformatted row of the sweet-spot price ladder.</summary>
public sealed class LadderRowViewModel(LadderRow row)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public string Label => row.Label;
    public string ListPriceText => row.Point.ListPrice.ToString("N0", Invariant);
    public string FeeText => row.Point.Fee.ToString("N0", Invariant);
    public string FeeShareText => (row.Point.FeeShare * 100).ToString("0.0", Invariant) + "%";
    public string NetText => row.Point.Net.ToString("N0", Invariant);
    public bool IsPeak => row.IsPeak;
}
