using AwesomeAssertions;
using FleaTrackr.App.Services;
using FleaTrackr.App.ViewModels;
using FleaTrackr.Core.Market;
using FleaTrackr.Core.Models;

namespace FleaTrackr.App.Tests;

/// <summary>Verifies the Farm Finder tab shows scan results for the active economy and hands items to Search.</summary>
public class FarmFinderViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static FarmSpike Spike(string name, int normal, int current, params string[] quests) =>
        new(new Item { Id = name, Name = name, ShortName = name[..3] },
            new SpikeSignal(normal, current, TypicalOffers: 15, CurrentOffers: 40, Since: Now.AddHours(-26),
                PeakPrice: current * 2, SpikeTrend.Cooling),
            quests);

    private static FarmFinderViewModel Vm(GameMode mode = GameMode.Pvp) =>
        new(new FarmScanner(new FakeApi(), () => mode, () => new AppSettings()), () => mode, () => new AppSettings(),
            new ControllableTime(Now));

    [Fact]
    public void A_scan_fills_the_rows_with_formatted_figures()
    {
        FarmFinderViewModel vm = Vm();

        vm.Apply(new FarmScanResult(GameMode.Pvp, Now, 336, 336,
            [Spike("PAID AntiRoach spray", 25_000, 225_000, "Fuel Shortage", "Key Partner")]));

        FarmRowViewModel row = vm.Rows.Should().ContainSingle().Subject;
        row.NormalText.Should().Be("25,000");
        row.NowText.Should().Be("225,000");
        row.MultipleText.Should().Be("9.0x");
        row.PeakText.Should().Be("peak 18.0x");
        row.OffersText.Should().Be("40 (usually 15)");
        row.TrendText.Should().Be("Cooling");
        row.SinceText.Should().EndWith("(26h ago)");
        row.QuestsText.Should().Be("Fuel Shortage +1");
        vm.HasRows.Should().BeTrue();
        vm.StatusMessage.Should().Contain("Checked 336").And.Contain("1 selling at 2.5x");
    }

    [Fact]
    public void No_spikes_shows_the_empty_state()
    {
        FarmFinderViewModel vm = Vm();

        vm.Apply(new FarmScanResult(GameMode.Pvp, Now, 336, 336, []));

        vm.Rows.Should().BeEmpty();
        vm.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Results_for_the_other_economy_are_ignored()
    {
        FarmFinderViewModel vm = Vm(GameMode.Pve);

        vm.Apply(new FarmScanResult(GameMode.Pvp, Now, 336, 336, [Spike("Soap", 17_000, 130_000)]));

        vm.Rows.Should().BeEmpty();
    }

    [Fact]
    public void Price_it_hands_the_item_to_search()
    {
        FarmFinderViewModel vm = Vm();
        Item? requested = null;
        vm.PriceItRequested += item => requested = item;
        vm.Apply(new FarmScanResult(GameMode.Pvp, Now, 336, 336, [Spike("Soap", 17_000, 130_000)]));

        vm.Rows[0].PriceItCommand.Execute(null);

        requested!.Id.Should().Be("Soap");
    }

    [Fact]
    public void Progress_reports_while_history_is_built()
    {
        FarmFinderViewModel vm = Vm();

        vm.ApplyProgress(new FarmScanProgress(GameMode.Pvp, 120, 336));

        vm.IsBuildingHistory.Should().BeTrue();
        vm.HistoryProgress.Should().BeApproximately(35.7, 0.1);
        vm.StatusMessage.Should().Contain("120 of 336");
    }
}
