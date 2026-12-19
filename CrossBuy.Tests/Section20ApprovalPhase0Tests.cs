using CrossBuy.BL;
using CrossBuy.BL.Platform;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §20 PHASE 0. Pure and source-level: no database, no host.
public class Section20ApprovalPhase0Tests
{
    private static string Code(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return string.Join("\n", File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//")));
    }

    [Fact]  // 0.3: the constructor DI picks rounds by the company currency, and still records events
    public void Inventory_approval_amounts_are_rounded_by_the_company_currency_not_to_two_decimals()
    {
        var greediest = typeof(InventoryApprovalService).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        Assert.Contains(greediest.GetParameters(), p => p.ParameterType == typeof(ICurrencyRounding));
        Assert.Contains(greediest.GetParameters(), p => p.ParameterType == typeof(IBusinessEventService));
        var src = Code("CrossBuy", "BL", "InventoryApprovalService.cs");
        Assert.DoesNotContain("Math.Round(amount, 2)", src);
        Assert.DoesNotContain(":N2}", src);
    }

    [Fact]  // 0.3: the refusals are English constants the screen localizes, not Arabic literals
    public void Inventory_approval_refusals_are_english_constants()
    {
        var src = Code("CrossBuy", "BL", "InventoryApprovalService.cs");
        Assert.DoesNotContain("return (false, \"ليست", src);
        Assert.DoesNotContain("return (false, \"تعذّر", src);
        Assert.Equal("You do not have permission to approve documents", InventoryApprovalService.NoApprovalRight);
        Assert.Equal("The approval decision could not be saved", InventoryApprovalService.DecisionNotSaved);
    }

    [Theory]  // 0.2: a control change needs a reason of 5..400 characters
    [InlineData(null, false)] [InlineData("abc", false)] [InlineData("    abcd  ", false)] [InlineData("audit review", true)]
    public void A_control_change_needs_a_real_reason(string? reason, bool ok) => Assert.Equal(ok, ControlChangeAudit.ReasonRefusal(reason) == null);

    [Fact]  // 0.2: an over-long reason is refused too
    public void A_reason_over_400_is_refused() => Assert.NotNull(ControlChangeAudit.ReasonRefusal(new string('x', 401)));

    [Fact]  // 0.2: the diff keeps only real changes and the detail reads old -> new
    public void The_diff_keeps_only_what_changed()
    {
        var before = new CrossBuy.Models.Context.Admin.HrApprovalPath { Kind = "Leave", ManagerLevels = 2, SlaDays = 3, IsActive = true };
        var after = new CrossBuy.Models.Context.Admin.HrApprovalPath { Kind = "Leave", ManagerLevels = 1, SlaDays = 3, IsActive = false };
        var changes = ControlChangeAudit.Diff(CrossBuy.BL.Hr.HrApprovalPathService.Describe(before, after));
        Assert.Equal(new[] { "ManagerLevels", "Active" }, changes.Select(c => c.Field).ToArray());
        Assert.Equal("ManagerLevels: 2 -> 1; Active: yes -> no", ControlChangeAudit.Detail(changes));
        Assert.Empty(ControlChangeAudit.Diff(CrossBuy.BL.Hr.HrApprovalPathService.Describe(before, before)));
    }

    [Fact]  // 0.2: a removed path keeps its whole definition in the log
    public void A_removed_path_logs_every_field_it_had()
    {
        var gone = new CrossBuy.Models.Context.Admin.HrApprovalPath { Kind = "Loan", ManagerLevels = 2, SlaDays = 4, FinalApproverEmployeeID = 9, IsActive = true };
        var d = ControlChangeAudit.Detail(ControlChangeAudit.Diff(CrossBuy.BL.Hr.HrApprovalPathService.Describe(gone, null)));
        Assert.Contains("Kind: Loan -> (none)", d);
        Assert.Contains("FinalApprover: 9 -> (none)", d);
        Assert.Contains("SlaDays: 4 -> (none)", d);
    }

    [Fact]  // 0.2: every door that changes a control writes the security log
    public void Every_control_door_writes_the_security_log()
    {
        Assert.Contains("ControlChangeAudit.Entry(", Code("CrossBuy", "BL", "Hr", "HrApprovalPaths.cs"));
        var people = Code("CrossBuy", "Controllers", "PeopleController.cs");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(people, @"ControlChangeAudit\.Entry\(\s*\w+(\.CompanyID)?, ""Delegation""").Count);
        Assert.Contains("ControlChangeAudit.Entry(", Code("CrossBuy", "Controllers", "InventoryController.cs"));
    }

    // 0.4: a Kuwait-style calendar (Fri+Sat rest, 08:00-16:00 UTC) with one official holiday on Tue 2026-12-22
    private static CrossBuy.BL.TasksHub.TaskWorkCalendar Kw() => new(true, TimeSpan.FromHours(8), TimeSpan.FromHours(16), TimeZoneInfo.Utc,
        new[] { DayOfWeek.Friday, DayOfWeek.Saturday }, new[] { (new DateTime(2026, 12, 22), false) });

    [Fact]  // 0.4: a weekend no longer burns the limit
    public void A_weekend_does_not_count_against_the_limit()
    {
        var thu = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);           // Thursday 10:00
        Assert.Equal(new DateTime(2026, 12, 20, 10, 0, 0), Kw().DueAfterWorkingDays(thu, 1));   // Sunday 10:00, not Friday
        Assert.False(CrossBuy.BL.Hr.HrApprovalEscalation.Overdue(Kw(), thu, new DateTime(2026, 12, 19, 23, 0, 0), 1));
        Assert.True(CrossBuy.BL.Hr.HrApprovalEscalation.Overdue(Kw(), thu, new DateTime(2026, 12, 20, 10, 0, 0), 1));
    }

    [Fact]  // 0.4: a holiday is skipped and a clock started on a rest day starts at the next opening
    public void Holidays_and_rest_day_starts_are_skipped()
    {
        var mon = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 0, 0), Kw().DueAfterWorkingDays(mon, 1));    // Tuesday is a holiday
        var fri = new DateTime(2026, 12, 18, 13, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 21, 8, 0, 0), Kw().DueAfterWorkingDays(fri, 1));    // from Sunday 08:00, one day on
    }

    [Fact]  // 0.4: the calendar off keeps calendar days, exactly as before
    public void Calendar_off_keeps_calendar_days()
    {
        var t = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(t.AddDays(2), CrossBuy.BL.TasksHub.TaskWorkCalendar.Off.DueAfterWorkingDays(t, 2));
        Assert.False(CrossBuy.BL.Hr.HrApprovalEscalation.Overdue(CrossBuy.BL.TasksHub.TaskWorkCalendar.Off, t, t.AddDays(5), 0));
        Assert.DoesNotContain("TimeSpan.FromDays(path.SlaDays)", Code("CrossBuy", "BL", "Hr", "HrApprovalEscalation.cs"));
    }

    [Fact]  // 0.5: no out-of-turn decision exists to mark: the API gate lets a leave-approve holder through, but both
            // services decide (approve, reject, return) for the stored current approver only, so the request is refused
    public void Only_the_current_approver_can_decide_or_return()
    {
        Assert.Contains("if (req.CurrentApproverEmployeeID != me) return false;", Code("CrossBuy", "BL", "LeaveWorkflowService.cs"));
        Assert.Contains("if (req.CurrentApproverEmployeeID != me) return null;", Code("CrossBuy", "BL", "EmployeeRequestService.cs"));
        var leave = Code("CrossBuy", "BL", "LeaveWorkflowService.cs");
        int core = leave.IndexOf("DecideCoreAsync(int requestId", StringComparison.Ordinal);
        Assert.True(core > 0 && leave.IndexOf("MayDecideAsync(req, approverEmployeeId", core, StringComparison.Ordinal) > core);
    }

    [Fact]  // 0.1: a delegate never takes the requester's own request, nor a second step of one request
    public void A_delegate_takes_a_step_only_when_the_chain_guards_hold()
    {
        Assert.True(CrossBuy.BL.Hr.HrDelegationRouting.MayTake(7, 3, new[] { 9 }));
        Assert.False(CrossBuy.BL.Hr.HrDelegationRouting.MayTake(3, 3, new[] { 9 }));
        Assert.False(CrossBuy.BL.Hr.HrDelegationRouting.MayTake(9, 3, new[] { 9 }));
        Assert.False(CrossBuy.BL.Hr.HrDelegationRouting.MayTake(0, 3, Array.Empty<int>()));
    }

    [Fact]  // 0.1: a held step goes back only when no delegation in force hands it to its holder
    public void A_held_step_goes_back_when_its_delegation_is_over()
    {
        var inForce = new Dictionary<int, int> { [5] = 7 };
        Assert.False(CrossBuy.BL.Hr.HrDelegationRouting.ShouldReturn(5, 7, inForce));
        Assert.True(CrossBuy.BL.Hr.HrDelegationRouting.ShouldReturn(5, 8, inForce));
        Assert.True(CrossBuy.BL.Hr.HrDelegationRouting.ShouldReturn(5, 7, new Dictionary<int, int>()));
    }

    [Fact]  // 0.1: every door that changes a delegation, and the hourly worker, routes the waiting steps
    public void Delegation_routing_runs_on_save_on_end_and_every_hour()
    {
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(Code("CrossBuy", "Controllers", "PeopleController.cs"), @"HrDelegationRouting\.SyncAsync\(").Count);
        Assert.Contains("HrDelegationRouting.SyncAsync(", Code("CrossBuy", "BL", "Hr", "HrApprovalEscalation.cs"));
        Assert.Contains("OnBehalfOfEmployeeID = chainResult.OnBehalfOf", Code("CrossBuy", "BL", "LeaveWorkflowService.cs"));
        Assert.Contains("OnBehalfOfEmployeeID = chainResult.OnBehalfOf", Code("CrossBuy", "BL", "EmployeeRequestService.cs"));
    }
}
