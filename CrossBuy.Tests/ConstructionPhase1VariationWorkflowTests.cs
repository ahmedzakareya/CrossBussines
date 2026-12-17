using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Construction;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

// Gap §12 phase 1 (2026-12-18): a variation order is prepared, reviewed by a colleague, sent to the client, and only
// the CLIENT's acceptance applies it to the BOQ, the contract value and the project end date. Every assertion re-reads
// through a new context.
public sealed class ConstructionPhase1VariationWorkflowTests
{
    private const int Preparer = 7, Colleague = 9;

    private static async Task<(VariationOrder vo, int lineId, int projectId)> PreparedAsync(ConstructionTestFixture f, int days = 0, DateTime? endDate = null)
    {
        var project = await f.SeedProjectAsync();
        if (endDate.HasValue) { project.EndDate = endDate; await f.Db.SaveChangesAsync(); }
        await f.Boq.SaveLinesAsync(1, project.ID, new List<BoqLineInput>
        { new() { Code = "A", Description = "Existing", Quantity = 10m, UnitPrice = 5m } }, Preparer, "baseline");
        var lineId = (await f.ActiveLineIdsByCodeAsync(project.ID))["A"];
        var vo = await f.SeedDraftVariationAsync(project.ID, createdBy: Preparer);
        var saved = await Svc(f).SaveDraftAsync(1, project.ID, vo.ID, "Change", null, "client instruction",
            new List<VoLineInput> { new() { Kind = "Adjust", BoqItemId = lineId, Quantity = 20m, UnitPrice = 8m } }, Preparer, days);
        Assert.True(saved.ok, saved.error);
        return (vo, lineId, project.ID);
    }

    private static VariationOrderService Svc(ConstructionTestFixture f) => new(f.Db, f.Revisions);

    private static async Task<VariationOrder> ReadAsync(ConstructionTestFixture f, int id)
    {
        await using var db = f.NewContext();
        return await db.VariationOrders.AsNoTracking().SingleAsync(v => v.ID == id);
    }

    private static async Task AssertNothingAppliedAsync(ConstructionTestFixture f, int voId, int lineId)
    {
        await using var db = f.NewContext();
        var line = await db.BoqItems.AsNoTracking().SingleAsync(b => b.ID == lineId);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(5m, line.UnitPrice);
        Assert.False(await db.CommercialRevisions.AsNoTracking().AnyAsync(r => r.SourceVariationOrderId == voId));
    }

    [Fact]
    public void The_transition_table_is_exactly_the_agreed_workflow()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["Draft"] = new[] { "Submitted" },
            ["Submitted"] = new[] { "Returned", "ClientPending", "Rejected" },
            ["Returned"] = new[] { "Submitted" },
            ["ClientPending"] = new[] { "Approved", "Rejected" },
            ["Approved"] = Array.Empty<string>(),
            ["Rejected"] = Array.Empty<string>(),
        };
        Assert.Equal(expected.Keys.OrderBy(k => k), VariationOrderStatuses.LegalNext.Keys.OrderBy(k => k));
        foreach (var (from, next) in expected)
            Assert.Equal(next.OrderBy(x => x), VariationOrderStatuses.LegalNext[from].OrderBy(x => x));
        Assert.Equal(expected.Keys.OrderBy(k => k), VariationOrderStatuses.All.OrderBy(k => k));
        Assert.True(VariationOrderStatuses.IsEditable("Draft"));
        Assert.True(VariationOrderStatuses.IsEditable("Returned"));
        foreach (var s in new[] { "Submitted", "ClientPending", "Approved", "Rejected", null })
            Assert.False(VariationOrderStatuses.IsEditable(s));
    }

    [Fact]
    public async Task The_full_path_applies_the_order_only_when_the_client_accepts()
    {
        using var f = new ConstructionTestFixture();
        var end = new DateTime(2027, 6, 30);
        var (vo, lineId, projectId) = await PreparedAsync(f, days: 30, endDate: end);
        var svc = Svc(f);

        var s = await svc.SubmitAsync(1, vo.ID, Preparer);
        Assert.True(s.ok, s.error);
        var row = await ReadAsync(f, vo.ID);
        Assert.Equal("Submitted", row.Status);
        Assert.Equal(Preparer, row.SubmittedBy);
        Assert.NotNull(row.SubmittedAt);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);

        var c = await svc.SendToClientAsync(1, vo.ID, Colleague, "  LTR-42  ");
        Assert.True(c.ok, c.error);
        row = await ReadAsync(f, vo.ID);
        Assert.Equal("ClientPending", row.Status);
        Assert.Equal(Colleague, row.ClientSentBy);
        Assert.Equal("LTR-42", row.ClientRef);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);
        var pending = await svc.RevisedContractValueAsync(1, projectId);
        Assert.Equal(0m, pending.ApprovedChanges);
        Assert.Equal(row.Value, pending.PendingClient);
        Assert.NotEqual(0m, pending.PendingClient);

        var a = await svc.ApproveAsync(1, vo.ID, Colleague);
        Assert.True(a.ok, a.error);
        row = await ReadAsync(f, vo.ID);
        Assert.Equal("Approved", row.Status);
        Assert.Equal(Colleague, row.ApprovedBy);
        await using var db = f.NewContext();
        var line = await db.BoqItems.AsNoTracking().SingleAsync(b => b.ID == lineId);
        Assert.Equal(20m, line.Quantity);
        Assert.Equal(8m, line.UnitPrice);
        Assert.Equal(end.AddDays(30), (await db.Projects.AsNoTracking().SingleAsync(p => p.ID == projectId)).EndDate);
        var after = await svc.RevisedContractValueAsync(1, projectId);
        Assert.Equal(0m, after.PendingClient);
        Assert.Equal(row.Value, after.ApprovedChanges);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Submitted")]
    [InlineData("Returned")]
    [InlineData("Rejected")]
    public async Task Approval_before_the_client_stage_is_refused_and_nothing_is_applied(string status)
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId, _) = await PreparedAsync(f);
        await f.SetVariationStatusAsync(vo.ID, status);

        var r = await Svc(f).ApproveAsync(1, vo.ID, Colleague);

        Assert.False(r.ok);
        Assert.Equal(VariationOrderService.WrongStateRefused, r.error);
        Assert.Equal(status, (await ReadAsync(f, vo.ID)).Status);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);
    }

    [Fact]
    public async Task A_second_acceptance_finds_the_order_already_applied()
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId, _) = await PreparedAsync(f);
        await f.SetVariationStatusAsync(vo.ID, "ClientPending");
        Assert.True((await Svc(f).ApproveAsync(1, vo.ID, Colleague)).ok);

        var again = await Svc(f).ApproveAsync(1, vo.ID, Colleague);

        Assert.False(again.ok);
        Assert.Equal(VariationOrderService.WrongStateRefused, again.error);
        await using var db = f.NewContext();
        Assert.Equal(1, await db.CommercialRevisions.AsNoTracking().CountAsync(r => r.SourceVariationOrderId == vo.ID));
        Assert.Equal(20m, (await db.BoqItems.AsNoTracking().SingleAsync(b => b.ID == lineId)).Quantity);
    }

    [Fact]
    public async Task The_preparer_cannot_review_their_own_order()
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId, _) = await PreparedAsync(f);
        Assert.True((await Svc(f).SubmitAsync(1, vo.ID, Preparer)).ok);

        var send = await Svc(f).SendToClientAsync(1, vo.ID, Preparer, null);
        var ret = await Svc(f).ReturnAsync(1, vo.ID, Preparer, "fix it");
        var rej = await Svc(f).RejectAsync(1, vo.ID, Preparer, "no");

        Assert.Equal(VariationOrderService.SelfReviewRefused, send.error);
        Assert.Equal(VariationOrderService.SelfReviewRefused, ret.error);
        Assert.Equal(VariationOrderService.SelfReviewRefused, rej.error);
        Assert.Equal("Submitted", (await ReadAsync(f, vo.ID)).Status);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);
    }

    [Fact]
    public async Task A_return_needs_a_reason_reopens_editing_and_a_resubmission_clears_the_note()
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId, projectId) = await PreparedAsync(f);
        var svc = Svc(f);
        Assert.True((await svc.SubmitAsync(1, vo.ID, Preparer)).ok);

        var blank = await svc.ReturnAsync(1, vo.ID, Colleague, "   ");
        Assert.Equal(VariationOrderService.NoteRequired, blank.error);
        Assert.Equal("Submitted", (await ReadAsync(f, vo.ID)).Status);

        // a submitted order is not editable and cannot be deleted
        var locked = await svc.SaveDraftAsync(1, projectId, vo.ID, "x", null, "r",
            new List<VoLineInput> { new() { Kind = "Adjust", BoqItemId = lineId, Quantity = 1m, UnitPrice = 1m } }, Preparer);
        Assert.Equal(VariationOrderService.NotEditableRefused, locked.error);
        Assert.Equal(VariationOrderService.NotEditableRefused, (await svc.DeleteAsync(1, vo.ID)).error);

        Assert.True((await svc.ReturnAsync(1, vo.ID, Colleague, " price too high ")).ok);
        var row = await ReadAsync(f, vo.ID);
        Assert.Equal("Returned", row.Status);
        Assert.Equal("price too high", row.DecisionNote);

        var edited = await svc.SaveDraftAsync(1, projectId, vo.ID, "Change", null, "client instruction",
            new List<VoLineInput> { new() { Kind = "Adjust", BoqItemId = lineId, Quantity = 15m, UnitPrice = 8m } }, Preparer);
        Assert.True(edited.ok, edited.error);
        Assert.Equal(VariationOrderService.NotEditableRefused, (await svc.DeleteAsync(1, vo.ID)).error);   // reviewed: stays on record

        Assert.True((await svc.SubmitAsync(1, vo.ID, Preparer)).ok);
        row = await ReadAsync(f, vo.ID);
        Assert.Equal("Submitted", row.Status);
        Assert.Null(row.DecisionNote);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);
    }

    [Theory]
    [InlineData("Submitted")]
    [InlineData("ClientPending")]
    public async Task A_rejection_is_final_and_applies_nothing(string from)
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId, _) = await PreparedAsync(f);
        await f.SetVariationStatusAsync(vo.ID, from);
        var svc = Svc(f);

        Assert.Equal(VariationOrderService.NoteRequired, (await svc.RejectAsync(1, vo.ID, Colleague, null)).error);
        var r = await svc.RejectAsync(1, vo.ID, Colleague, "client declined");
        Assert.True(r.ok, r.error);

        var row = await ReadAsync(f, vo.ID);
        Assert.Equal("Rejected", row.Status);
        Assert.Equal(Colleague, row.RejectedBy);
        Assert.Equal("client declined", row.DecisionNote);
        foreach (var next in new Func<Task<(bool ok, string? error)>>[]
                 { () => svc.SubmitAsync(1, vo.ID, Preparer), () => svc.SendToClientAsync(1, vo.ID, Colleague, null),
                   () => svc.ApproveAsync(1, vo.ID, Colleague), () => svc.RejectAsync(1, vo.ID, Colleague, "again") })
            Assert.Equal(VariationOrderService.WrongStateRefused, (await next()).error);
        await AssertNothingAppliedAsync(f, vo.ID, lineId);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task A_time_extension_outside_0_to_3650_days_is_refused(int days)
    {
        using var f = new ConstructionTestFixture();
        var project = await f.SeedProjectAsync();
        var r = await Svc(f).SaveDraftAsync(1, project.ID, 0, "Change", null, "r",
            new List<VoLineInput> { new() { Kind = "New", Description = "x", Quantity = 1m, UnitPrice = 1m } }, Preparer, days);
        Assert.False(r.ok);
        Assert.Equal(VariationOrderService.TimeExtensionRefused, r.error);
    }

    [Fact]
    public async Task A_project_with_no_end_date_keeps_none_after_an_extension()
    {
        using var f = new ConstructionTestFixture();
        var (vo, _, projectId) = await PreparedAsync(f, days: 15, endDate: null);
        await f.SetVariationStatusAsync(vo.ID, "ClientPending");
        Assert.True((await Svc(f).ApproveAsync(1, vo.ID, Colleague)).ok);
        await using var db = f.NewContext();
        Assert.Null((await db.Projects.AsNoTracking().SingleAsync(p => p.ID == projectId)).EndDate);
        Assert.Equal(15, (await ReadAsync(f, vo.ID)).TimeExtensionDays);
    }

    // ---- source pins: the screen and the slice ----

    [Fact]
    public void The_screen_has_no_form_inside_another_form()
    {
        var view = Source("CrossBuy", "Views", "Project", "VariationOrders.cshtml");
        var depth = 0;
        foreach (Match m in Regex.Matches(view, @"<form\b|</form>", RegexOptions.IgnoreCase))
        {
            depth += m.Value.StartsWith("</", StringComparison.Ordinal) ? -1 : 1;
            Assert.InRange(depth, 0, 1);
        }
        Assert.Equal(0, depth);
        Assert.DoesNotContain("alert-success", view, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", view, StringComparison.Ordinal);
        Assert.DoesNotContain("-cross", view, StringComparison.Ordinal);
        Assert.DoesNotContain("confirm(", view.Replace("cbConfirm(", ""), StringComparison.Ordinal);
    }

    [Fact]
    public void The_slice_check_holds_exactly_the_workflow_statuses()
    {
        var sql = Source("CrossBuy", "deploy", "sql", "projects_phase1_variation_workflow.sql");
        var check = Regex.Match(sql, @"CHECK \(Status IN \(([^)]*)\)\)").Groups[1].Value;
        var inCheck = Regex.Matches(check, @"N''(\w+)''").Select(m => m.Groups[1].Value).OrderBy(s => s);
        Assert.Equal(VariationOrderStatuses.All.OrderBy(s => s), inCheck);
        Assert.Contains($"TimeExtensionDays <= {VariationOrderService.MaxTimeExtensionDays}", sql, StringComparison.Ordinal);
        Assert.Contains("ClientRef    nvarchar(80)", sql, StringComparison.Ordinal);
        Assert.Contains("DecisionNote nvarchar(500)", sql, StringComparison.Ordinal);
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }
}
