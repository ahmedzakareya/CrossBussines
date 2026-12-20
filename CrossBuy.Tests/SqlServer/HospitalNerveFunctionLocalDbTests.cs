using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// Nerve function test (SQL-117) on the developer's own local CrossBuyDB2, over ONE connection inside an outer
// transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class HospitalNerveFunctionLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private sealed class Allow : IHospitalAccessService
    {
        private readonly HashSet<string> _ok;
        public Allow(params string[] ok) => _ok = new HashSet<string>(ok);
        public string Scope => EntityRegistry.ScopeHospital;
        public IReadOnlyCollection<string> Actions => _ok;
        public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default) => Task.FromResult(_ok.Contains(action));
        public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    [SkippableFact]
    public async Task On_local_DB2_the_device_reading_waits_for_the_doctor_who_signs_it_with_the_systems_grade()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        Assert.StartsWith(Environment.MachineName, (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var patient = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.HospitalPatients WHERE CompanyId = 1 ORDER BY ID") ?? 0);
            var employee = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Employee WHERE EmpCompanyID = 1 ORDER BY ID") ?? 0);
            Skip.If(patient == 0 || employee == 0, "no hospital patient or employee in company 1");
            var ctx = new BusinessContext { CompanyId = Company, EmployeeId = employee, UserId = "u", Source = BusinessContextSource.Http };
            var now = DateTime.UtcNow;
            var svc = new HospitalNerveService(db, new Allow(HospitalActions.Consult, HospitalActions.ClinicalRead));

            // reading the list alone may not request
            var reader = new HospitalNerveService(db, new Allow(HospitalActions.ClinicalRead));
            Assert.Equal("forbidden", (await reader.RequestAsync(ctx, new HospitalNerveRequestInput { PatientId = patient, Indication = "x" }, employee, now)).Refusal!.Error);

            var (r, id) = await svc.RequestAsync(ctx, new HospitalNerveRequestInput { PatientId = patient, Indication = "Type 2 diabetes, numb feet" }, employee, now);
            Assert.Null(r);
            var no = await db.Set<HospitalNerveStudy>().AsNoTracking().Where(s => s.ID == id).Select(s => s.StudyNo).SingleAsync();
            Assert.StartsWith("NERV-", no);

            // the device's message: filed as the device reading, not signed; an unknown line is named in the acknowledgement
            var oru = "MSH|^~\\&|SUDOSCAN|CLINIC|CROSSBUY|HOSP|20261220101500||ORU^R01|SD-1|P|2.5\r" +
                      "PID|1||" + patient + "\r" +
                      "OBR|1|" + no + "||SUDO^Sudoscan\r" +
                      "OBX|1|NM|ESC_HAND_LEFT^Hand left||58.0|uS|||||F\r" +
                      "OBX|2|NM|ESC_HAND_RIGHT^Hand right||54.0|uS|||||F\r" +
                      "OBX|3|NM|ESC_FEET_LEFT^Feet left||46.0|uS|||||F\r" +
                      "OBX|4|NM|ESC_FEET_RIGHT^Feet right||42.0|uS|||||F\r" +
                      "OBX|5|NM|CAN^CAN risk score||38|%|||||F\r" +
                      "OBX|6|NM|TEMP^Room temperature||22|C|||||F\r";
            var imp = await svc.ImportAsync(ctx, oru, now);
            Assert.Equal("AE", imp.Ack);
            Assert.Contains("TEMP", imp.Detail);
            var read = await db.Set<HospitalNerveStudy>().AsNoTracking().SingleAsync(s => s.ID == id);
            Assert.Equal(HospitalNerveStatus.Requested, read.Status);
            Assert.Equal(46.0m, read.FootLeft);
            Assert.Equal(38, read.CanRisk);
            Assert.NotNull(read.DeviceReadAt);
            Assert.Null(read.Grade);   // the grade is the signed report's

            var (rows, _, waiting, _, ready) = await svc.ListAsync(ctx, no, null, null, 1);
            Assert.True(ready);
            Assert.True(waiting >= 1);
            Assert.Single(rows);

            // the doctor confirms (one value corrected) and signs: the grade is worked out, the worse of hands and feet
            var bad = new HospitalNerveReportInput { HandLeft = 58m, HandRight = 54m, FootLeft = 46m, FootRight = 42m, CanRisk = 38 };
            Assert.Equal("Interpretation", (await svc.ReportAsync(ctx, id!.Value, bad, employee, now))!.Field);
            bad.Interpretation = "Severe sudomotor dysfunction of the feet; moderate in the hands.";
            bad.FootRight = 43m;
            Assert.Null(await svc.ReportAsync(ctx, id.Value, bad, employee, now));
            var signed = await db.Set<HospitalNerveStudy>().AsNoTracking().SingleAsync(s => s.ID == id);
            Assert.Equal(HospitalNerveStatus.Reported, signed.Status);
            Assert.Equal(HospitalNerveGrade.Severe, signed.Grade);   // feet mean 44.5 < 50
            Assert.Equal(43m, signed.FootRight);
            Assert.NotNull(await svc.ReportAsync(ctx, id.Value, bad, employee, now));                          // signed once
            Assert.Equal("AR", (await svc.ImportAsync(ctx, oru, now)).Ack);                                   // and the device cannot change it
            Assert.Contains(await svc.SignedForPatientAsync(Company, patient), s => s.ID == id);              // the consultant portal reads it
        }
        finally { await tx.RollbackAsync(); }
    }
}
