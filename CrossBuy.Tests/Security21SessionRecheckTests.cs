using CrossBuy.BL.Platform;
using Xunit;
using A = CrossBuy.BL.Platform.SessionRecheck.Account;
using O = CrossBuy.BL.Platform.SessionRecheck.Outcome;

namespace CrossBuy.Tests;

// GAPS §21 0.6 — a disabled user, a deactivated employee or a moved security stamp ends the web session within a
// minute. The decision is pure; the wiring into the staff gate and the change-password action is pinned on the source.
public class Security21SessionRecheckTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void The_account_is_read_again_at_most_once_a_minute()
    {
        Assert.True(SessionRecheck.Due(Now, null));
        Assert.True(SessionRecheck.Due(Now, "garbage"));
        Assert.False(SessionRecheck.Due(Now, Now.AddSeconds(-59).Ticks.ToString()));
        Assert.True(SessionRecheck.Due(Now, Now.AddSeconds(-60).Ticks.ToString()));
        Assert.True(SessionRecheck.Due(Now, Now.AddMinutes(5).Ticks.ToString()));   // a time from the future is not trusted
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void A_missing_or_disabled_user_or_employee_ends_the_session(bool exists, bool active, bool endUser, bool employeeActive)
        => Assert.Equal(O.End, SessionRecheck.Decide(new A(exists, active, endUser, employeeActive, "S1"), "S1"));

    [Fact]
    public void A_moved_stamp_ends_the_session_and_the_first_check_records_it()
    {
        var ok = new A(true, true, true, true, "S2");
        Assert.Equal(O.Valid, SessionRecheck.Decide(ok, null));    // first check: nothing recorded yet
        Assert.Equal(O.Valid, SessionRecheck.Decide(ok, "S2"));
        Assert.Equal(O.End, SessionRecheck.Decide(ok, "S1"));      // password changed or "sign out everywhere"
        Assert.Equal(O.End, SessionRecheck.Decide(ok, ""));
    }

    [Fact]
    public void A_recorded_stamp_belongs_to_its_user_only()
    {
        var packed = SessionRecheck.Pack("u-1", "S1");
        Assert.Equal("S1", SessionRecheck.StampFor(packed, "u-1"));
        Assert.Null(SessionRecheck.StampFor(packed, "u-2"));        // another user in the same browser starts afresh
        Assert.Null(SessionRecheck.StampFor(null, "u-1"));
        Assert.Equal("", SessionRecheck.StampFor(SessionRecheck.Pack("u-1", null), "u-1"));
    }

    [Theory]
    [InlineData("{\"ID\":5,\"UserId\":\"abc\"}", "abc")]
    [InlineData("{\"id\":5,\"userId\":\"abc\"}", "abc")]
    [InlineData("{\"ID\":5,\"UserId\":\"\"}", null)]
    [InlineData("{\"ID\":5}", null)]
    [InlineData("not json", null)]
    [InlineData("7", null)]
    [InlineData("[\"abc\"]", null)]
    [InlineData("\"abc\"", null)]
    [InlineData(null, null)]
    public void The_blob_names_its_user_or_nobody(string? json, string? userId)
        => Assert.Equal(userId, SessionRecheck.UserIdOf(json));

    [Fact]
    public void The_staff_gate_rechecks_an_existing_session_and_the_password_change_keeps_its_own()
    {
        var gate = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Models", "SessionValidationMiddleware.cs"));
        var empty = gate.IndexOf("if (string.IsNullOrEmpty(context.Session.GetString(\"Employee\")))", StringComparison.Ordinal);
        var recheck = gate.IndexOf("if (!await StillValidAsync(context))", StringComparison.Ordinal);
        Assert.True(empty > 0 && recheck > empty, "the recheck must run for a session that HAS a blob");
        Assert.Contains("session.Remove(\"Employee\")", gate);
        Assert.Contains("SessionRecheck.Decide(", gate);

        var account = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Controllers", "AccountController.cs"));
        var change = account.IndexOf("ChangePasswordAsync(user", StringComparison.Ordinal);
        var keep = account.IndexOf("SessionRecheck.Pack(user.Id, user.SecurityStamp)", change, StringComparison.Ordinal);
        Assert.True(change > 0 && keep > change, "the changer's own session records the new stamp");
    }
}
