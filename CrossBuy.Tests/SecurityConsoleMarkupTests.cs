using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
    // Design defect found by HR (landed in 140f7d14): the Security Console revoked a grant through the browser's
    // confirm() and drew green "Effective" and amber "Bootstrap allowed" badges. House rules: themed confirm only,
    // brand palette, no green, no amber. The screen needs a SuperAdmin/PlatformOps sign-in to render, so until such
    // a login is available this pins the markup. DB-free: it reads the view.
    public class SecurityConsoleMarkupTests
    {
        static string View()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
            return File.ReadAllText(Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"),
                "CrossBuy", "Views", "PlatformAdministration", "SecurityConsole.cshtml"));
        }

        [Fact]
        public void Revoke_asks_through_the_themed_confirm_never_the_browser_dialog()
        {
            var v = View();
            Assert.Empty(Regex.Matches(v, @"(?<![\w.])confirm\("));   // a bare confirm( is the browser dialog
            Assert.Contains("CB.confirm({type:'delete',title:messages.confirm", v);
            Assert.Contains("revoke=T(\"إلغاء المنح\",\"Revoke\")", v);
        }

        [Fact]
        public void Badges_use_the_brand_palette_no_green_no_amber()
        {
            var v = View();
            Assert.DoesNotContain("success", v);
            Assert.DoesNotContain("warning", v);
            Assert.Contains("g.IsEffective?\"badge-light-primary\":\"badge-light-secondary\"", v);
            Assert.Contains("allowed?\"badge-light-danger\":\"badge-light-secondary\"", v);
        }
    }
}
