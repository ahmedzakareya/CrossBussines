using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests;

// Found on screen while proving §11 (2026-12-17): the Arabic hypermarket lane answered "Coupon applied — 0.218 off."
// in English, the sales invoice page showed its status badge as the stored code "Posted", and the SweetAlert warning
// mark was the plugin's orange. These pin the three fixes.
public class HyperLaneWordsAndStatusBadgeTests
{
    private static readonly ResourceManager Rm = CrossBuy.Resources.SharedResources.ResourceManager;

    private static IReadOnlyList<string> LaneKeys()
    {
        var src = Security21PhaseZeroTests.Source.Read("CrossBuy/Controllers/HyperPosController.cs");
        var keys = Regex.Matches(src, "L\\[\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => Regex.Unescape(m.Groups[1].Value)).Distinct().ToList();
        Assert.True(keys.Count > 40, "the lane's words were not found in HyperPosController");
        return keys;
    }

    // Only the culture's own file counts: a key missing there falls back to the English text on screen.
    private static List<string> Missing(string culture)
    {
        var set = Rm.GetResourceSet(new CultureInfo(culture), createIfNotExists: true, tryParents: false);
        Assert.NotNull(set);
        return LaneKeys().Where(k => string.IsNullOrWhiteSpace(set!.GetString(k))).ToList();
    }

    [Fact]
    public void Every_word_the_hypermarket_lane_says_has_an_Arabic_text()
    {
        var missing = Missing("ar");
        Assert.True(missing.Count == 0, "no Arabic text for: " + string.Join(" | ", missing));
    }

    [Fact]
    public void Every_word_the_hypermarket_lane_says_has_a_French_text()
    {
        var missing = Missing("fr");
        Assert.True(missing.Count == 0, "no French text for: " + string.Join(" | ", missing));
    }

    [Fact]
    public void The_coupon_message_keeps_its_amount_in_every_language()
    {
        const string key = "Coupon applied — {0} off.";
        foreach (var c in new[] { "ar", "en", "fr" })
        {
            var v = Rm.GetResourceSet(new CultureInfo(c), true, false)!.GetString(key);
            Assert.False(string.IsNullOrWhiteSpace(v), c + ": no text");
            Assert.Contains("{0}", v);
            Assert.Contains("0.218", string.Format(v!, "0.218"));
        }
        Assert.Equal("طُبِّق الكوبون — خصم 0.218.", string.Format(Rm.GetString(key, new CultureInfo("ar"))!, "0.218"));
    }

    [Fact]
    public void The_sales_invoice_status_badge_is_translated_not_the_stored_code()
    {
        var view = Security21PhaseZeroTests.Source.Read("CrossBuy/Views/Accounting/SalesInvoiceDetail.cshtml");
        Assert.DoesNotContain(">@Model.Status</span>", view);
        Assert.Contains("@SR[Model.Status", view);
        // every status the invoice can hold has a text in Arabic
        foreach (var s in new[] { "Draft", "Posted", "Reversed" })
            Assert.False(string.IsNullOrWhiteSpace(Rm.GetResourceSet(new CultureInfo("ar"), true, false)!.GetString(s)), s);
    }

    [Fact]
    public void The_alert_warning_mark_is_brand_navy_not_orange()
    {
        var css = Security21PhaseZeroTests.Source.Read("CrossBuy/wwwroot/Backend-assets/css/crossbuy-brand.css");
        var rule = Regex.Match(css, @"\.swal2-icon\.swal2-warning[^{]*\{([^}]*)\}");
        Assert.True(rule.Success, "no brand rule for the warning mark");
        Assert.Contains("#1F2D4D", rule.Groups[1].Value);
        Assert.Contains("!important", rule.Groups[1].Value);
        Assert.Matches(@"\.swal2-icon\.swal2-error\s*\{[^}]*#EF4444", css);
    }
}
