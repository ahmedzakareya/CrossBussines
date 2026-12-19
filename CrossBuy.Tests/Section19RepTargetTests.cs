using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Xunit;
using static CrossBuy.BL.SalesRepRouteService;

namespace CrossBuy.Tests;

// GAPS §19 PHASE 1 (monthly targets): the pure target arithmetic and the rules on what may be set. No database, no host.
public class Section19RepTargetTests
{
    private static readonly Dictionary<DateTime, MonthTarget> None = new();

    [Fact]
    public void A_month_without_a_target_keeps_the_daily_target_on_each_day_with_visits()
    {
        var days = new[] { new DateTime(2026, 12, 1), new DateTime(2026, 12, 1), new DateTime(2026, 12, 3) };
        Assert.Equal((500m, 0m), PeriodTarget(new(2026, 12, 1), new(2026, 12, 31), None, 250m, days));
    }

    [Fact]
    public void A_whole_month_with_a_target_counts_the_whole_target_whatever_the_visits()
    {
        var m = new Dictionary<DateTime, MonthTarget> { [new(2026, 12, 1)] = new(31_000m, 9_300m) };
        Assert.Equal((31_000m, 9_300m), PeriodTarget(new(2026, 12, 1), new(2026, 12, 31), m, 250m, Array.Empty<DateTime>()));
    }

    [Fact]
    public void Part_of_a_month_counts_its_share_by_days()
    {
        var m = new Dictionary<DateTime, MonthTarget> { [new(2026, 12, 1)] = new(31_000m, 3_100m) };
        // 10 of December's 31 days
        Assert.Equal((10_000m, 1_000m), PeriodTarget(new(2026, 12, 1), new(2026, 12, 10), m, 0m, Array.Empty<DateTime>()));
    }

    [Fact]
    public void A_period_across_months_mixes_a_month_with_a_target_and_one_without()
    {
        var m = new Dictionary<DateTime, MonthTarget> { [new(2026, 12, 1)] = new(3_100m, 0m) };
        var days = new[] { new DateTime(2026, 11, 29), new DateTime(2026, 11, 30), new DateTime(2026, 12, 5) };
        // November: two visit days x 100; December 1..2: 2/31 of 3100 = 200
        Assert.Equal((400m, 0m), PeriodTarget(new(2026, 11, 20), new(2026, 12, 2), m, 100m, days));
        // the dates may come either way round
        Assert.Equal((400m, 0m), PeriodTarget(new(2026, 12, 2), new(2026, 11, 20), m, 100m, days));
    }

    [Fact]
    public void The_share_rounds_to_three_places_away_from_zero()
    {
        var m = new Dictionary<DateTime, MonthTarget> { [new(2026, 12, 1)] = new(100m, 0m) };
        Assert.Equal(3.226m, PeriodTarget(new(2026, 12, 1), new(2026, 12, 1), m, 0m, Array.Empty<DateTime>()).Sales);   // 100/31 = 3.2258
    }

    [Fact]
    public void Performance_uses_the_period_target_and_measures_collection_against_its_own_target()
    {
        var visits = new[] { new PerfVisit(SalesRepVisit.Done, 10, 50m, new DateTime(2026, 12, 1)) };
        var r = Compute(7, "Rep", null, visits, new[] { new PerfOrder(10, 300m, 2) }, 250m, (600m, 200m));
        Assert.Equal(600m, r.Target);
        Assert.Equal(50m, r.Achievement);
        Assert.Equal(200m, r.CollectionTarget);
        Assert.Equal(25m, r.CollectionAchievement);
        // without a period target the old daily rule holds and there is no collection target
        var old = Compute(7, "Rep", null, visits, new[] { new PerfOrder(10, 300m, 2) }, 250m);
        Assert.Equal(250m, old.Target);
        Assert.Null(old.CollectionAchievement);
    }

    [Theory]
    [InlineData(-0.001, TargetNegative)]
    [InlineData(1_000_000_000.001, TargetTooLarge)]
    [InlineData(0.0, null)]
    [InlineData(1_000_000_000.0, null)]
    public void A_target_is_between_zero_and_a_billion(double value, string? expected) =>
        Assert.Equal(expected, CheckTarget((decimal)value));

    [Fact]
    public void Only_this_month_and_later_months_are_open()
    {
        var today = new DateTime(2026, 12, 19);
        Assert.True(IsOpenMonth(new(2026, 12, 1), today));
        Assert.True(IsOpenMonth(new(2027, 1, 1), today));
        Assert.False(IsOpenMonth(new(2026, 11, 1), today));
        Assert.True(IsOpenMonth(new(2026, 12, 31), today));
    }
}
