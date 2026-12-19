using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Platform;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.7 — the module role screens (Accounting, Inventory, CRM): no self-grant, a reason, and one SecurityAuditLog
// row in the same save as the role change. The rule is pure; the six actions are pinned on the source. No database.
public class Security21RoleAuditTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void Nobody_assigns_a_role_to_himself_but_may_give_his_own_up()
    {
        Assert.Equal(ModuleRoleAudit.FieldEmployee, ModuleRoleAudit.Refusal(7, 7, "covering the month end", granting: true).Field);
        Assert.Null(ModuleRoleAudit.Refusal(7, 7, "leaving the finance team", granting: false).Field);
        Assert.Null(ModuleRoleAudit.Refusal(7, 8, "covering the month end", granting: true).Field);
    }

    [Theory]
    [InlineData(null, "Reason")]
    [InlineData("    ", "Reason")]
    [InlineData("ok", "Reason")]
    [InlineData("month end cover", null)]
    public void A_reason_of_at_least_five_characters_is_required(string? reason, string? field)
        => Assert.Equal(field, ModuleRoleAudit.Refusal(7, 8, reason, granting: true).Field);

    [Fact]
    public void An_unknown_actor_or_an_overlong_reason_is_refused()
    {
        Assert.Equal(ModuleRoleAudit.FieldEmployee, ModuleRoleAudit.Refusal(null, 8, "month end cover", true).Field);
        Assert.Equal(ModuleRoleAudit.FieldReason, ModuleRoleAudit.Refusal(7, 8, new string('x', 401), true).Field);
    }

    [Fact]
    public void The_entry_names_company_actor_subject_role_branch_reason_and_address()
    {
        var e = ModuleRoleAudit.Entry(3, true, "Inventory", 7, 8, "WarehouseKeeper", 12, "  new keeper  ", "10.0.0.5");
        Assert.Equal((3, SecurityAuditEntry.RoleGranted, "Inventory", 7, 8, "role=WarehouseKeeper branch=12", "new keeper", "10.0.0.5"),
            (e.CompanyID, e.Category, e.Scope, e.ActorEmployeeId.GetValueOrDefault(), e.SubjectEmployeeId.GetValueOrDefault(), e.Detail, e.Reason, e.IpAddress));
        Assert.Equal(SecurityAuditEntry.RoleRemoved, ModuleRoleAudit.Entry(3, false, "Crm", 7, 8, "SalesRep", null, "left", null).Category);
    }

    [Theory]
    [InlineData("AccountingController.cs", "AssignAccRole", "AccountingUserRoles.Add(")]
    [InlineData("AccountingController.cs", "RemoveAccRole", "AccountingUserRoles.Remove(")]
    [InlineData("InventoryController.cs", "AssignRole", "InventoryUserRoles.Add(")]
    [InlineData("InventoryController.cs", "RemoveRole", "InventoryUserRoles.Remove(")]
    [InlineData("CrmController.cs", "AssignCrmRole", "CrmUserRoles.Add(")]
    [InlineData("CrmController.cs", "RemoveCrmRole", "CrmUserRoles.Remove(")]
    public void Every_role_screen_write_passes_the_rule_and_records_the_change_in_the_same_save(string file, string action, string write)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Controllers", file));
        var start = src.IndexOf($"public async Task<IActionResult> {action}(", StringComparison.Ordinal);
        Assert.True(start > 0, action);
        var end = src.IndexOf("public async Task<IActionResult>", start + 10, StringComparison.Ordinal);
        var body = src[start..(end > 0 ? end : src.Length)];
        var rule = body.IndexOf("ModuleRoleAudit.Refusal(", StringComparison.Ordinal);
        var change = body.IndexOf(write, StringComparison.Ordinal);
        var audit = body.IndexOf("_context.SecurityAuditLog.Add(CrossBuy.BL.Platform.ModuleRoleAudit.Entry(", StringComparison.Ordinal);
        var save = body.IndexOf("SaveChangesAsync()", change, StringComparison.Ordinal);
        Assert.True(rule > 0 && change > rule, $"{action}: the rule runs before the write");
        Assert.True(audit > change && save > audit, $"{action}: the audit row is added before the one save");
        Assert.Contains("string? reason", body[..body.IndexOf('{')]);
    }
}
