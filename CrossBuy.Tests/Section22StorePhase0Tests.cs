using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §22 PHASE 0 (online store). Pure and source-level: no database, no host.
public class Section22StorePhase0Tests
{
    private static string Code(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }

    private static ClaimsPrincipal With(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    [Theory]  // 0.1: own-company administration or platform security manage brands; nobody else
    [InlineData(true, "Admin")] [InlineData(true, "Administrator")] [InlineData(true, "SuperAdmin")] [InlineData(true, "PlatformOps")]
    [InlineData(false, "HrManager")] [InlineData(false)]
    public void Brand_management_needs_the_company_administration_tier(bool may, params string[] roles) =>
        Assert.Equal(may, BrandAccess.MayManage(With(roles)));

    [Fact]  // 0.1: every BrandController action asks, and the menu entry hides by the same rule
    public void Every_brand_action_is_gated_and_the_menu_follows()
    {
        var c = Code("CrossBuy", "Controllers", "BrandController.cs");
        var actions = System.Text.RegularExpressions.Regex.Matches(c, @"public async Task<IActionResult> (\w+)\(").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(5, actions.Count);
        foreach (var a in actions)
        {
            int at = c.IndexOf($"public async Task<IActionResult> {a}(", StringComparison.Ordinal);
            int next = c.IndexOf("public async Task<IActionResult>", at + 10, StringComparison.Ordinal);
            var body = c.Substring(at, (next < 0 ? c.Length : next) - at);
            Assert.True(body.Contains("if (!MayManage()) return ManageRefused();"), a + " is not gated");
        }
        Assert.Contains("Controller = \"Brand\", Perm = \"company-admin\"", Code("CrossBuy", "Models", "Menu", "MainMenu.cs"));
        Assert.Contains("\"company-admin\" => CrossBuy.BL.Platform.BrandAccess.MayManage(User)", Code("CrossBuy", "Views", "Shared", "_MainMenu.cshtml"));
    }

    [Fact]  // 0.2: a logo is what its bytes say, never what its name says
    public void A_logo_is_accepted_by_its_bytes_and_size()
    {
        byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        byte[] jpg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 };
        byte[] svg = System.Text.Encoding.ASCII.GetBytes("<svg xmlns=\"");
        byte[] html = System.Text.Encoding.ASCII.GetBytes("<html><script");
        Assert.Equal(".png", BrandService.LogoExtension(png, 1000));
        Assert.Equal(".jpg", BrandService.LogoExtension(jpg, 1000));
        Assert.Null(BrandService.LogoExtension(svg, 1000));
        Assert.Null(BrandService.LogoExtension(html, 1000));
        Assert.Null(BrandService.LogoExtension(png, BrandService.MaxLogoBytes + 1));
        Assert.Null(BrandService.LogoExtension(png, 0));
        Assert.DoesNotContain("Path.GetExtension(logo.FileName);", Code("CrossBuy", "BL", "BrandService.cs"));
    }

    [Fact]  // 0.3: no storefront query shows the Arabic name on an English page
    public void Store_pages_read_the_name_of_the_page_language()
    {
        var s = Code("CrossBuy", "BL", "StoreCatalogService.cs");
        Assert.DoesNotContain("Name = p.Name,", s);
        Assert.DoesNotContain("Category = c != null ? c.Name : null", s);
        Assert.DoesNotContain("Name = c.Name, Icon", s);
    }

    [Fact]  // 0.5: an unpriced item is never published, and a closed store is a 404, not a 500
    public void Unpriced_items_stay_off_and_a_closed_store_is_not_found()
    {
        var s = Code("CrossBuy", "BL", "StoreCatalogService.cs");
        // PHASE 1 (SQL-118): the store reads its own flag, never the code prefix, and every flag read also needs a price
        Assert.DoesNotContain("StartsWith(\"STORE-\")", s);
        var flagged = System.Text.RegularExpressions.Regex.Matches(s, @"\w\.StorePublished\b(?! =)").Count;
        Assert.True(flagged >= 5, "the published flag is read at " + flagged + " places");
        Assert.Equal(flagged, System.Text.RegularExpressions.Regex.Matches(s, @"\w\.StorePublished && \w\.SalesPrice > 0").Count);
        foreach (var f in new[] { "StoreController.cs", "HomeController.cs" })
        {
            var c = Code("CrossBuy", "Controllers", f);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(c, @"BeginPublicCatalogRead\("));
            Assert.Contains("catch (CrossBuy.Models.Platform.CompanyBypassDeniedException", c);
        }
    }

    [Theory]  // 0.6: only the anonymous storefront is throttled
    [InlineData("/Store/Product/abc", true)] [InlineData("/store/category/x", true)] [InlineData("/Home/Store", true)]
    [InlineData("/StoreSettings", false)] [InlineData("/Inventory/Items", false)] [InlineData("/", false)] [InlineData("/Home/StoreX", false)]
    public void Only_the_storefront_is_throttled(string path, bool throttled) => Assert.Equal(throttled, StoreThrottle.Applies(new PathString(path)));
}
