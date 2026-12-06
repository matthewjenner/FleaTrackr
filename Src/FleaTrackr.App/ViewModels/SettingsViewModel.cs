using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleaTrackr.App.Services;

namespace FleaTrackr.App.ViewModels;

/// <summary>
/// Backs the Settings tab. Each field edits <see cref="AppSettings"/> and persists immediately via
/// <see cref="AppHost.UpdateSettings"/>; the values feed defaults and the profit/flip calculations
/// (player flea level, estimated-fee reduction). A load guard stops the initial field assignment
/// from triggering a redundant save.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly AppHost _host;
    private readonly bool _loaded;

    public SettingsViewModel(AppHost host)
    {
        _host = host;
        AppSettings s = host.Settings;

        _defaultRefresh = RefreshOption.ForSeconds(s.DefaultRefreshSeconds);
        _defaultMinProfit = s.DefaultMinProfit;
        _playerFleaLevel = s.PlayerFleaLevel;
        _fleaFeeReductionPercent = s.FleaFeeReductionPercent;
        _selectedDiscountPreset = FeeDiscountPreset.ForPercent(s.FleaFeeReductionPercent);
        _closeToTray = s.CloseToTray;
        _farmSpikeMultiple = s.FarmSpikeMultiple;
        _notifyOnFarmSpikes = s.NotifyOnFarmSpikes;
        _notifyOnAlerts = s.NotifyOnAlerts;

        _loaded = true;
    }

    public IReadOnlyList<RefreshOption> RefreshOptions => RefreshOption.All;

    public IReadOnlyList<FeeDiscountPreset> DiscountPresets => FeeDiscountPreset.All;

    /// <summary>
    /// The chosen fee-discount preset. A fixed preset writes its percent into
    /// <see cref="FleaFeeReductionPercent"/>; "Custom" keeps the current value and shows the free-entry box.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomDiscount))]
    private FeeDiscountPreset _selectedDiscountPreset;

    /// <summary>True when the Custom preset is chosen, to show the percent box.</summary>
    public bool IsCustomDiscount => SelectedDiscountPreset.Percent is null;

    partial void OnSelectedDiscountPresetChanged(FeeDiscountPreset value)
    {
        if (value.Percent is { } percent) FleaFeeReductionPercent = percent;
    }

    [ObservableProperty] private RefreshOption _defaultRefresh;
    [ObservableProperty] private int _defaultMinProfit;
    [ObservableProperty] private int _playerFleaLevel;
    [ObservableProperty] private double _fleaFeeReductionPercent;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private double _farmSpikeMultiple;
    [ObservableProperty] private bool _notifyOnFarmSpikes;
    [ObservableProperty] private bool _notifyOnAlerts;

    /// <summary>Where the app's config/data files live, shown for reference.</summary>
    public string ConfigFolderPath => AppPaths.BaseDirectory;

    partial void OnDefaultRefreshChanged(RefreshOption value) => Save();
    partial void OnDefaultMinProfitChanged(int value) => Save();
    partial void OnPlayerFleaLevelChanged(int value) => Save();
    partial void OnFleaFeeReductionPercentChanged(double value) => Save();
    partial void OnCloseToTrayChanged(bool value) => Save();
    partial void OnFarmSpikeMultipleChanged(double value) => Save();
    partial void OnNotifyOnFarmSpikesChanged(bool value) => Save();
    partial void OnNotifyOnAlertsChanged(bool value) => Save();

    private void Save()
    {
        if (!_loaded) return;
        _host.UpdateSettings(_host.Settings with
        {
            DefaultRefreshSeconds = DefaultRefresh.Seconds,
            DefaultMinProfit = Math.Max(0, DefaultMinProfit),
            PlayerFleaLevel = Math.Clamp(PlayerFleaLevel, 1, 79),
            FleaFeeReductionPercent = Math.Clamp(FleaFeeReductionPercent, 0, 100),
            CloseToTray = CloseToTray,
            FarmSpikeMultiple = Math.Clamp(FarmSpikeMultiple, 1.5, 50),
            NotifyOnFarmSpikes = NotifyOnFarmSpikes,
            NotifyOnAlerts = NotifyOnAlerts,
        });
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        try
        {
            Directory.CreateDirectory(ConfigFolderPath);
            Process.Start(new ProcessStartInfo(ConfigFolderPath) { UseShellExecute = true });
        }
        catch
        {
            // Opening a folder is a convenience - failure is not worth interrupting the user.
        }
    }
}
