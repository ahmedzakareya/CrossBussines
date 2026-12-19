using CrossBuy.BL.Platform;
using CrossBuy.Controllers;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.10 — the password rule (length + blocklist, no composition), random temporary passwords that must be
// changed at the first sign-in, and the HR reset with a reason. No database, no host.
public class Security21PasswordPolicyTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "CrossBuy" }.Concat(parts).ToArray()));
    private static IConfiguration Config(string? min) => new ConfigurationBuilder()
        .AddInMemoryCollection(min == null ? new Dictionary<string, string?>() : new Dictionary<string, string?> { [PasswordPolicy.SettingKey] = min }).Build();

    [Theory]
    [InlineData(null, 15)]
    [InlineData("12", 12)]
    [InlineData("4", 8)]       // never below the floor
    [InlineData("200", 64)]
    [InlineData("x", 15)]
    public void The_minimum_is_a_setting_with_a_floor(string? setting, int expected)
        => Assert.Equal(expected, PasswordPolicy.MinimumLength(Config(setting)));

    [Fact]
    public void Length_decides_not_composition()
    {
        Assert.NotNull(PasswordPolicy.Refusal("Admin@123", "someone", null, 15));                       // the old rule's favourite
        Assert.Null(PasswordPolicy.Refusal("river lamp quietly green", "someone", null, 15));           // no digit, no capital, no symbol
        Assert.NotNull(PasswordPolicy.Refusal(new string('k', 10) + "x", "someone", null, 15));
        Assert.NotNull(PasswordPolicy.Refusal(new string('a', 129) + "bcd", "someone", null, 15));
    }

    [Theory]
    [InlineData("123456789012345")]
    [InlineData("qwertyuiopasdfg")]
    [InlineData("PasswordPassword")]
    [InlineData("aaaaaaaaaaaaaaaa")]
    [InlineData("abcabcabcabcabcabc")]
    [InlineData("1212121212121212")]
    [InlineData("abcdefghijklmnopq")]
    [InlineData("9876543210987654")]
    [InlineData("my crossbuy login 2026")]
    public void Common_and_patterned_passwords_are_refused(string password)
        => Assert.NotNull(PasswordPolicy.Refusal(password, "someone", null, 15));

    [Fact]
    public void A_password_holding_the_users_own_name_or_mailbox_is_refused()
    {
        Assert.NotNull(PasswordPolicy.Refusal("fatima.ali is here today", "fatima.ali", null, 15));
        Assert.NotNull(PasswordPolicy.Refusal("hello kareem2026 friends", "k2", "Kareem2026@example.com", 15));
        Assert.Null(PasswordPolicy.Refusal("hello kareem2026 friends", "someone", "other@example.com", 15));
    }

    [Fact]
    public void A_temporary_password_is_random_readable_and_passes_the_rule()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var t = PasswordPolicy.Temporary();
            Assert.Matches("^[a-zA-Z2-9]{4}-[a-zA-Z2-9]{4}-[a-zA-Z2-9]{4}-[a-zA-Z2-9]{4}$", t);
            Assert.DoesNotContain(t, c => "01lIoO".Contains(c));
            Assert.Null(PasswordPolicy.Refusal(t, "someone", "someone@example.com", 15));
            Assert.True(seen.Add(t));
        }
    }

    [Fact]
    public void The_validator_refuses_in_the_callers_language()
    {
        var v = new CrossBuyPasswordValidator(Config(null));
        var prior = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            var r = v.ValidateAsync(null!, new CrossBuy.Models.Context.Admin.Users { UserName = "someone" }, "short").Result;
            Assert.False(r.Succeeded);
            Assert.Contains("كلمة المرور قصيرة", r.Errors.Single().Description);
            Assert.True(v.ValidateAsync(null!, new CrossBuy.Models.Context.Admin.Users { UserName = "someone" }, "river lamp quietly green").Result.Succeeded);
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = prior; }
    }

    [Fact]
    public void A_reset_needs_a_known_actor_another_employee_and_a_reason()
    {
        Assert.Equal(AdminController.ResetFieldEmployee, AdminController.PasswordResetRefusal(null, 7, "lost the password").Field);
        Assert.Equal(AdminController.ResetFieldEmployee, AdminController.PasswordResetRefusal(7, 7, "lost the password").Field);
        Assert.Equal(AdminController.ResetFieldReason, AdminController.PasswordResetRefusal(5, 7, "  ab ").Field);
        Assert.Equal(AdminController.ResetFieldReason, AdminController.PasswordResetRefusal(5, 7, new string('r', 401)).Field);
        Assert.Null(AdminController.PasswordResetRefusal(5, 7, "lost the password").Error);
    }

    [Fact]
    public void The_rule_is_wired_and_a_temporary_password_holds_the_session_at_the_password_screen()
    {
        var program = Src("Program.cs");
        Assert.Contains(".AddPasswordValidator<CrossBuy.BL.Platform.CrossBuyPasswordValidator>()", program);
        Assert.Contains("o.Password.RequireNonAlphanumeric = false;", program);

        var gate = Src("Models", "SessionValidationMiddleware.cs");
        Assert.Contains("PasswordPolicy.MustChangeSessionKey) == \"1\"", gate);
        Assert.Contains("path != \"/account/settings\" && path != \"/account/changepassword\"", gate);
        Assert.Contains("PasswordPolicy.MustChangeClaim", gate);   // read again with the account (remembered sessions)

        var account = Src("Controllers", "AccountController.cs");
        Assert.Contains("SetString(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey, \"1\")", account);
        Assert.Contains("RemoveClaimsAsync(user, mustChange)", account);
        Assert.DoesNotContain("newPassword.Length < 6", account);

        // every temporary password is the random one and is marked for change
        Assert.DoesNotContain("\"Cb@\" + Guid", Src("Controllers", "AdminController.cs"));
        Assert.DoesNotContain("\"Cb@\" + Guid", Src("BL", "CompanyService.cs"));
        Assert.Contains("PasswordPolicy.MustChangeClaim", Src("BL", "CompanyService.cs"));

        var reset = Src("Controllers", "AdminController.PasswordReset.cs");
        Assert.Contains("HrGateAsync(CrossBuy.BL.HrActions.EmployeeManage, subjectEmployeeId: employeeId)", reset);
        Assert.Contains("[ValidateAntiForgeryToken]", reset);
        Assert.Contains("BeginTransactionAsync", reset);
        Assert.Contains("Category = PasswordPolicy.AuditCategory", reset);
    }

    [Fact]
    public void Ending_an_employees_sessions_needs_another_employee_and_a_reason_and_is_audited()
    {
        Assert.Equal(AdminController.ResetFieldEmployee, AdminController.EndSessionsRefusal(7, 7, "lost the phone").Field);
        Assert.Equal(AdminController.ResetFieldEmployee, AdminController.EndSessionsRefusal(null, 7, "lost the phone").Field);
        Assert.Equal(AdminController.ResetFieldReason, AdminController.EndSessionsRefusal(5, 7, "no").Field);
        Assert.Null(AdminController.EndSessionsRefusal(5, 7, "lost the phone").Error);
        var end = Src("Controllers", "AdminController.EndSessions.cs");
        Assert.Contains("HrGateAsync(CrossBuy.BL.HrActions.EmployeeManage, subjectEmployeeId: employeeId)", end);
        Assert.Contains("[ValidateAntiForgeryToken]", end);
        Assert.Contains("UpdateSecurityStampAsync(user)", end);
        Assert.Contains("Category = SessionsEndedCategory", end);
        Assert.Contains("BeginTransactionAsync", end);
    }
}
