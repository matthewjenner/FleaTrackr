using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using FleaTrackr.App.Services;
using FleaTrackr.Core.Market;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// One spiking item in the Farm Finder list: its normal and current lowest flea price, how many
/// times normal that is, listings now vs usual, which way it is heading, when it started, and the
/// quests that take it. Immutable - rows are rebuilt on every scan.
/// </summary>
public sealed class FarmRowViewModel
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public FarmRowViewModel(FarmSpike spike, DateTimeOffset now, Action<Item> priceIt)
    {
        Spike = spike;
        _now = now;
        PriceItCommand = new RelayCommand(() => priceIt(spike.Item));
    }

    private readonly DateTimeOffset _now;

    public FarmSpike Spike { get; }
    public Item Item => Spike.Item;
    private SpikeSignal Signal => Spike.Signal;

    public string Name => Item.Name;
    public string ShortName => Item.ShortName;

    public string NormalText => PriceFormat.Rub(Signal.NormalPrice);
    public string NowText => PriceFormat.Rub(Signal.CurrentPrice);
    public string MultipleText => Multiple(Signal.Multiple);
    public string PeakText => $"peak {Multiple(Signal.PeakMultiple)}";

    public string OffersText => Signal.CurrentOffers is { } now
        ? $"{now:N0} (usually {Signal.TypicalOffers:N0})"
        : $"- (usually {Signal.TypicalOffers:N0})";

    public string TrendText => Signal.Trend switch
    {
        SpikeTrend.Rising => "Rising",
        SpikeTrend.Cooling => "Cooling",
        _ => "Holding",
    };

    /// <summary>For color: rising green, cooling red, holding neutral.</summary>
    public double TrendValue => Signal.Trend switch
    {
        SpikeTrend.Rising => 1,
        SpikeTrend.Cooling => -1,
        _ => 0,
    };

    public string SinceText
    {
        get
        {
            DateTime local = Signal.Since.ToLocalTime().DateTime;
            return $"{local.ToString("MMM d HH:mm", Invariant)} ({Ago(_now - Signal.Since)})";
        }
    }

    public string QuestsText => Spike.Quests.Count switch
    {
        0 => "-",
        1 => Spike.Quests[0],
        _ => $"{Spike.Quests[0]} +{Spike.Quests.Count - 1}",
    };

    public string QuestsTip => Spike.Quests.Count == 0
        ? "No quest asks for this item - the demand may come from a barter, a craft, or an event."
        : "Quests that ask for this item (it may be one of several options): " + string.Join(", ", Spike.Quests) + ".";

    /// <summary>Opens the item in the Search tab, where the sweet-spot calculator prices a listing.</summary>
    public IRelayCommand PriceItCommand { get; }

    /// <summary>The desktop notification text for a newly spiking item.</summary>
    public static string NotificationText(FarmSpike spike) =>
        $"{spike.Item.Name} is selling at {Multiple(spike.Signal.Multiple)} its normal price "
        + $"({PriceFormat.RubWithUnit(spike.Signal.CurrentPrice)} vs usually {PriceFormat.RubWithUnit(spike.Signal.NormalPrice)}). "
        + "See the Farm Finder tab.";

    private static string Multiple(double multiple) => multiple.ToString("0.0", Invariant) + "x";

    private static string Ago(TimeSpan span) =>
        span.TotalHours < 1 ? "just now"
        : span.TotalHours < 48 ? $"{(int)span.TotalHours}h ago"
        : $"{(int)span.TotalDays}d ago";
}
