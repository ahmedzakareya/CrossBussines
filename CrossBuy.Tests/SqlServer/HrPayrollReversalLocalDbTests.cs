using CrossBuy.BL;
using CrossBuy.Models.Context.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §8 P0-3 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// The REAL AccountingPostingService runs (preview, post, reverse); the journal writer is the shared stand-in (LedgerRows),
// attendance is empty and money rounds at 3 decimals. Company 1, December 2026: a month company 1 has not posted.
[Collection(LocalDb2Collection.Name)]
public sealed class HrPayrollReversalLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1, Year = 2026, Month = 12;

    private sealed class Keys : IStringLocalizer<CrossBuy.SharedResources>
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments));
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
    }

    private sealed class NoAttendance : IAttendanceService
    {
        public Task<List<AttendanceMonthRow>> MonthlySummaryAsync(int companyId, int year, int month) => Task.FromResult(new List<AttendanceMonthRow>());
        public Task<AttendancePolicies?> PolicyForAsync(int employeeId) => throw new InvalidOperationException("not used");
        public Task<(bool ok, string? error, AttendanceRecord? rec)> RecordAsync(int companyId, int employeeId, DateTime date, DateTime? checkIn, DateTime? checkOut, string source, string? notes, string? userId)
            => throw new InvalidOperationException("not used");
        public Task<List<AttendanceRecord>> ForMonthAsync(int companyId, int? employeeId, int year, int month) => throw new InvalidOperationException("not used");
    }

    private sealed class ThreeDecimals : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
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

    private static async Task SetPolicyAsync(SqlConnection conn, SqlTransaction tx, string detail, string rerun)
    {
        await using var cmd = new SqlCommand(
            $"UPDATE dbo.AccountingSettings SET PayrollPostingDetail = @d, PayrollRerunAfterReversal = @r WHERE CompanyID = {Company}; " +
            $"IF @@ROWCOUNT = 0 INSERT dbo.AccountingSettings (CompanyID, ApprovalThreshold, RateMaxAgeDays, RateStaleBehavior, PayrollPostingDetail, PayrollRerunAfterReversal) VALUES ({Company}, 0, 0, N'Warn', @d, @r);",
            conn, tx);
        cmd.Parameters.AddWithValue("@d", detail);
        cmd.Parameters.AddWithValue("@r", rerun);
        await cmd.ExecuteNonQueryAsync();
    }

    // Post December, reverse it, then run it again. Grouped/PerEmployee decides the salary lines; Allowed/Blocked decides
    // whether the reversed month posts again. The reversed payslips are kept and marked; the live re-run sits beside them.
    [SkippableTheory]
    [InlineData("Grouped", "Allowed")]
    [InlineData("PerEmployee", "Allowed")]
    [InlineData("Grouped", "Blocked")]
    public async Task On_local_DB2_a_payroll_month_is_posted_reversed_and_run_again_as_the_company_chose(string detail, string rerun)
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        Skip.If(!periods.ContainsKey((Year, Month)), "no open period of company 1 covers December 2026");
        Skip.If((int)(await LocalDb2.Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.JournalEntries WHERE CompanyID = {Company} AND SourceType = N'Payroll' AND SourceId = {Year * 100 + Month}"))! > 0,
            "company 1 already has a December 2026 payroll entry");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await SetPolicyAsync(conn, outer, detail, rerun);
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var svc = new AccountingPostingService(db, new LedgerRows(db, periods), new NoAttendance(), new ThreeDecimals(), new Keys());

            var pre = await svc.PreviewPayrollAsync(Company, Year, Month);
            Skip.If(pre.Refusal != null, "company 1 cannot run payroll here: " + pre.Refusal);
            Skip.If(pre.Employees.Count == 0 || pre.TotalGross <= 0, "company 1 has no postable payroll for December");
            var salaried = pre.Employees.Where(x => x.EarningExpense > 0).ToList();

            // (1) post
            var (ok, err, entryId) = await svc.PostPayrollRunAsync(Company, Year, Month, null);
            Assert.True(ok, err);
            await using (var fresh = LocalDb2.Ctx(conn, outer, Company))
            {
                var salaryAcc = await fresh.PostingRules.AsNoTracking().Where(r => r.CompanyID == Company && r.SourceType == "Payroll" && r.ComponentCode == "BasicSalary").Select(r => r.DebitAccountId).SingleAsync();
                var salaryLines = await fresh.JournalEntryLines.AsNoTracking().CountAsync(l => l.JournalEntryId == entryId && l.AccountId == salaryAcc && l.Debit > 0);
                var groups = salaried.Select(x => (x.CostCenterId, x.BranchId)).Distinct().Count();
                Assert.Equal(detail == "PerEmployee" ? salaried.Count : groups, salaryLines);
                Assert.Equal(pre.Employees.Count, await fresh.Payslips.AsNoTracking().CountAsync(s => s.CompanyID == Company && s.Year == Year && s.Month == Month && s.ReversedAt == null && s.JournalEntryId == entryId));
            }

            // a second post of a posted month is refused under the lock
            var (again, againErr, _) = await svc.PostPayrollRunAsync(Company, Year, Month, null);
            Assert.False(again);
            Assert.NotNull(againErr);

            // (2) reverse: the reason is required; then the entry turns Reversed and every payslip is kept, marked
            Assert.False((await svc.ReversePayrollRunAsync(Company, Year, Month, "  ", null)).ok);
            var (rok, rerr, reversalId) = await svc.ReversePayrollRunAsync(Company, Year, Month, "test reversal", null);
            Assert.True(rok, rerr);
            await using (var fresh = LocalDb2.Ctx(conn, outer, Company))
            {
                Assert.Equal("Reversed", await fresh.JournalEntries.AsNoTracking().Where(e => e.ID == entryId).Select(e => e.Status).SingleAsync());
                var slips = await fresh.Payslips.AsNoTracking().Where(s => s.CompanyID == Company && s.Year == Year && s.Month == Month).ToListAsync();
                Assert.Equal(pre.Employees.Count, slips.Count);
                Assert.All(slips, s => { Assert.NotNull(s.ReversedAt); Assert.Equal(reversalId, s.ReversalEntryId); });
            }
            Assert.False((await svc.ReversePayrollRunAsync(Company, Year, Month, "again", null)).ok);   // nothing posted is left to reverse

            // (3) run again, as the policy says
            var preAgain = await svc.PreviewPayrollAsync(Company, Year, Month);
            Assert.False(preAgain.AlreadyPosted);
            var (ok2, err2, entry2) = await svc.PostPayrollRunAsync(Company, Year, Month, null);
            if (rerun == "Blocked")
            {
                Assert.NotNull(preAgain.Refusal);
                Assert.False(ok2);
                Assert.Contains("does not allow running it again", err2);
                return;
            }
            Assert.Null(preAgain.Refusal);
            Assert.True(ok2, err2);
            await using (var fresh = LocalDb2.Ctx(conn, outer, Company))
            {
                Assert.Equal(pre.Employees.Count, await fresh.Payslips.AsNoTracking().CountAsync(s => s.CompanyID == Company && s.Year == Year && s.Month == Month && s.ReversedAt == null && s.JournalEntryId == entry2));
                Assert.Equal(pre.Employees.Count, await fresh.Payslips.AsNoTracking().CountAsync(s => s.CompanyID == Company && s.Year == Year && s.Month == Month && s.ReversedAt != null));
            }
        }
        finally { await outer.RollbackAsync(); }
    }

    // A month whose net pay was disbursed cannot be reversed: the payment would be left paying a liability that is gone.
    [SkippableFact]
    public async Task On_local_DB2_a_paid_payroll_month_refuses_reversal()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        Skip.If(!periods.ContainsKey((Year, Month)), "no open period of company 1 covers December 2026");
        Skip.If((int)(await LocalDb2.Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.JournalEntries WHERE CompanyID = {Company} AND SourceType = N'Payroll' AND SourceId = {Year * 100 + Month}"))! > 0,
            "company 1 already has a December 2026 payroll entry");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await SetPolicyAsync(conn, outer, "Grouped", "Allowed");
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var journals = new LedgerRows(db, periods);
            var svc = new AccountingPostingService(db, journals, new NoAttendance(), new ThreeDecimals(), new Keys());
            var pre = await svc.PreviewPayrollAsync(Company, Year, Month);
            Skip.If(pre.Refusal != null || pre.Employees.Count == 0 || pre.TotalGross <= 0, "company 1 has no postable payroll for December");
            var (ok, err, entryId) = await svc.PostPayrollRunAsync(Company, Year, Month, null);
            Assert.True(ok, err);

            // the month's net pay, disbursed (a posted PayrollPay entry for the same period)
            var lines = await db.JournalEntryLines.AsNoTracking().Where(l => l.JournalEntryId == entryId).Select(l => new { l.AccountId, l.Debit, l.Credit }).ToListAsync();
            var net = lines.OrderByDescending(l => l.Credit).First();
            var (pok, perr, _) = await journals.CreateAndPostAsync(new JournalEntryInput
            {
                CompanyID = Company, EntryDate = new DateTime(Year, Month, 28), JournalType = "Auto", SourceType = "PayrollPay", SourceId = Year * 100 + Month,
                Description = "test pay", DescriptionEn = "test pay",
                Lines = new List<JournalLineInput> { new() { AccountId = net.AccountId, Debit = 1m, Credit = 0 }, new() { AccountId = lines.First(l => l.Debit > 0).AccountId, Debit = 0, Credit = 1m } },
            }, null);
            Assert.True(pok, perr);

            var (rok, rerr, _) = await svc.ReversePayrollRunAsync(Company, Year, Month, "test", null);
            Assert.False(rok);
            Assert.Contains("already paid", rerr);
            await using var fresh = LocalDb2.Ctx(conn, outer, Company);
            Assert.Equal("Posted", await fresh.JournalEntries.AsNoTracking().Where(e => e.ID == entryId).Select(e => e.Status).SingleAsync());
            Assert.Equal(0, await fresh.Payslips.AsNoTracking().CountAsync(s => s.CompanyID == Company && s.Year == Year && s.Month == Month && s.ReversedAt != null));
        }
        finally { await outer.RollbackAsync(); }
    }
}
