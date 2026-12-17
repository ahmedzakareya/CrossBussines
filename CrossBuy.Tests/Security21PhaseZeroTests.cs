using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Platform;
using CrossBuy.ViewModel;
using Xunit;

namespace CrossBuy.Tests;

// §21 ADMINISTRATION & SECURITY, PHASE 0 items 0.1 (sign-in throttle and lockout), 0.2 (company and branch
// directories scoped to the caller) and 0.3 (a login is linked once, never across tenants).
public class Security21PhaseZeroTests
{
    // ---------------------------------------------------------------- 0.1 the throttle itself
    private sealed class Clock { public DateTime Now = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc); }

    [Fact]
    public void Five_failures_on_one_name_block_it_and_four_do_not()
    {
        var clock = new Clock(); var t = new SignInThrottle(() => clock.Now);
        for (var i = 0; i < 4; i++) t.RecordFailure("alice", "10.0.0.1");
        Assert.False(t.IsBlocked("alice", "10.0.0.1"));
        t.RecordFailure("alice", "10.0.0.1");
        Assert.True(t.IsBlocked("alice", "10.0.0.1"));
        Assert.True(t.IsBlocked("ALICE ", "10.0.0.9"));      // the name is blocked from any address, in any case
        Assert.False(t.IsBlocked("bob", "10.0.0.9"));
    }

    [Fact]
    public void An_invented_name_is_blocked_on_the_same_attempt_as_a_real_one()
    {
        // the throttle never looks the name up, so "does this user exist" cannot be read from when it trips
        var clock = new Clock(); var t = new SignInThrottle(() => clock.Now);
        var tripped = new List<int>();
        foreach (var name in new[] { "real.admin", "nobody-here-xyz" })
            for (var i = 1; i <= 10; i++)
            {
                t.RecordFailure(name, "10.0.0." + i);
                if (t.IsBlocked(name, "10.0.0.200")) { tripped.Add(i); break; }
            }
        Assert.Equal(new[] { SignInThrottle.MaxFailuresPerName, SignInThrottle.MaxFailuresPerName }, tripped);
    }

    [Fact]
    public void The_block_lifts_after_the_window_and_a_success_clears_the_name()
    {
        var clock = new Clock(); var t = new SignInThrottle(() => clock.Now);
        for (var i = 0; i < 5; i++) t.RecordFailure("carol", "1.1.1.1");
        clock.Now += SignInThrottle.Window - TimeSpan.FromSeconds(1);
        Assert.True(t.IsBlocked("carol", "2.2.2.2"));
        clock.Now += TimeSpan.FromSeconds(2);
        Assert.False(t.IsBlocked("carol", "2.2.2.2"));

        for (var i = 0; i < 4; i++) t.RecordFailure("dave", "3.3.3.3");
        t.RecordSuccess("dave");
        t.RecordFailure("dave", "3.3.3.3");
        Assert.False(t.IsBlocked("dave", "4.4.4.4"));          // the count started again after the success
    }

    [Fact]
    public void One_address_spraying_many_names_is_blocked()
    {
        var clock = new Clock(); var t = new SignInThrottle(() => clock.Now);
        for (var i = 0; i < SignInThrottle.MaxFailuresPerIp - 1; i++) t.RecordFailure("name" + i, "9.9.9.9");
        Assert.False(t.IsBlocked("fresh-name", "9.9.9.9"));
        t.RecordFailure("last", "9.9.9.9");
        Assert.True(t.IsBlocked("fresh-name", "9.9.9.9"));
        Assert.False(t.IsBlocked("fresh-name", "8.8.8.8"));
    }

    [Fact]
    public void Old_counters_are_swept_so_the_table_cannot_grow_without_bound()
    {
        var clock = new Clock(); var t = new SignInThrottle(() => clock.Now);
        for (var i = 0; i < SignInThrottle.SweepAbove; i++) t.RecordFailure("n" + i, "ip" + (i % 1000));
        Assert.True(t.TrackedKeys > SignInThrottle.SweepAbove / 2);
        clock.Now += SignInThrottle.Window + TimeSpan.FromMinutes(1);
        t.RecordFailure("late-1", "late-ip");
        t.RecordFailure("late-2", "late-ip");
        Assert.True(t.TrackedKeys < 10, "expired counters must be removed, found " + t.TrackedKeys);
    }

    // ---------------------------------------------------------------- 0.1 both doors use it
    [Fact]
    public void The_web_sign_in_counts_failures_and_runs_every_refusal_through_the_throttle()
    {
        var src = Source.Body("CrossBuy/Controllers/AccountController.cs", "public async Task<IActionResult> Login(LoginViewModel");
        Assert.Contains("lockoutOnFailure: true", src);
        Assert.DoesNotContain("lockoutOnFailure: false", src);
        // a blocked name is turned away BEFORE the account is looked up or the password tried
        Assert.True(Source.Index(src, "if (throttle.IsBlocked(model.UserName, ip))") < Source.Index(src, "FindUserByNameAsync("),
            "the throttle must be checked before the user is looked up");
        Assert.Contains("throttle.RecordFailure(model.UserName, ip)", src);
        Assert.Contains("throttle.RecordSuccess(model.UserName)", src);
        // no refusal answers with the plain message directly: all go through Refuse()
        Assert.Equal(1, Source.Count(src, "SharedResources.InvalidLogin"));
        Assert.DoesNotContain("login-error.log", src);                       // §21 0.9
    }

    [Fact]
    public void The_mobile_sign_in_counts_failures_and_honours_lockout()
    {
        var src = Source.Body("CrossBuy/Controllers/Api/AuthApiController.cs", "public async Task<IActionResult> Login(");
        Assert.True(Source.Index(src, "if (throttle.IsBlocked(model.UserName, ip))") < Source.Index(src, "FindByNameAsync("),
            "the throttle must be checked before the user is looked up");
        Assert.Contains("IsLockedOutAsync(user)", src);
        Assert.Contains("AccessFailedAsync(user)", src);
        Assert.Contains("ResetAccessFailedCountAsync(user)", src);
        Assert.True(Source.Index(src, "IsLockedOutAsync(user)") < Source.Index(src, "CheckPasswordAsync(user"),
            "a locked-out account must be refused before its password is tried");
        Assert.DoesNotContain("There is no employee record", src);
    }

    [Fact]
    public void The_throttle_message_exists_in_every_language()
    {
        foreach (var f in new[] { "", ".ar", ".en", ".fr" })
            Assert.Contains("name=\"SignInThrottled\"", Source.Read($"CrossBuy/Resources/SharedResources{f}.resx"));
    }

    // ---------------------------------------------------------------- 0.2 the directories
    private static ClaimsPrincipal User(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    [Fact]
    public void Only_the_platform_tier_sees_every_company()
    {
        Assert.True(CompanyDirectoryScope.SeesAll(User("SuperAdmin")));
        Assert.True(CompanyDirectoryScope.SeesAll(User("PlatformOps")));
        Assert.False(CompanyDirectoryScope.SeesAll(User("Admin")));
        Assert.False(CompanyDirectoryScope.SeesAll(User()));
        Assert.False(CompanyDirectoryScope.SeesAll(null));
    }

    [Fact]
    public void Everyone_else_sees_only_their_own_companies()
    {
        var rows = new[] { 1, 2, 3, 4 };
        Assert.Equal(new[] { 1, 3 }, CompanyDirectoryScope.Visible(rows, x => x, seesAll: false, mine: new[] { 1, 3 }));
        Assert.Equal(rows, CompanyDirectoryScope.Visible(rows, x => x, seesAll: true, mine: Array.Empty<int>()));
        Assert.Empty(CompanyDirectoryScope.Visible(rows, x => x, seesAll: false, mine: Array.Empty<int>()));
        Assert.True(CompanyDirectoryScope.MaySee(3, false, new[] { 3 }));
        Assert.False(CompanyDirectoryScope.MaySee(4, false, new[] { 3 }));
        Assert.False(CompanyDirectoryScope.MaySee(0, false, new[] { 0 }));
        Assert.True(CompanyDirectoryScope.MaySee(4, true, Array.Empty<int>()));
    }

    [Theory]
    [InlineData("public async Task<IActionResult> CompaniesList()", "CompanyDirectoryScope.Visible(")]
    [InlineData("public async Task<IActionResult> BranchesList()", "CompanyDirectoryScope.Visible(")]
    [InlineData("public async Task<IActionResult> GetCompanyDataById(int id)", "CompanyDirectoryScope.MaySee(")]
    public void Every_directory_door_is_scoped(string action, string guard)
    {
        var src = Source.Body("CrossBuy/Controllers/ServiceController.cs", action);
        Assert.Contains(guard, src);
        Assert.Contains("IsPlatformAdministrator()", src);
        Assert.Contains("MyCompanyIdsAsync()", src);
    }

    [Fact]
    public async Task My_company_ids_are_the_active_employee_rows_of_the_login()
    {
        using var host = new PlatformTestHost(companyId: 41);
        host.Db.Employee.AddRange(Emp(1, 41, "u1"), Emp(3, 43, "u3", active: false), Emp(4, 44, "u2"));
        await host.Db.SaveChangesAsync();
        var svc = new CompanyService(host.Db, null!, null!, null!);
        Assert.Equal(new[] { 41 }, await svc.MyCompanyIdsAsync("u1"));
        Assert.Empty(await svc.MyCompanyIdsAsync("u3"));        // an inactive row is no membership
        Assert.Empty(await svc.MyCompanyIdsAsync(""));
        Assert.Empty(await svc.MyCompanyIdsAsync(null));
    }

    // ---------------------------------------------------------------- 0.3 one login, one person
    private static Employee Emp(int id, int company, string userId, bool active = true) => new()
    {
        ID = id, EmpCompanyID = company, IsActive = active, UserId = userId,
        FullName = "E" + id, FullNameEn = "E" + id, FirstName = "E", LastName = id.ToString(),
        Email = $"e{id}@x.local", PhoneNumber = "0" + id, Address = "", Gender = "F",
        MaritalStatus = "Single", ProfileImage = "", JobTitleID = 1, DateOfJoining = new DateTime(2026, 6, 1),
    };

    private static EmployeeViewModel NewHire(string userId) => new()
    {
        FirstName = "New", LastName = "Hire", FullName = "New Hire", Email = "new.hire@x.local",
        PhoneNumber = "0999", UserId = userId,
    };

    [Fact]
    public async Task Company_A_cannot_link_company_B_administrators_login()
    {
        using var host = new PlatformTestHost(companyId: 41);
        host.Db.Employee.AddRange(Emp(10, 41, "hr-a"), Emp(20, 77, "admin-b"));
        await host.Db.SaveChangesAsync(); host.Db.ChangeTracker.Clear();
        var svc = new EmployeeService(host.Db, new StubContextAccessor(new BusinessContext { CompanyId = 41, UserId = "hr-a", EmployeeId = 10 }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveEmployeeAsync(NewHire("admin-b"), null!, ""));
        Assert.Equal(EmployeeService.LoginBelongsToSomeoneElse, ex.Message);
        Assert.Equal(2, host.Db.Employee.Count());
        Assert.Equal(1, host.Db.Employee.Count(e => e.UserId == "admin-b"));
    }

    [Fact]
    public async Task A_login_already_held_in_the_same_company_is_refused()
    {
        using var host = new PlatformTestHost(companyId: 41);
        host.Db.Employee.AddRange(Emp(10, 41, "hr-a"), Emp(11, 41, "colleague"));
        await host.Db.SaveChangesAsync(); host.Db.ChangeTracker.Clear();
        var svc = new EmployeeService(host.Db, new StubContextAccessor(new BusinessContext { CompanyId = 41, UserId = "hr-a", EmployeeId = 10 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveEmployeeAsync(
            new EmployeeViewModel { ID = 10, FirstName = "E", LastName = "10", FullName = "E10", Email = "e10@x.local", PhoneNumber = "010", UserId = "colleague" }, null!, ""));
        Assert.Equal("hr-a", host.Db.Employee.Single(e => e.ID == 10).UserId);   // no swapping through the hidden field
    }

    [Fact]
    public async Task Another_companys_client_portal_login_cannot_become_an_employee_login()
    {
        using var host = new PlatformTestHost(companyId: 41);
        host.Db.Employee.Add(Emp(10, 41, "hr-a"));
        host.Db.Set<CrossBuy.Models.Context.Portal.PortalUser>().Add(new CrossBuy.Models.Context.Portal.PortalUser
            { CompanyID = 77, CustomerId = 1, UserId = "customer-of-b", ContactName = "B customer", IsActive = true });
        await host.Db.SaveChangesAsync(); host.Db.ChangeTracker.Clear();
        var svc = new EmployeeService(host.Db, new StubContextAccessor(new BusinessContext { CompanyId = 41, UserId = "hr-a", EmployeeId = 10 }));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveEmployeeAsync(NewHire("customer-of-b"), null!, ""));
        Assert.Equal(EmployeeService.LoginBelongsToSomeoneElse, ex.Message);
        Assert.Equal(0, host.Db.Employee.Count(e => e.UserId == "customer-of-b"));
    }

    [Fact]
    public async Task A_free_login_still_links_as_before()
    {
        using var host = new PlatformTestHost(companyId: 41);
        host.Db.Employee.Add(Emp(10, 41, "hr-a"));
        await host.Db.SaveChangesAsync(); host.Db.ChangeTracker.Clear();
        var svc = new EmployeeService(host.Db, new StubContextAccessor(new BusinessContext { CompanyId = 41, UserId = "hr-a", EmployeeId = 10 }));
        var saved = await svc.SaveEmployeeAsync(NewHire("fresh-login"), null!, "");
        Assert.Equal("fresh-login", host.Db.Employee.Single(e => e.ID == saved.ID).UserId);
    }

    [Fact]
    public void The_refusal_exists_in_every_language()
    {
        foreach (var f in new[] { "", ".ar", ".en", ".fr" })
            Assert.Contains($"name=\"{EmployeeService.LoginBelongsToSomeoneElse}\"", Source.Read($"CrossBuy/Resources/SharedResources{f}.resx"));
    }

    // ---------------------------------------------------------------- source helper
    internal static class Source
    {
        public static string Read(string rel)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, rel))) dir = dir.Parent;
            Assert.True(dir != null, "source not found: " + rel);
            return File.ReadAllText(Path.Combine(dir!.FullName, rel));
        }

        // the method from its signature to the next method-level signature, comment lines removed
        public static string Body(string rel, string signature)
        {
            var text = Read(rel);
            var start = text.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, "signature not found: " + signature);
            var next = System.Text.RegularExpressions.Regex.Match(text[(start + signature.Length)..],
                @"\n\s*(\[Http|public |private |protected |internal )");
            var body = next.Success ? text.Substring(start, signature.Length + next.Index) : text[start..];
            return string.Join("\n", body.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        }

        public static int Count(string s, string what) =>
            (s.Length - s.Replace(what, "").Length) / what.Length;

        public static int Index(string s, string what)
        {
            var i = s.IndexOf(what, StringComparison.Ordinal);
            Assert.True(i >= 0, "not found: " + what);
            return i;
        }
    }
}
