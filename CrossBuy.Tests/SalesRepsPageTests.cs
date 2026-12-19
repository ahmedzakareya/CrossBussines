using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §19: the sales-reps assistant page. DB-free: the month's pace and who is behind it, and the words that reach it.
public class SalesRepsPageTests
{
    private static SalesRepRouteService.RepPerformance Rep(decimal value, decimal target) =>
        new(1, "r", null, 0, 0, 0, 0, 0, 1, value, 1, 0m, target);

    [Fact]
    public void The_pace_is_the_share_of_the_month_gone()
    {
        Assert.Equal(32.3m, SalesRepsPage.MonthPace(new DateTime(2026, 12, 10)));   // 10 of 31
        Assert.Equal(100m, SalesRepsPage.MonthPace(new DateTime(2026, 2, 28)));
    }

    [Fact]
    public void A_rep_is_behind_when_the_achievement_is_under_the_pace_and_a_rep_with_no_target_is_never_behind()
    {
        var month = new[] { Rep(40m, 100m), Rep(20m, 100m), Rep(500m, 0m), Rep(0m, 100m) };
        Assert.Equal(2, SalesRepsPage.BehindPace(month, 32.3m));   // 20% and 0%; 40% is ahead on the 10th
        Assert.Equal(3, SalesRepsPage.BehindPace(month, 80.6m));   // on the 25th 40% is behind too
    }

    [Fact]
    public void The_page_claims_its_own_subject_and_the_words_reach_it()
    {
        Assert.Contains(AskVocabulary.SalesReps, new SalesRepsPage(null!).Subjects);
        Assert.Equal("inventory.salesreps", SalesRepsPage.PageKey);
    }
}
