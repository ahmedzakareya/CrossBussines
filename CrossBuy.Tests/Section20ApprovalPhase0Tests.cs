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
}
