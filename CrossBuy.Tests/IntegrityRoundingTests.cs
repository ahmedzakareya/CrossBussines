using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests;

// The integrity checks compare money at the company's own decimals (KWD 3), not at a fixed 2. Before, a 0.003 KWD gap
// between a subledger and its control account rounded away and the check said «matches».
public sealed class IntegrityRoundingTests
{
    [Fact]
    public void A_three_fils_gap_fails_at_three_decimals_and_no_longer_hides_behind_two()
    {
        Assert.False(IntegrityCheckService.Agrees(100m, 100.003m, 3));
        Assert.True(IntegrityCheckService.Agrees(100m, 100.003m, 2));    // what the fixed two decimals used to say
        Assert.True(IntegrityCheckService.Agrees(100m, 100.0004m, 3));   // under half a fils is not a difference in KWD
        Assert.False(IntegrityCheckService.Agrees(100m, 100.004m, 3));
    }

    [Theory]
    [InlineData(1.2345, 3, 1.235)]
    [InlineData(-1.2345, 3, -1.235)]
    [InlineData(0.0005, 3, 0.001)]
    [InlineData(2.5, 0, 3)]
    public void Money_rounds_half_away_from_zero_at_the_given_decimals(double v, int dp, double expected)
        => Assert.Equal((decimal)expected, IntegrityCheckService.Money((decimal)v, dp));

    [Fact]
    public void The_difference_keeps_the_third_decimal()
        => Assert.Equal(0.003m, new IntegrityCheck { Expected = 100m, Actual = 100.003m }.Diff);

    [Fact]
    public void The_run_takes_the_company_decimals_for_money_and_two_places_for_quantities()
    {
        var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "IntegrityCheckService.cs")).Replace("\r\n", "\n");
        Assert.Contains("var dp = await _rounding.DecimalsAsync(companyId, null);", src);
        Assert.Contains("decimal R(decimal d) => Money(d, dp);", src);
        Assert.DoesNotContain("private static decimal R(", src);
        foreach (var money in new[] { "Ok = R(stockVal) == R(invGl)", "Ok = R(arGl) == R(arSub)", "Ok = R(apGl) == R(apSub)", "Ok = R(transit) == 0m",
                                      "Ok = R(grniGl) == R(unbilled)", "Ok = R(wipGl) == R(openWip)", "Ok = R(td) == R(tc)", "if (R(b.TotalValue) != R(mv.Val))" })
            Assert.Contains(money, src);
        Assert.Contains("Ok = Q(layerQty) == Q(fifoOnHand)", src);
        Assert.Contains("Ok = Q(locatedBinQty) == Q(locatedWhQty)", src);
        Assert.DoesNotContain("> 0.01m", src);
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "BL", "IntegrityCheckService.cs"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
