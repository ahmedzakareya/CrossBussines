using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING PHASE 0 — the ledger half of the proof, on the REAL JournalEntryService (its number
// reservation is SQL Server only, so it cannot run on SQLite). Gated by CROSSBUY_TEST_SQL like every
// probe test. Owner policy forbids creating probe databases, so these are WRITTEN, NOT RUN in this
// session; they are the acceptance to run once that policy allows it.
//
// Every test asserts journal lines and the trial-balance identity (debits = credits), never a counter.
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase0SqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int cash, revenue, retained, outputVat, lastYear, thisYear;
    private static readonly BusinessContext Chief = new() { CompanyId = 1, EmployeeId = 7, UserId = "phase0-chief", Source = BusinessContextSource.Test };
    private static readonly int Y = DateTime.Today.Year - 1;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP0");
        try
        {
            using var db = sql.ContextFor(probe, 1);
            var kwd = new Currency { Code = "KWD", Name = "Dinar", NameEn = "Dinar", DecimalPlaces = 3 };
            var asset = new AccountType { Code = "ASSET", Name = "Asset", StatementType = "BalanceSheet" };
            var liab = new AccountType { Code = "LIAB", Name = "Liability", NormalBalance = "C", StatementType = "BalanceSheet" };
            var eq = new AccountType { Code = "EQUITY", Name = "Equity", NormalBalance = "C", StatementType = "BalanceSheet" };
            var rev = new AccountType { Code = "REV", Name = "Revenue", NormalBalance = "C", StatementType = "IncomeStatement" };
            db.AddRange(kwd, asset, liab, eq, rev); await db.SaveChangesAsync();
            db.Companies.Add(new Companies { CompanyName = "Phase 0", Address = "", PhoneNumber = "", Email = "", DefaultCurrencyId = kwd.ID });
            Account A(string code, AccountType t) => new() { CompanyID = 1, Code = code, Name = code, NameEn = code, AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            var aCash = A("110101", asset); var aRev = A("4101", rev); var aRet = A("3201", eq); var aVat = A(TaxService.OutputVatCode, liab);
            var last = new FiscalYear { CompanyID = 1, Name = Y.ToString(), StartDate = new DateTime(Y, 1, 1), EndDate = new DateTime(Y, 12, 31), Status = "Open" };
            var now = new FiscalYear { CompanyID = 1, Name = (Y + 1).ToString(), StartDate = new DateTime(Y + 1, 1, 1), EndDate = new DateTime(Y + 1, 12, 31), Status = "Open" };
            db.AddRange(aCash, aRev, aRet, aVat, last, now); await db.SaveChangesAsync();
            foreach (var y in new[] { last, now })
                db.FiscalPeriods.Add(new FiscalPeriod { FiscalYearId = y.ID, PeriodNo = 1, StartDate = y.StartDate, EndDate = y.EndDate, Status = "Open" });
            await db.SaveChangesAsync();
            cash = aCash.ID; revenue = aRev.ID; retained = aRet.ID; outputVat = aVat.ID; lastYear = last.ID; thisYear = now.ID;
        }
        catch (Exception original)
        { try { await DisposeAsync(); probe = null; } catch (Exception cleanup) { throw new AggregateException(original, cleanup); } throw; }
    }

    public async Task DisposeAsync() { if (probe != null) await sql.DropProbeDatabaseAsync(probe); }

    private ServiceProvider Graph()
    {
        var services = new ServiceCollection(); services.AddLogging(); services.AddLocalization();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddScoped(_ => sql.ContextFor(probe!, 1));
        services.AddScoped<ICurrencyService, CurrencyService>(); services.AddScoped<ICurrencyRounding, CurrencyRounding>();
        services.AddScoped<IFiscalPeriodService, FiscalPeriodService>(); services.AddScoped<IJournalEntryService, JournalEntryService>();
        services.AddScoped<IEntityRegistry, EntityRegistry>(); services.AddScoped<IBusinessEventService, BusinessEventService>();
        services.AddScoped<IBusinessContextAccessor>(_ => new StubContextAccessor(Chief));
        services.AddScoped<IAccountingPeriodControlService, FlipPeriods>();
        services.AddScoped<IClosingService, ClosingService>();
        services.AddScoped<ITaxService>(p => new TaxService(p.GetRequiredService<CrossDbContext>(), p.GetRequiredService<IJournalEntryService>(), p.GetRequiredService<ICurrencyRounding>()));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = false });
    }

    private async Task Sale(IServiceProvider g, DateTime date, decimal net, decimal vat = 0)
    {
        var lines = new List<JournalLineInput> { new() { AccountId = cash, Debit = net + vat }, new() { AccountId = revenue, Credit = net } };
        if (vat != 0) lines.Add(new() { AccountId = outputVat, Credit = vat });
        var r = await g.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput { CompanyID = 1, EntryDate = date, Description = "Phase 0 sale", Lines = lines }, 7);
        Assert.True(r.ok, r.error);
    }

    private static async Task<decimal> Balance(CrossDbContext db, int account, DateTime upTo) =>
        await (from l in db.JournalEntryLines.AsNoTracking() join e in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
               where l.AccountId == account && e.EntryDate <= upTo && (e.Status == "Posted" || e.Status == "Reversed")
               select l.Debit - l.Credit).SumAsync();

    private static async Task AssertTrialBalanceBalances(CrossDbContext db)
    {
        var sums = await (from l in db.JournalEntryLines.AsNoTracking() join e in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
                          where e.Status == "Posted" || e.Status == "Reversed" select new { l.Debit, l.Credit }).ToListAsync();
        Assert.Equal(sums.Sum(x => x.Debit), sums.Sum(x => x.Credit));
    }

    // Bug 1/2: reopening reversed the closing entry dated TODAY, i.e. in the next year. Last year's revenue
    // stayed at zero and this year's P&L absorbed last year's profit.
    [SkippableFact]
    public async Task Reopening_a_year_restores_its_PnL_inside_that_year()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        await Sale(g, new DateTime(Y, 6, 15), 100.125m);
        var closing = g.GetRequiredService<IClosingService>();
        var close = await closing.CloseYearAsync(Chief, lastYear); Assert.True(close.ok, close.error);

        using (var v = sql.ContextFor(probe!, 1))
        {
            Assert.Equal(0m, await Balance(v, revenue, new DateTime(Y, 12, 31)));
            Assert.Equal(-100.125m, await Balance(v, retained, new DateTime(Y, 12, 31)));
            var row = await v.YearEndClosings.AsNoTracking().SingleAsync();
            Assert.Equal(7, row.ClosedBy);
            Assert.Equal("Closed", (await v.FiscalYears.AsNoTracking().SingleAsync(y => y.ID == lastYear)).Status);
            await AssertTrialBalanceBalances(v);
        }

        var closingId = (await sql.ContextFor(probe!, 1).YearEndClosings.AsNoTracking().SingleAsync()).ID;
        Assert.False((await closing.ReopenYearAsync(Chief, closingId, " ")).ok);   // a reason is required
        var reopen = await closing.ReopenYearAsync(Chief, closingId, "Late supplier invoice"); Assert.True(reopen.ok, reopen.error);

        using var verify = sql.ContextFor(probe!, 1);
        var closed = await verify.JournalEntries.AsNoTracking().SingleAsync(e => e.SourceType == "YearClose");
        var reversal = await verify.JournalEntries.AsNoTracking().SingleAsync(e => e.ID == closed.ReversedByEntryId);
        Assert.Equal(new DateTime(Y, 12, 31), reversal.EntryDate);                     // inside the reopened year
        Assert.Equal(-100.125m, await Balance(verify, revenue, new DateTime(Y, 12, 31)));
        Assert.Equal(0m, await Balance(verify, retained, new DateTime(Y, 12, 31)));
        Assert.Equal(0m, await Balance(verify, revenue, new DateTime(Y + 1, 12, 31)) - await Balance(verify, revenue, new DateTime(Y, 12, 31)));
        var c = await verify.YearEndClosings.AsNoTracking().SingleAsync();
        Assert.Equal("Reopened", c.Status); Assert.Equal(7, c.ReopenedBy); Assert.Equal("Late supplier invoice", c.ReopenReason);
        await AssertTrialBalanceBalances(verify);
    }

    // Bug 7: once a VAT return is filed, a VAT entry dated inside its period changed the figures the
    // authority already has. Now posting is refused; a second overlapping return is refused too.
    [SkippableFact]
    public async Task A_filed_vat_period_is_locked_and_cannot_be_filed_twice()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        var start = new DateTime(Y + 1, 1, 1); var end = new DateTime(Y + 1, 3, 31);
        await Sale(g, new DateTime(Y + 1, 2, 10), 200m, 10m);
        var tax = g.GetRequiredService<ITaxService>();
        var filed = await tax.FileVatReturnAsync(1, start, end, null); Assert.True(filed.ok, filed.error);
        Assert.Equal(10m, filed.ret!.OutputVat);

        var late = await g.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = new DateTime(Y + 1, 3, 1), Description = "Late VAT sale",
            Lines = new() { new() { AccountId = cash, Debit = 21m }, new() { AccountId = revenue, Credit = 20m }, new() { AccountId = outputVat, Credit = 1m } },
        }, 7);
        Assert.False(late.ok);
        Assert.Contains("has been filed", late.error);

        Assert.False((await tax.FileVatReturnAsync(1, new DateTime(Y + 1, 3, 1), new DateTime(Y + 1, 5, 31), null)).ok);

        using var v = sql.ContextFor(probe!, 1);
        Assert.Equal(-10m, await Balance(v, outputVat, end));   // unchanged: the late entry never posted
        await AssertTrialBalanceBalances(v);
    }

    // Bug 9: a posted line could be edited or deleted in SQL. accounting_phase0_controls.sql adds the
    // triggers; amounts and accounts on a posted entry are refused, a description is not.
    [SkippableFact]
    public async Task Posted_lines_are_immutable_in_the_database()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        await Sale(g, new DateTime(Y + 1, 4, 2), 50m);
        using var db = sql.ContextFor(probe!, 1);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy.sln"))) root = root.Parent;
        var script = await File.ReadAllTextAsync(Path.Combine(root!.FullName, "CrossBuy", "deploy", "sql", "accounting_phase0_controls.sql"));
        for (var run = 0; run < 2; run++)   // idempotent
            foreach (var batch in Regex.Split(script, @"(?im)^\s*GO\s*\r?$")) if (!string.IsNullOrWhiteSpace(batch)) await db.Database.ExecuteSqlRawAsync(batch);

        var line = await db.JournalEntryLines.AsNoTracking().FirstAsync(l => l.AccountId == revenue);
        var edit = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.JournalEntryLines SET Credit = 1 WHERE ID = {line.ID}"));
        Assert.Equal(51702, edit.Number);
        var delete = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.JournalEntryLines WHERE ID = {line.ID}"));
        Assert.Equal(51701, delete.Number);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.JournalEntryLines SET Description = N'corrected wording' WHERE ID = {line.ID}");
        Assert.Equal(-50m, await Balance(db, revenue, new DateTime(Y + 1, 12, 31)));
        await AssertTrialBalanceBalances(db);
    }

    // The period-control service has its own tests; here it only has to move the periods so the year
    // close/reopen reaches the ledger. It writes the same column the real one does.
    private sealed class FlipPeriods(CrossDbContext db) : IAccountingPeriodControlService
    {
        public Task<IReadOnlyList<PeriodControlRow>> ListAsync(BusinessContext context, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PeriodReadiness> ReadinessAsync(BusinessContext context, int fiscalPeriodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(bool ok, string? error)> SoftCloseAsync(BusinessContext context, int fiscalPeriodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(bool ok, string? error)> CloseAsync(BusinessContext context, int fiscalPeriodId, bool overrideWarnings = false, CancellationToken ct = default) => Set(fiscalPeriodId, "Closed");
        public Task<(bool ok, string? error)> ReopenAsync(BusinessContext context, int fiscalPeriodId, string reason, CancellationToken ct = default) => Set(fiscalPeriodId, "Open");
        public Task<(bool ok, DateTime postingDate, string? error)> ResolveCompensatingPostingDateAsync(BusinessContext context, DateTime requested, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountingPeriodAudit>> HistoryAsync(BusinessContext context, int fiscalPeriodId, CancellationToken ct = default) => throw new NotSupportedException();
        private async Task<(bool, string?)> Set(int id, string status)
        { var p = await db.FiscalPeriods.SingleAsync(x => x.ID == id); p.Status = status; await db.SaveChangesAsync(); return (true, null); }
    }
}
