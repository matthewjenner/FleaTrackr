using AwesomeAssertions;
using FleaTrackr.App.Services;
using FleaTrackr.App.ViewModels;
using FleaTrackr.Core.Models;
using FleaTrackr.Core.Pricing;

namespace FleaTrackr.App.Tests;

/// <summary>Verifies the sweet-spot section prefills from the item, parses inputs, and follows the discount setting.</summary>
public class SweetSpotViewModelTests
{
    private static readonly Item Gpu = new()
    {
        Id = "gpu", Name = "Graphics card", BasePrice = 10_000,
        SellFor = [new VendorPrice(VendorPrice.FleaMarketVendorName, 300_000, "RUB", 300_000)],
    };

    [Fact]
    public void Loading_an_item_prefills_the_base_value_and_finds_the_peak()
    {
        var vm = new SweetSpotViewModel();

        vm.LoadItem(Gpu);

        vm.BasePriceText.Should().Be("10000");
        vm.CeilingPlaceholder.Should().Contain("300,000");
        vm.HasResult.Should().BeTrue();
        vm.Result!.Peak!.ListPrice.Should().BeCloseTo(515_300, 500, "about 51.5x base value at the 0.05 live rates");
        vm.RecommendedPriceText.Should().Be(vm.PeakPriceText);
        vm.Ladder.Should().ContainSingle(r => r.IsPeak).Which.Label.Should().Be("Peak");
        vm.Curve.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Ceiling_below_peak_is_recommended_and_considered_price_is_compared()
    {
        var vm = new SweetSpotViewModel();
        vm.LoadItem(Gpu);

        vm.CeilingText = "300,000";
        vm.ConsideredText = "250000";
        vm.QuantityText = "3";

        vm.Result!.Reason.Should().Be(RecommendationReason.CeilingBelowPeak);
        vm.RecommendedPriceText.Should().Be("300,000 RUB");
        vm.HasConsidered.Should().BeTrue();
        vm.ConsideredCompareText.Should().Contain("less per item");
        vm.StackText.Should().Contain("type 900,000 RUB in the price box", "the in-game box takes the total for the stack");
        vm.ChartMarkerPrice.Should().Be(250_000);
    }

    [Fact]
    public void Ceiling_above_peak_warns()
    {
        var vm = new SweetSpotViewModel();
        vm.LoadItem(Gpu);

        vm.CeilingText = "5000000";

        vm.IsRecommendationWarning.Should().BeTrue();
        vm.RecommendationText.Should().Contain("Do not list higher than the peak")
            .And.Contain("you would lose", "at 500x base value the fee exceeds the price");

        vm.CeilingText = "700000";
        vm.RecommendationText.Should().Contain("you would keep only").And.NotContain("-");
    }

    [Fact]
    public void Bad_or_missing_input_shows_a_hint_instead_of_a_result()
    {
        var vm = new SweetSpotViewModel();
        vm.LoadItem(Gpu);

        vm.CeilingText = "lots";
        vm.HasResult.Should().BeFalse();
        vm.InputError.Should().NotBeNull();

        vm.CeilingText = "";
        vm.BasePriceText = "";
        vm.HasResult.Should().BeFalse();
        vm.InputError.Should().Contain("base value");
    }

    [Fact]
    public void Selecting_another_item_resets_the_per_item_inputs()
    {
        var vm = new SweetSpotViewModel();
        vm.LoadItem(Gpu);
        vm.CeilingText = "300000";
        vm.ConsideredText = "250000";
        vm.QuantityText = "5";

        vm.LoadItem(Gpu with { Id = "other", BasePrice = 20_000 });

        vm.CeilingText.Should().BeEmpty();
        vm.ConsideredText.Should().BeEmpty();
        vm.QuantityText.Should().Be("1");
        vm.BasePriceText.Should().Be("20000");
    }

    [Fact]
    public void Discount_setting_moves_the_peak_on_recompute()
    {
        var settings = new AppSettings();
        var vm = new SweetSpotViewModel(() => settings);
        vm.LoadItem(Gpu);
        long noDiscountPeak = vm.Result!.Peak!.ListPrice;

        settings = settings with { FleaFeeReductionPercent = 30 };
        vm.Recompute();

        vm.Result!.Peak!.ListPrice.Should().BeGreaterThan(noDiscountPeak);
        vm.DiscountText.Should().Contain("30%");
    }

    [Fact]
    public void Live_fee_rates_drive_the_result_and_are_shown()
    {
        var vm = new SweetSpotViewModel();
        vm.LoadItem(Gpu);
        long atLiveRates = vm.Result!.Peak!.ListPrice;

        vm.Rates = new FleaFeeRates(0.03, 0.03);

        vm.Result!.Peak!.ListPrice.Should().BeGreaterThan(atLiveRates, "lower fee rates move the peak higher");
        vm.DiscountText.Should().Contain("3% of base value").And.Contain("3% of price");

        vm.Rates = new FleaFeeRates(0, 0);
        vm.Result!.Reason.Should().Be(RecommendationReason.NoFeeNoPeak, "a no-fee event has no peak");
    }

    [Theory]
    [InlineData(0, "None (0%)")]
    [InlineData(30, "30% - Intelligence Center level 3")]
    [InlineData(45.3, "45.3% - Intelligence Center 3 + elite Hideout Management")]
    [InlineData(45, "Custom...")] // the old 45% preset value now reads as a custom figure
    [InlineData(12.5, "Custom...")]
    public void Discount_preset_matches_the_saved_percent(double percent, string label)
    {
        FeeDiscountPreset.ForPercent(percent).Label.Should().Be(label);
    }
}
