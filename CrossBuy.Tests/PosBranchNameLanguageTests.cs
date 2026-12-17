using System.Globalization;
using CrossBuy.Controllers;
using Xunit;

namespace CrossBuy.Tests;

// Found on screen (2026-12-17): the Arabic POS header said "Cairo Branch" although the branch has an Arabic name.
// The session context carried the English name only. It now carries both, and every POS screen shows BranchLabel().
public class PosBranchNameLanguageTests
{
    private static string In(string culture, Func<string> f)
    {
        var old = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = new CultureInfo(culture); return f(); } finally { CultureInfo.CurrentUICulture = old; }
    }

    [Fact]
    public void The_restaurant_session_names_the_branch_in_the_readers_language()
    {
        var c = new PosAppController.PosCtx { BranchName = "Cairo Branch", BranchNameAr = "فرع القاهرة" };
        Assert.Equal("فرع القاهرة", In("ar", c.BranchLabel));
        Assert.Equal("Cairo Branch", In("en", c.BranchLabel));
        Assert.Equal("Cairo Branch", In("ar", new PosAppController.PosCtx { BranchName = "Cairo Branch", BranchNameAr = " " }.BranchLabel));
    }

    [Fact]
    public void The_hypermarket_session_names_the_branch_in_the_readers_language()
    {
        var c = new HyperPosController.HyperCtx { BranchName = "HYPER-DEMO", BranchNameAr = "هايبر تجريبي" };
        Assert.Equal("هايبر تجريبي", In("ar", c.BranchLabel));
        Assert.Equal("HYPER-DEMO", In("fr", c.BranchLabel));
        Assert.Equal("HYPER-DEMO", In("ar", new HyperPosController.HyperCtx { BranchName = "HYPER-DEMO" }.BranchLabel));
    }

    [Fact]
    public void Sign_in_carries_the_arabic_name_into_both_sessions()
    {
        var access = Security21PhaseZeroTests.Source.Read("CrossBuy/BL/PosAccessService.cs");
        Assert.Contains("BranchNameAr = branch?.NameAr", access);
        Assert.Contains("BranchNameAr = acc.BranchNameAr", Security21PhaseZeroTests.Source.Read("CrossBuy/Controllers/PosAppController.cs"));
        Assert.Contains("BranchNameAr = acc.BranchNameAr", Security21PhaseZeroTests.Source.Read("CrossBuy/Controllers/HyperPosController.cs"));
    }

    [Theory]
    [InlineData("CrossBuy/Views/PosApp/Terminal.cshtml")]
    [InlineData("CrossBuy/Views/PosApp/Start.cshtml")]
    [InlineData("CrossBuy/Views/PosApp/Kitchen.cshtml")]
    [InlineData("CrossBuy/Views/PosApp/Delivery.cshtml")]
    [InlineData("CrossBuy/Views/Shared/_LayoutPosApp.cshtml")]
    [InlineData("CrossBuy/Views/Shared/_LayoutHyperPos.cshtml")]
    public void No_pos_screen_prints_the_stored_english_branch_name(string view)
    {
        var src = Security21PhaseZeroTests.Source.Read(view);
        Assert.DoesNotMatch(@"@c(tx)?\?\.BranchName\s*[<)]|Serialize\(ctx\?\.BranchName", src);
        Assert.Contains("BranchLabel()", src);
    }
}
