using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.10 follow-up for the patient portal: a refused password says the house rule's own reason, and no
// portal screen still promises the retired «6 characters with a capital letter, a small letter, a digit and a
// symbol» rule. No database, no host.
public class HospitalPortalPasswordHintTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void The_house_rule_speaks_in_its_own_words()
    {
        var made = IdentityResult.Failed(new IdentityError { Code = "CrossBuyPasswordPolicy", Description = "Use at least 15 characters" });
        Assert.Equal("Use at least 15 characters", HospitalPortalPasswordRules.IdentityRefusal(made, "The password could not be set"));
    }

    [Fact]
    public void Any_other_refusal_gets_the_fallback_not_the_retired_rule()
    {
        var made = IdentityResult.Failed(new IdentityError { Code = "PasswordTooShort", Description = "Passwords must be at least 6 characters." });
        Assert.Equal("The password could not be set", HospitalPortalPasswordRules.IdentityRefusal(made, "The password could not be set"));
    }

    [Fact]
    public void An_accepted_password_is_not_refused()
    {
        Assert.Null(HospitalPortalPasswordRules.IdentityRefusal(IdentityResult.Success, "The password could not be set"));
    }

    [Fact]
    public void No_portal_screen_or_service_promises_the_retired_rule()
    {
        var root = RepoRoot();
        var files = new[]
        {
            "CrossBuy/Views/Hospital/PortalAccounts.cshtml",
            "CrossBuy/Views/PatientPortal/Login.cshtml",
            "CrossBuy/BL/Hospital/HospitalPortalPasswordService.cs",
            "CrossBuy/BL/Hospital/HospitalPortalIdentityService.cs",
        };
        foreach (var f in files)
        {
            var text = File.ReadAllText(Path.Combine(root, f));
            Assert.DoesNotContain("at least 6 characters", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("At least 6 characters", text);
        }
    }
}
