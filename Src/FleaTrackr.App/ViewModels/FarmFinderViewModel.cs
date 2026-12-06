using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleaTrackr.App.Services;
using FleaTrackr.Core.Models;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// Backs the Farm Finder tab: barter items and food/drink currently selling far above their own
/// normal price, from the background <see cref="FarmScanner"/>. Shows the latest scan for the active
/// economy, progress while price history is first built, and hands an item to the Search tab
/// (via <see cref="PriceItRequested"/>) to price a listing with the sweet-spot calculator.
/// </summary>
public sealed partial class FarmFinderViewModel : ViewModelBase
{
    private readonly FarmScanner _scanner;
    private readonly Func<GameMode> _mode;
    private readonly Func<AppSettings> _settings;
    private readonly TimeProvider _time;

    public FarmFinderViewModel(AppHost host)
        : this(host.FarmScanner, () => host.GameMode, () => host.Settings)
    {
        host.GameModeChanged += _ => Post(OnModeChanged);
    }

    public FarmFinderViewModel(FarmScanner scanner, Func<GameMode> mode, Func<AppSettings> settings, TimeProvider? time = null)
    {
        _scanner = scanner;
        _mode = mode;
        _settings = settings;
        _time = time ?? TimeProvider.System;

        _scanner.Scanned += result => Post(() => Apply(result));
        _scanner.Progress += progress => Post(() => ApplyProgress(progress));
        if (_scanner.Latest is { } latest) Apply(latest);
    }

    /// <summary>Raised when the user asks to price an item - the shell switches to Search and selects it.</summary>
    public event Action<Item>? PriceItRequested;

    public ObservableCollection<FarmRowViewModel> Rows { get; } = [];

    [ObservableProperty] private string _statusMessage =
        "Starting up - the first check builds price history for every barter and food/drink item, which takes a few minutes.";

    [ObservableProperty] private bool _isBuildingHistory;
    [ObservableProperty] private double _historyProgress;
    [ObservableProperty] private bool _hasRows;
    [ObservableProperty] private bool _isEmpty;

    /// <summary>Shows the result of a scan, if it is for the economy being viewed.</summary>
    public void Apply(FarmScanResult result)
    {
        if (result.Mode != _mode()) return;

        IsBuildingHistory = false;
        Rows.Clear();
        foreach (var spike in result.Spikes)
            Rows.Add(new FarmRowViewModel(spike, _time.GetUtcNow(), item => PriceItRequested?.Invoke(item)));
        HasRows = Rows.Count > 0;
        IsEmpty = !HasRows;

        string multiple = _settings().FarmSpikeMultiple.ToString("0.#", CultureInfo.InvariantCulture);
        string time = result.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        string partial = result.ItemsWithHistory < result.ItemsChecked
            ? $" ({result.ItemsWithHistory} have enough price history to judge so far.)"
            : "";
        StatusMessage = $"Checked {result.ItemsChecked} barter and food/drink items at {time}. "
            + $"{Rows.Count} selling at {multiple}x or more their normal price.{partial} Checks again every 10 minutes.";
    }

    /// <summary>Shows progress while price history is being fetched.</summary>
    public void ApplyProgress(FarmScanProgress progress)
    {
        if (progress.Mode != _mode()) return;

        IsBuildingHistory = progress.Done < progress.Total;
        HistoryProgress = progress.Total == 0 ? 0 : 100.0 * progress.Done / progress.Total;
        if (IsBuildingHistory)
            StatusMessage = $"Fetching price history: {progress.Done} of {progress.Total} items. "
                + "This is spaced out to go easy on the free API, so the first check takes a few minutes.";
    }

    /// <summary>Re-checks now instead of waiting for the next 10-minute check.</summary>
    [RelayCommand]
    private void CheckNow()
    {
        StatusMessage = "Checking...";
        _scanner.ScanSoon();
    }

    private void OnModeChanged()
    {
        Rows.Clear();
        HasRows = false;
        IsEmpty = false;
        StatusMessage = "Economy changed - checking prices for the new economy...";
    }

    private static void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
