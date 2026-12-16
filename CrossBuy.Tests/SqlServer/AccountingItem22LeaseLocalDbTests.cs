using System.Data.Common;
using CrossBuy.BL;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING PHASE 1 (item 22) — a lease from creation to its first posted month on a REAL database WITHOUT creating
// one (owner policy: no new databases). It runs against the developer's own local CrossBuyDB2, where SQL-100 is applied,
// over ONE connection inside an outer transaction that is ALWAYS rolled back: nothing survives. Gated by
// CROSSBUY_TEST_LOCAL_DB2; refuses any server that is not this computer and any other database name.
//
// The journal writer is a stand-in that writes real JournalEntries / JournalEntryLines rows on the same transaction:
// item 22 is a CALLER of JournalEntryService (which is not changed here), so what is proved is the lease side —
// the claims, the schedule, the branch it hands over, the refusals, and that the ledger and the schedule agree.
[Collection(LocalDb2Collection.Name)]
public sealed class AccountingItem22LeaseLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;
    private static readonly DateTime Start = new(2026, 1, 1);

    [SkippableFact]
    public async Task On_local_DB2_a_lease_is_created_activated_and_posts_its_month_once_with_its_branch()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await Scalar(conn, null, "SELECT DB_NAME()"))!);
        Assert.NotNull(await Scalar(conn, null, "SELECT OBJECT_ID('dbo.LeaseScheduleLines','U')"));

        // what company 1 offers: three asset, one liability and two expense accounts that need no project/cost centre,
        // a branch of its own, one of another company, and an open period for January and for the first month end
        // the right-of-use asset and its accumulated depreciation are never cash or bank; the payment account is
        var cashSql = $"(SELECT ID FROM dbo.Accounts WHERE CompanyID = {Company} AND CashFlowCategory = N'Cash' UNION SELECT GlAccountId FROM dbo.BankAccounts WHERE CompanyID = {Company} UNION SELECT GlAccountId FROM dbo.CashBoxes WHERE CompanyID = {Company})";
        var nonCash = await Ids(conn, "ASSET", 2, $"AND a.ID NOT IN {cashSql}");
        var cashAcc = await Ids(conn, "ASSET", 1, $"AND a.ID IN {cashSql}");
        var assets = nonCash.Concat(cashAcc).ToList();
        var liab = await Ids(conn, "LIAB", 1);
        var exp = await Ids(conn, "EXP", 2);
        Skip.If(assets.Count < 3 || liab.Count < 1 || exp.Count < 2, "company 1 lacks plain postable accounts");
        var branch = await Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Branches WHERE CompanyID = {Company} ORDER BY ID");
        var foreignBranch = await Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Branches WHERE CompanyID <> {Company} ORDER BY ID");
        Skip.If(branch is null or DBNull, "company 1 has no branch");
        var periods = await PeriodIdsAsync(conn);
        Skip.If(periods.Count == 0, "no open fiscal period covers January 2026 for company 1");
        var leaseNo = "T22-" + Guid.NewGuid().ToString("N")[..8];
        var before = (int)(await Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.Leases WHERE LeaseNo = N'{leaseNo}'"))!;

        LeaseForm Form() => new()
        {
            LeaseNo = leaseNo, Name = "عقد اختبار البند 22", NameEn = "Item 22 test lease", BranchId = (int)branch!,
            StartDate = Start, TermMonths = 24, PaymentAmount = 1000m, PaymentTiming = LeaseTimings.Arrears, AnnualRatePercent = 6m,
            InitialDirectCosts = 500m,
            RouAssetAccountId = assets[0], RouAccumDepAccountId = assets[1], PaymentAccountId = assets[2],
            LiabilityAccountId = liab[0], InterestAccountId = exp[0], DepreciationAccountId = exp[1],
        };

        await using (var outer = (SqlTransaction)await conn.BeginTransactionAsync())
        {
            await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
            await using var db = Ctx(conn, outer, Company);
            var journals = new LedgerRows(db, periods);
            var svc = new LeaseService(db, journals);

            // 1) REFUSALS before anything is written
            var cashRou = Form(); cashRou.RouAssetAccountId = cashAcc[0]; cashRou.PaymentAccountId = nonCash[0];
            Assert.Equal(("rouAssetAccountId", CashAccounts.Refusal), ((await svc.CreateAsync(Company, cashRou, null)).Refusal?.Field, (await svc.CreateAsync(Company, cashRou, null)).Refusal?.Message));
            var same = Form(); same.PaymentAccountId = same.RouAssetAccountId;
            Assert.Equal("paymentAccountId", (await svc.CreateAsync(Company, same, null)).Refusal?.Field);
            var depOnInterest = Form(); depOnInterest.DepreciationAccountId = depOnInterest.InterestAccountId;
            Assert.Equal("depreciationAccountId", (await svc.CreateAsync(Company, depOnInterest, null)).Refusal?.Field);
            if (foreignBranch is int fb)
            {
                var foreign = Form(); foreign.BranchId = fb;
                Assert.Equal("branchId", (await svc.CreateAsync(Company, foreign, null)).Refusal?.Field);
            }

            // 2) CREATED: a draft with its whole schedule, which is the plan
            var (refusal, id) = await svc.CreateAsync(Company, Form(), null);
            Assert.Null(refusal);
            var lease = await db.Leases.AsNoTracking().SingleAsync(l => l.ID == id);
            Assert.Equal((LeaseStatuses.Draft, (int?)branch), (lease.Status, lease.BranchId));
            var plan = LeaseMath.Plan(Start, 24, 1000m, 0.06m, LeaseTimings.Arrears, 500m, 2);
            var stored = await db.LeaseScheduleLines.AsNoTracking().Where(l => l.LeaseId == id).OrderBy(l => l.No).ToListAsync();
            Assert.Null(LeaseService.ScheduleBreak(plan, stored));

            // 3) A BROKEN CHAIN refuses activation: month 7 opens one unit high, every row still passes its CHECK
            outer.Save("chain");
            await db.LeaseScheduleLines.Where(l => l.LeaseId == id && l.No == 7).ExecuteUpdateAsync(u => u
                .SetProperty(l => l.OpeningLiability, l => l.OpeningLiability + 1m)
                .SetProperty(l => l.Principal, l => l.Principal + 1m)
                .SetProperty(l => l.Interest, l => l.Interest - 1m));
            Assert.NotNull(await svc.ActivateAsync(Company, id!.Value, null));
            Assert.Equal(LeaseStatuses.Draft, await db.Leases.AsNoTracking().Where(l => l.ID == id).Select(l => l.Status).SingleAsync());
            outer.Rollback("chain");
            db.ChangeTracker.Clear();

            // 4) ACTIVATED: one recognition entry, with the lease's branch, Dr ROU = liability + IDC
            Assert.Null(await svc.ActivateAsync(Company, id.Value, null));
            Assert.NotNull(await svc.ActivateAsync(Company, id.Value, null));                  // a second click is refused
            lease = await db.Leases.AsNoTracking().SingleAsync(l => l.ID == id);
            Assert.Equal(LeaseStatuses.Active, lease.Status);
            Assert.Equal((plan.Liability, plan.RightOfUse), (lease.InitialLiability, lease.RouAmount));
            var rec = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.ID == lease.RecognitionJournalEntryId);
            Assert.Equal(((int?)branch, LeaseService.SourceType, (int?)id), (rec.BranchId, rec.SourceType, rec.SourceId));
            Assert.Equal(plan.RightOfUse, rec.Lines.Where(l => l.AccountId == assets[0]).Sum(l => l.Debit));
            Assert.Equal(plan.Liability, rec.Lines.Where(l => l.AccountId == liab[0]).Sum(l => l.Credit));
            Assert.Equal(500m, rec.Lines.Where(l => l.AccountId == assets[2]).Sum(l => l.Credit));

            // 5) THE FIRST MONTH posts once, with the branch; a second run finds nothing
            var asOf = plan.Months[0].PeriodDate;
            Assert.Equal(1, await svc.DueCountAsync(Company, asOf));
            var run = await svc.RunDueAsync(Company, asOf, null);
            Assert.Empty(run.Failures);
            Assert.Equal(1, run.Posted + run.Drafts);
            var again = await svc.RunDueAsync(Company, asOf, null);
            Assert.Equal((0, 0), (again.Posted, again.Drafts));
            Assert.Equal(0, await svc.DueCountAsync(Company, asOf));
            var m1 = await db.LeaseScheduleLines.AsNoTracking().SingleAsync(l => l.LeaseId == id && l.No == 1);
            Assert.NotNull(m1.JournalEntryId);
            var e1 = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.ID == m1.JournalEntryId);
            Assert.Equal((int?)branch, e1.BranchId);
            Assert.All(e1.Lines, l => Assert.Equal((int?)branch, l.BranchId));
            Assert.Equal(e1.Lines.Sum(l => l.Debit), e1.Lines.Sum(l => l.Credit));
            Assert.Equal(1, await db.LeaseScheduleLines.AsNoTracking().CountAsync(l => l.LeaseId == id && l.JournalEntryId != null));

            // 6) THE LEDGER AGREES WITH THE SCHEDULE, and a lease with a posted month cannot be cancelled
            var detail = await svc.GetAsync(Company, id.Value, asOf);
            Assert.NotNull(detail);
            if (run.Posted == 1)
            {
                Assert.Equal(plan.Months[0].Closing, detail!.ScheduleLiability);
                Assert.Equal(detail.ScheduleLiability, detail.LedgerLiability);
                Assert.Equal(1, detail.PostedCount);
            }
            Assert.NotNull(await svc.CancelAsync(Company, id.Value, null));
            Assert.Equal(LeaseStatuses.Active, await db.Leases.AsNoTracking().Where(l => l.ID == id).Select(l => l.Status).SingleAsync());

            // 7) ANOTHER COMPANY sees none of it
            Assert.Null(await svc.GetAsync(Company + 100000, id.Value, asOf));
            Assert.Equal(0, await svc.DueCountAsync(Company + 100000, plan.Months[^1].PeriodDate));

            await outer.RollbackAsync();
        }

        // FRESH CONNECTION: nothing survived
        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(before, (int)(await Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Leases WHERE LeaseNo = N'{leaseNo}'"))!);
    }

    // Settings › Account mapping: the right-of-use asset and its depreciation roles refuse a cash or bank account, the same
    // set the lease dialog leaves out. Always rolled back; a refusal writes nothing anyway.
    [SkippableFact]
    public async Task On_local_DB2_the_account_map_refuses_a_cash_account_for_the_right_of_use_roles()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await Scalar(conn, null, "SELECT DB_NAME()"))!);

        var cashSql = $"(SELECT ID FROM dbo.Accounts WHERE CompanyID = {Company} AND CashFlowCategory = N'Cash' UNION SELECT GlAccountId FROM dbo.BankAccounts WHERE CompanyID = {Company} UNION SELECT GlAccountId FROM dbo.CashBoxes WHERE CompanyID = {Company})";
        var cashAcc = await Ids(conn, "ASSET", 1, $"AND a.ID IN {cashSql}");
        var nonCash = await Ids(conn, "ASSET", 1, $"AND a.ID NOT IN {cashSql}");
        Skip.If(cashAcc.Count < 1 || nonCash.Count < 1, "company 1 lacks a plain cash and a plain non-cash asset account");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        await using var db = Ctx(conn, outer, Company);
        var map = new AccountMap(db);
        foreach (var role in new[] { AccountRole.RightOfUseAsset, AccountRole.LeaseAccumDepreciation })
        {
            var refused = await map.SaveAsync(Company, role, cashAcc[0], null);
            Assert.Equal(CashAccounts.Refusal, refused?.Text);
            // a plain asset account is not caught by this rule
            Assert.NotEqual(CashAccounts.Refusal, (await map.SaveAsync(Company, role, nonCash[0], null))?.Text);
        }
        await outer.RollbackAsync();
    }

    /// Writes the entry it is handed as real rows on the test's transaction (a draft, then posted when asked), the header branch on
    /// every line that carries none, as JournalEntryService does. Nothing else of the writer is needed here.
    private sealed class LedgerRows : IJournalEntryService
    {
        private readonly CrossDbContext _db; private readonly IReadOnlyDictionary<(int, int), int> _periods;
        public LedgerRows(CrossDbContext db, IReadOnlyDictionary<(int, int), int> periods) { _db = db; _periods = periods; }

        private async Task<(bool ok, string? error, JournalEntry? entry)> WriteAsync(JournalEntryInput i, string status)
        {
            if (!_periods.TryGetValue((i.EntryDate.Year, i.EntryDate.Month), out var period)) return (false, "no open period", null);
            var currency = await _db.JournalEntries.AsNoTracking().Where(e => e.CompanyID == i.CompanyID).OrderByDescending(e => e.ID).Select(e => e.CurrencyId).FirstAsync();
            var e = new JournalEntry
            {
                CompanyID = i.CompanyID, EntryDate = i.EntryDate, FiscalPeriodId = period, JournalType = i.JournalType, CurrencyId = currency,
                SourceType = i.SourceType, SourceId = i.SourceId, Description = i.Description, DescriptionEn = i.DescriptionEn,
                BranchId = i.BranchId, Status = "Draft",
            };
            var n = 1;
            foreach (var l in i.Lines)
                e.Lines.Add(new JournalEntryLine { LineNo = n++, AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, CostCenterId = l.CostCenterId, BranchId = l.BranchId ?? i.BranchId });
            _db.JournalEntries.Add(e);
            await _db.SaveChangesAsync();
            // posted afterwards, as the real writer does: TR_JournalEntryLines_PostedImmutable refuses a line on a posted entry
            if (status == "Posted")
            {
                e.Status = "Posted"; e.EntryNo = "T22-" + Guid.NewGuid().ToString("N")[..10]; e.PostedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
            return (true, null, e);
        }

        public Task<(bool ok, string? error, JournalEntry? entry)> CreateDraftAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Draft");
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Posted");
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostNoTxAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Posted");
        public Task<(bool ok, string? error)> PostAsync(int entryId, int? userId) => throw new InvalidOperationException("not used by item 22");
        public Task<(bool ok, string? error, int? reversalId)> ReverseAsync(int entryId, int? userId, string? reason) => throw new InvalidOperationException("not used here");
        public Task<(bool ok, string? error)> UpdateDraftAsync(int entryId, int companyId, JournalEntryInput input, int? userId) => throw new InvalidOperationException("not used by item 22");
        public Task<(bool ok, string? error)> DeleteDraftAsync(int entryId, int companyId, int? userId) => throw new InvalidOperationException("not used here");
    }

    private static async Task<List<int>> Ids(SqlConnection c, string type, int n, string extra = "")
    {
        var list = new List<int>();
        await using var cmd = new SqlCommand($@"SELECT TOP {n} a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId
            WHERE a.CompanyID = {Company} AND t.Code = N'{type}' AND a.IsPostable = 1 AND a.IsActive = 1
              AND a.RequireProject = 0 AND a.RequireCostCenter = 0 {extra} ORDER BY a.ID", c);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(r.GetInt32(0));
        return list;
    }

    /// (year, month) -> an open period of company 1, for every month of 2026.
    private static async Task<Dictionary<(int, int), int>> PeriodIdsAsync(SqlConnection c)
    {
        var map = new Dictionary<(int, int), int>();
        await using var cmd = new SqlCommand($@"SELECT p.ID, p.StartDate FROM dbo.FiscalPeriods p JOIN dbo.FiscalYears y ON y.ID = p.FiscalYearId
            WHERE y.CompanyID = {Company} AND p.Status = N'Open' AND p.StartDate >= '2026-01-01' AND p.StartDate < '2027-01-01'", c);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) map[(r.GetDateTime(1).Year, r.GetDateTime(1).Month)] = r.GetInt32(0);
        return map;
    }

    private static CrossDbContext Ctx(DbConnection conn, DbTransaction tx, int company)
    {
        var holder = new CrossBuy.BL.Platform.CompanyScopeHolder();
        holder.Set(company, null);
        var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
            .UseSqlServer(conn)
            .AddInterceptors(new AccountingAuditInterceptor(new HttpContextAccessor()))
            .Options, holder);
        db.Database.UseTransaction(tx);
        return db;
    }

    private static async Task<object?> Scalar(SqlConnection c, SqlTransaction? t, string sql)
    {
        await using var cmd = new SqlCommand(sql, c, t);
        return await cmd.ExecuteScalarAsync();
    }
}
