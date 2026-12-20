using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// External consultants (SQL-116) on the developer's own local CrossBuyDB2, over ONE connection inside an outer
// transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class HospitalExternalConsultLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    /// Allows exactly the actions named — the hospital's own role rules are tested elsewhere.
    private sealed class Allow : IHospitalAccessService
    {
        private readonly HashSet<string> _ok;
        public Allow(params string[] ok) => _ok = new HashSet<string>(ok);
        public string Scope => EntityRegistry.ScopeHospital;
        public IReadOnlyCollection<string> Actions => _ok;
        public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default) => Task.FromResult(_ok.Contains(action));
        public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private static async Task<SqlConnection> OpenCheckedAsync(string cs)
    {
        var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        return conn;
    }

    [SkippableFact]
    public async Task On_local_DB2_a_consultant_reads_only_a_live_consented_share_and_the_doctor_decides_the_opinion()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var patient = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.HospitalPatients WHERE CompanyId = 1 ORDER BY ID") ?? 0);
            var employee = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Employee WHERE EmpCompanyID = 1 ORDER BY ID") ?? 0);
            Skip.If(patient == 0 || employee == 0, "no hospital patient or employee in company 1");
            var ctx = new BusinessContext { CompanyId = Company, EmployeeId = employee, UserId = "u", Source = BusinessContextSource.Http };
            var now = DateTime.UtcNow;
            var mark = "S116 " + Guid.NewGuid().ToString("N")[..8];
            var svc = new HospitalExternalConsultService(db, new Allow(HospitalActions.Consult, HospitalActions.Manage));

            // the fee rule is a setting, and its change is in the security log with its reason
            Assert.Null(await svc.SaveSettingsAsync(ctx, new HospitalConsultSettingsInput { Paid = true, DefaultFee = 30m, MaxDays = 10, Reason = mark + " fee rule" }, "127.0.0.1", now));
            Assert.Equal(1, await db.SecurityAuditLog.CountAsync(a => a.Reason == mark + " fee rule" && a.Category == ControlChangeAudit.Category));
            Assert.Equal("Reason", (await svc.SaveSettingsAsync(ctx, new HospitalConsultSettingsInput { Paid = false, DefaultFee = 30m, MaxDays = 10, Reason = "" }, null, now))!.Field);

            var (r1, c1) = await svc.SaveConsultantAsync(ctx, new HospitalConsultantInput { Name = mark + " Weber", Country = "Germany", Specialty = "Cardiology" }, now);
            Assert.Null(r1);
            var share = new HospitalConsultShareInput { ConsultantId = c1!.Value, PatientId = patient, Question = "Read the week's NEWS2 and the troponin trend.", Days = 5, ConsentBy = "The patient", ConsentRelation = HospitalConsentRelation.Self, ConsentGiven = true };
            Assert.Equal("ConsultantId", (await svc.ShareAsync(ctx, share, now)).Refusal!.Field);   // no sign-in yet: nobody could read it
            await db.Set<HospitalConsultant>().Where(c => c.ID == c1).ExecuteUpdateAsync(s => s.SetProperty(c => c.UserId, mark + "-u1"));
            var (_, c2) = await svc.SaveConsultantAsync(ctx, new HospitalConsultantInput { Name = mark + " Other", Country = "France" }, now);
            await db.Set<HospitalConsultant>().Where(c => c.ID == c2).ExecuteUpdateAsync(s => s.SetProperty(c => c.UserId, mark + "-u2"));

            share.Days = 11;
            Assert.Equal("Days", (await svc.ShareAsync(ctx, share, now)).Refusal!.Field);   // the company's limit, not the code's
            share.Days = 5;
            var (r2, grantId) = await svc.ShareAsync(ctx, share, now);
            Assert.Null(r2);
            Assert.Equal("PatientId", (await svc.ShareAsync(ctx, share, now)).Refusal!.Field);   // one live share per pair
            var grant = await db.Set<HospitalConsultGrant>().AsNoTracking().SingleAsync(g => g.ID == grantId);
            Assert.Equal(30m, grant.Fee);                                                       // the fee of its day
            Assert.Equal(employee, grant.ConsentRecordedByEmployeeId);

            var me = (await svc.ConsultantOfAsync(mark + "-u1"))!;
            var other = (await svc.ConsultantOfAsync(mark + "-u2"))!;
            Assert.Null(await svc.RecordAsync(other, grantId!.Value, "10.0.0.2", now.AddMinutes(1)));   // not theirs: nothing, and no read kept
            var rec = await svc.RecordAsync(me, grantId.Value, "10.0.0.1", now.AddMinutes(1));
            Assert.NotNull(rec);
            Assert.Equal(patient, rec!.Patient.Id);
            Assert.Equal(1, await db.Set<HospitalConsultRead>().CountAsync(r => r.GrantId == grantId));
            Assert.Single(await svc.MyGrantsAsync(me, now.AddMinutes(1)));
            Assert.Empty(await svc.MyGrantsAsync(other, now.AddMinutes(1)));

            Assert.Equal("not_found", (await svc.SubmitOpinionAsync(other, grantId.Value, "Someone else's patient — refused.", now))!.Error);
            Assert.Null(await svc.SubmitOpinionAsync(me, grantId.Value, "Troponin is falling; continue the plan and repeat the echo.", now.AddMinutes(2)));
            var ops = await svc.OpinionsAsync(ctx, mark, 1);
            Assert.Equal(1, ops.Total);
            var opinionId = ops.Rows[0].Opinion.ID;
            Assert.Equal("Note", (await svc.DecideAsync(ctx, opinionId, false, "", now))!.Field);
            Assert.Null(await svc.DecideAsync(ctx, opinionId, true, null, now.AddMinutes(3)));
            Assert.NotNull(await svc.DecideAsync(ctx, opinionId, false, "changed my mind", now));   // decided once

            var list = await svc.GrantsAsync(ctx, mark, "live", 1, now.AddMinutes(4));
            Assert.Equal(1, list.Total);
            Assert.Equal(1, list.Rows[0].Reads);
            Assert.Equal(1, list.Rows[0].Opinions);

            Assert.Null(await svc.RevokeAsync(ctx, grantId.Value, "the patient was discharged", now.AddMinutes(5)));
            Assert.Null(await svc.RecordAsync(me, grantId.Value, "10.0.0.1", now.AddMinutes(6)));   // ended: the record closes at once
            Assert.Equal("not_found", (await svc.SubmitOpinionAsync(me, grantId.Value, "A second thought after the end.", now.AddMinutes(6)))!.Error);
            Assert.Null(await svc.LivePatientOfAsync(me, grantId.Value, now.AddMinutes(6)));

            // without the right, nothing moves
            var denied = new HospitalExternalConsultService(db, new Allow(HospitalActions.Read));
            Assert.Equal("forbidden", (await denied.ShareAsync(ctx, share, now)).Refusal!.Error);
            Assert.Equal("forbidden", (await denied.SaveSettingsAsync(ctx, new HospitalConsultSettingsInput { MaxDays = 3, Reason = "not allowed" }, null, now))!.Error);
            Assert.Equal("forbidden", (await denied.SaveConsultantAsync(ctx, new HospitalConsultantInput { Name = "x y z", Country = "y" }, now)).Refusal!.Error);

            // a stopped consultant is nobody at the door
            Assert.Null(await svc.SetActiveAsync(ctx, c2!.Value, false));
            Assert.Null(await svc.ConsultantOfAsync(mark + "-u2"));
        }
        finally { await tx.RollbackAsync(); }
    }
}
