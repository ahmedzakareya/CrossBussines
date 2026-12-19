using CrossBuy.BL.Platform;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 — the security log screen. Pure and source-level: no database, no host.
public class Section21SecurityLogTests
{
    private static string Code(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }

    [Theory]
    [InlineData(0, 0, 1, 25)] [InlineData(-3, 500, 1, 25)] [InlineData(4, 50, 4, 50)] [InlineData(2, 100, 2, 100)] [InlineData(2, 101, 2, 25)]
    public void A_page_request_is_clamped(int page, int size, int p, int s) => Assert.Equal((p, s), SecurityAuditReader.Clamp(page, size));

    [Fact]
    public void Every_kind_the_platform_writes_has_a_name_in_both_languages()
    {
        foreach (var k in new[] { ControlChangeAudit.Category, SecurityAuditCategories.BypassGranted, SecurityAuditCategories.BypassRefused,
                     SecurityAuditCategories.GrantDenied, "RoleGranted", "RoleRemoved", "PasswordReset", "SessionsEnded" })
        {
            var (ar, en) = SecurityAuditReader.KindName(k);
            Assert.NotEqual(k, en);
            Assert.NotEqual(k, ar);
        }
        Assert.Equal(("Odd", "Odd"), SecurityAuditReader.KindName("Odd"));
    }

    [Fact]  // the screen opens to platform security only, reads the signed-in company and writes nothing
    public void The_screen_is_gated_like_the_security_console_and_reads_the_signed_in_company()
    {
        var c = Code("CrossBuy", "Controllers", "AdminController.PlatformAdministration.cs");
        int at = c.IndexOf("public async Task<IActionResult> SecurityLog(", StringComparison.Ordinal);
        Assert.True(at > 0);
        var body = c.Substring(at, c.IndexOf("[SessionValidation][HttpGet(\"/MasterData\")]", at, StringComparison.Ordinal) - at);
        Assert.Contains("PlatformAdministrationReader.CanReadAsync(context", body);
        Assert.Contains("ListAsync(context.CompanyId", body);
        Assert.DoesNotContain("SaveChanges", Code("CrossBuy", "BL", "Platform", "SecurityAuditReader.cs"));
    }
}
