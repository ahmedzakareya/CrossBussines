using CrossBuy.BL;
using CrossBuy.BL.Construction;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Construction;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

// ==========================================================================================
// GAPS §12 PHASE 0.1-0.3 (2026-12-16): MAKER / CHECKER on the three construction documents that move money
// or the contract.
//   0.1 a subcontract certificate may not be approved by the person who prepared it;
//   0.2 a variation order may not be approved by the person who prepared it;
//   0.3 a progress measurement may not be confirmed by the engineer who recorded it.
// An unknown preparer is refused too: "someone else" cannot be shown for nobody. The controller part (the
// actor is the signed-in employee, and the subcontract rights are split prepare / approve / post) is pinned
// by the last test.
// Every refusal is asserted against a FRESH context: the document must still be a draft in the database.
// ==========================================================================================
public sealed class ConstructionPhase0MakerCheckerTests
{
    private const int Preparer = 7, Colleague = 9;

    private static SubcontractBillingService SubBilling(ConstructionTestFixture f) =>
        new(f.Db, null!, f.Scopes);   // approval never reaches the payables writer

    private static async Task<SubcontractBilling> CertificateAsync(ConstructionTestFixture f, int? preparer)
    {
        var project = await f.SeedProjectAsync();
        var sub = await f.SeedSubcontractAsync(project.ID);
        var cert = await f.SeedSubcontractCertificateAsync(sub);
        cert.CreatedBy = preparer; cert.GrossWork = 1_000m; cert.CumulativeWork = 1_000m;
        f.Db.SubcontractCertificateLines.Add(new SubcontractCertificateLine
        {
            CompanyID = 1, SubcontractBillingId = cert.ID, SubcontractId = sub.ID, SubcontractScopeId = 1,
            CurrentValue = 1_000m, CumulativeValue = 1_000m, CreatedAt = DateTime.UtcNow, ConcurrencyToken = Guid.NewGuid().ToByteArray()
        });
        await f.Db.SaveChangesAsync();
        return cert;
    }

    private static async Task<string> CertificateStatusAsync(ConstructionTestFixture f, int id)
    {
        await using var fresh = f.NewContext();
        return await fresh.SubcontractBillings.AsNoTracking().Where(b => b.ID == id).Select(b => b.Status).SingleAsync();
    }

    [Fact]
    public async Task Subcontract_certificate_preparer_cannot_approve_it_but_a_colleague_can()
    {
        using var f = new ConstructionTestFixture();
        var cert = await CertificateAsync(f, Preparer);
        var service = SubBilling(f);

        var self = await service.ApproveBillingAsync(1, cert.ID, Preparer);
        Assert.False(self.ok);
        Assert.Equal(SubcontractBillingService.SelfApprovalRefused, self.error);
        Assert.Equal("Draft", await CertificateStatusAsync(f, cert.ID));

        var other = await service.ApproveBillingAsync(1, cert.ID, Colleague);
        Assert.True(other.ok, other.error);
        Assert.Equal("Approved", await CertificateStatusAsync(f, cert.ID));
    }

    [Fact]
    public async Task Subcontract_certificate_with_no_recorded_preparer_is_refused()
    {
        using var f = new ConstructionTestFixture();
        var cert = await CertificateAsync(f, preparer: null);

        var result = await SubBilling(f).ApproveBillingAsync(1, cert.ID, Colleague);

        Assert.False(result.ok);
        Assert.Equal(SubcontractBillingService.NoPreparerRefused, result.error);
        Assert.Equal("Draft", await CertificateStatusAsync(f, cert.ID));
    }

    private static async Task<(VariationOrder vo, int lineId)> DraftVariationAsync(ConstructionTestFixture f, int? preparer)
    {
        var project = await f.SeedProjectAsync();
        await f.Boq.SaveLinesAsync(1, project.ID, new List<BoqLineInput>
        { new() { Code = "A", Description = "Existing", Quantity = 10m, UnitPrice = 5m } }, Preparer, "baseline");
        var lineId = (await f.ActiveLineIdsByCodeAsync(project.ID))["A"];
        var vo = await f.SeedDraftVariationAsync(project.ID, createdBy: preparer);
        var saved = await new VariationOrderService(f.Db, f.Revisions).SaveDraftAsync(1, project.ID, vo.ID, "Change", null,
            "client instruction", new List<VoLineInput> { new() { Kind = "Adjust", BoqItemId = lineId, Quantity = 20m, UnitPrice = 8m } }, Preparer);
        Assert.True(saved.ok, saved.error);
        await f.SetVariationStatusAsync(vo.ID, VariationOrderStatuses.ClientPending);   // approval is the client's answer (phase 1)
        return (vo, lineId);
    }

    private static async Task AssertVariationUntouchedAsync(ConstructionTestFixture f, int voId, int lineId)
    {
        await using var fresh = f.NewContext();
        Assert.Equal(VariationOrderStatuses.ClientPending, await fresh.VariationOrders.AsNoTracking().Where(v => v.ID == voId).Select(v => v.Status).SingleAsync());
        var line = await fresh.BoqItems.AsNoTracking().SingleAsync(b => b.ID == lineId);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(5m, line.UnitPrice);
        Assert.False(await fresh.CommercialRevisions.AsNoTracking().AnyAsync(r => r.SourceVariationOrderId == voId));
    }

    [Fact]
    public async Task Variation_preparer_cannot_approve_it_and_nothing_is_applied()
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId) = await DraftVariationAsync(f, Preparer);

        var result = await new VariationOrderService(f.Db, f.Revisions).ApproveAsync(1, vo.ID, Preparer);

        Assert.False(result.ok);
        Assert.Equal(VariationOrderService.SelfApprovalRefused, result.error);
        await AssertVariationUntouchedAsync(f, vo.ID, lineId);
    }

    [Fact]
    public async Task Variation_with_an_unknown_preparer_or_approver_is_refused()
    {
        using var f = new ConstructionTestFixture();
        var (noPreparer, lineA) = await DraftVariationAsync(f, preparer: null);
        var r1 = await new VariationOrderService(f.Db, f.Revisions).ApproveAsync(1, noPreparer.ID, Colleague);
        Assert.False(r1.ok);
        Assert.Equal(VariationOrderService.UnknownPartyRefused, r1.error);
        await AssertVariationUntouchedAsync(f, noPreparer.ID, lineA);

        using var g = new ConstructionTestFixture();
        var (known, lineB) = await DraftVariationAsync(g, Preparer);
        var r2 = await new VariationOrderService(g.Db, g.Revisions).ApproveAsync(1, known.ID, null);
        Assert.False(r2.ok);
        Assert.Equal(VariationOrderService.UnknownPartyRefused, r2.error);
        await AssertVariationUntouchedAsync(g, known.ID, lineB);
    }

    [Fact]
    public async Task Variation_is_approved_by_a_colleague()
    {
        using var f = new ConstructionTestFixture();
        var (vo, lineId) = await DraftVariationAsync(f, Preparer);

        var result = await new VariationOrderService(f.Db, f.Revisions).ApproveAsync(1, vo.ID, Colleague);

        Assert.True(result.ok, result.error);
        await using var fresh = f.NewContext();
        var row = await fresh.VariationOrders.AsNoTracking().SingleAsync(v => v.ID == vo.ID);
        Assert.Equal("Approved", row.Status);
        Assert.Equal(Colleague, row.ApprovedBy);
        Assert.Equal(20m, (await fresh.BoqItems.AsNoTracking().SingleAsync(b => b.ID == lineId)).Quantity);
    }

    private static async Task<ProjectProgress> MeasurementAsync(ConstructionTestFixture f, int? measurer)
    {
        var project = await f.SeedProjectAsync();
        var m = new ProjectProgress
        {
            CompanyID = 1, ProjectId = project.ID, MeasurementNo = 1, MeasurementDate = DateTime.Today,
            Status = "Draft", CreatedBy = measurer
        };
        f.Db.ProjectProgresses.Add(m);
        await f.Db.SaveChangesAsync();
        return m;
    }

    private static async Task<string> MeasurementStatusAsync(ConstructionTestFixture f, int id)
    {
        await using var fresh = f.NewContext();
        return await fresh.ProjectProgresses.AsNoTracking().Where(p => p.ID == id).Select(p => p.Status).SingleAsync();
    }

    [Fact]
    public async Task Measurer_cannot_confirm_their_own_measurement_but_a_colleague_can()
    {
        using var f = new ConstructionTestFixture();
        var m = await MeasurementAsync(f, Preparer);
        var service = new ProgressService(f.Db);

        var self = await service.ConfirmAsync(1, m.ID, Preparer);
        Assert.False(self.ok);
        Assert.Equal(ProgressService.SelfConfirmRefused, self.error);
        Assert.Equal("Draft", await MeasurementStatusAsync(f, m.ID));

        var other = await service.ConfirmAsync(1, m.ID, Colleague);
        Assert.True(other.ok, other.error);
        Assert.Equal("Confirmed", await MeasurementStatusAsync(f, m.ID));
    }

    [Fact]
    public async Task Measurement_with_no_recorded_measurer_is_refused()
    {
        using var f = new ConstructionTestFixture();
        var m = await MeasurementAsync(f, measurer: null);

        var result = await new ProgressService(f.Db).ConfirmAsync(1, m.ID, Colleague);

        Assert.False(result.ok);
        Assert.Equal(ProgressService.NoMeasurerRefused, result.error);
        Assert.Equal("Draft", await MeasurementStatusAsync(f, m.ID));
    }

    // The services decide against the record's preparer, so the controller must hand them the SIGNED-IN
    // employee (never null - null used to be passed, which left every preparer unrecorded) and the
    // subcontract endpoints must ask the split rights. This reads the endpoint bodies: each assertion
    // fails if its endpoint goes back to the old wiring.
    [Theory]
    [InlineData("SaveProgress", "SaveMeasurementAsync(", "gate.ActorEmployeeId", null)]
    [InlineData("ConfirmProgress", "ConfirmAsync(", "gate.ActorEmployeeId", null)]
    [InlineData("SaveSubBilling", "SaveBillingDraftAsync(", "gate.ActorEmployeeId", "ProjectsActions.BillingPrepare")]
    [InlineData("ApproveSubBilling", "ApproveBillingAsync(", "gate.ActorEmployeeId", "ProjectsActions.BillingApprove")]
    [InlineData("PostSubBilling", "PostBillingAsync(", "gate.ActorEmployeeId", "ProjectsActions.BillingPost")]
    [InlineData("ApproveVariationOrder", "ApproveAsync(", "gate.ActorEmployeeId", null)]
    [InlineData("SubmitVariationOrder", "SubmitAsync(", "gate.ActorEmployeeId", "ProjectsActions.BudgetManage")]
    [InlineData("ReturnVariationOrder", "ReturnAsync(", "gate.ActorEmployeeId", "ProjectsActions.BudgetManage")]
    [InlineData("SendVariationOrderToClient", "SendToClientAsync(", "gate.ActorEmployeeId", "ProjectsActions.BudgetManage")]
    [InlineData("RejectVariationOrder", "RejectAsync(", "gate.ActorEmployeeId", "ProjectsActions.BudgetManage")]
    public void Endpoints_pass_the_signed_in_employee_and_ask_the_split_rights(string action, string call, string actor, string? right)
    {
        var body = EndpointBody(action);
        var callLine = body.Split('\n').Single(l => l.Contains(call));
        Assert.Contains(actor, callLine);
        if (right != null)
        {
            var gateLine = body.Split('\n').First(l => l.Contains("GateAsync("));
            Assert.Contains(right + ",", gateLine);
        }
    }

    // The shared refusal page is now where every refused Projects request lands, so it must obey the house
    // palette: no cross glyph, no amber; a lock in the brand navy.
    [Fact]
    public void Refusal_page_shows_a_navy_lock_with_no_cross_and_no_amber()
    {
        var view = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Account", "AccessDenied.cshtml"));
        Assert.DoesNotContain("-cross", view, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", view, StringComparison.Ordinal);
        Assert.Contains("ki-lock fs-3x text-primary", view, StringComparison.Ordinal);
        Assert.Contains("bg-light-primary", view, StringComparison.Ordinal);
    }

    private static string EndpointBody(string action)
    {
        var source = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "ProjectController.cs")).Replace("\r\n", "\n");
        var start = source.IndexOf($"public async Task<IActionResult> {action}(", StringComparison.Ordinal);
        Assert.True(start >= 0, action + " not found");
        var end = source.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal);
        return source.Substring(start, end - start);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
