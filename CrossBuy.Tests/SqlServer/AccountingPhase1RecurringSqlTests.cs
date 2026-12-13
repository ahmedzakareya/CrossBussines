using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING PHASE 1 (items 3 and 4) — the ledger half of the proof for recurring journals and automatic
// reversal, on the REAL JournalEntryService (SQL Server only: its number reservation). Gated by
// CROSSBUY_TEST_SQL. Owner policy forbids creating probe databases, so this is WRITTEN, NOT RUN here.
// Every assertion reads journal lines and the trial-balance identity, never the service's own counters.
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase1RecurringSqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int expense, accrued;
    private static readonly BusinessContext Chief = new() { CompanyId = 1, EmployeeId = 7, UserId = "phase1-chief", Source = BusinessContextSource.Test };
    private static readonly int Y = DateTime.Today.Year - 1;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP1R");
        try
        {
            using var db = sql.ContextFor(probe, 1);
            var kwd = new Currency { Code = "KWD", Name = "Dinar", NameEn = "Dinar", DecimalPlaces = 3 };
            var exp = new AccountType { Code = "EXP", Name = "Expense", StatementType = "IncomeStatement" };
            var liab = new AccountType { Code = "LIAB", Name = "Liability", NormalBalance = "C", StatementType = "BalanceSheet" };
            db.AddRange(kwd, exp, liab); await db.SaveChangesAsync();
            db.Companies.Add(new Companies { CompanyName = "Phase 1", Address = "", PhoneNumber = "", Email = "", DefaultCurrencyId = kwd.ID });
            Account A(string code, AccountType t) => new() { CompanyID = 1, Code = code, Name = code, NameEn = code, AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            var aExp = A("520101", exp); var aAcc = A("2105", liab);
            var fy = FiscalCalendar.NewYear(1, Y, 1);
            db.AddRange(aExp, aAcc, fy); await db.SaveChangesAsync();
            db.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy));
            await db.SaveChangesAsync();
            expense = aExp.ID; accrued = aAcc.ID;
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
        services.AddScoped<IRecurringJournalService, RecurringJournalService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = false });
    }

    private async Task<int> PostAccrualAsync(IServiceProvider g, DateTime date, decimal amount)
    {
        var (ok, err, e) = await g.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = date, Description = "Monthly rent accrual",
            Lines = { new() { AccountId = expense, Debit = amount }, new() { AccountId = accrued, Credit = amount } },
        }, 7);
        Assert.True(ok, err);
        return e!.ID;
    }

    private static async Task<decimal> BalanceAsync(CrossDbContext db, int account) =>
        await (from l in db.JournalEntryLines.AsNoTracking() join e in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
               where l.AccountId == account && (e.Status == "Posted" || e.Status == "Reversed")
               select l.Debit - l.Credit).SumAsync();

    private static async Task AssertTrialBalanceBalances(CrossDbContext db)
    {
        var sums = await (from l in db.JournalEntryLines.AsNoTracking() join e in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
                          where e.Status == "Posted" || e.Status == "Reversed" select new { l.Debit, l.Credit }).ToListAsync();
        Assert.Equal(sums.Sum(x => x.Debit), sums.Sum(x => x.Credit));
    }

    [SkippableFact]
    public async Task A_monthly_accrual_posts_each_month_reverses_the_previous_and_never_twice()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        int template;
        using (var s = g.CreateScope())
        {
            var source = await PostAccrualAsync(s.ServiceProvider, new DateTime(Y, 1, 31), 1250.125m);
            var (refusal, id) = await s.ServiceProvider.GetRequiredService<IRecurringJournalService>().CreateFromEntryAsync(1, source, new RecurringJournalForm
            {
                Name = "Rent accrual", Frequency = RecurringFrequencies.Monthly, DayOfMonth = 0, StartDate = new DateTime(Y, 2, 1),
                AutoPost = true, ReverseNextPeriod = true,
            }, 7);
            Assert.Null(refusal);
            template = id!.Value;
            // The hand-posted January accrual is reversed on 1 February too.
            Assert.Null(await s.ServiceProvider.GetRequiredService<IRecurringJournalService>().ScheduleReversalAsync(1, source, new DateTime(Y, 2, 1), 7));
        }

        // Run as of 15 April: February and March accruals are due (last day of month); April's is not yet.
        using (var s = g.CreateScope())
        {
            var r = await s.ServiceProvider.GetRequiredService<IRecurringJournalService>().RunDueAsync(1, new DateTime(Y, 4, 15), 7);
            Assert.Empty(r.Failures);
        }

        using (var v = sql.ContextFor(probe!, 1))
        {
            var generated = await v.JournalEntries.AsNoTracking().Where(e => e.SourceType == RecurringJournalService.SourceType && e.SourceId == template)
                .OrderBy(e => e.EntryDate).Select(e => e.EntryDate).ToListAsync();
            Assert.Equal(new[] { new DateTime(Y, 2, 28).AddDays(DateTime.IsLeapYear(Y) ? 1 : 0), new DateTime(Y, 3, 31) }, generated);
            // January (by hand) and February are reversed on 1 Feb and 1 Mar; March's reversal falls on 1 April
            // (due as of 15 April) — so three reversals, each dated the first of the month.
            var reversals = await v.JournalEntries.AsNoTracking().Where(e => e.JournalType == "Reversing").Select(e => e.EntryDate).OrderBy(d => d).ToListAsync();
            Assert.Equal(new[] { new DateTime(Y, 2, 1), new DateTime(Y, 3, 1), new DateTime(Y, 4, 1) }, reversals);
            // Ledger: three accruals posted and three reversed — nothing remains accrued.
            Assert.Equal(0m, await BalanceAsync(v, accrued));
            Assert.Equal(0m, await BalanceAsync(v, expense));
            await AssertTrialBalanceBalances(v);
        }

        // A second run of the same day writes nothing more: the run table is unique per date.
        using (var s = g.CreateScope())
        {
            var r = await s.ServiceProvider.GetRequiredService<IRecurringJournalService>().RunDueAsync(1, new DateTime(Y, 4, 15), 7);
            Assert.Equal(0, r.Posted + r.Drafts + r.Reversed);
        }
        using (var v = sql.ContextFor(probe!, 1))
            Assert.Equal(2, await v.JournalEntries.CountAsync(e => e.SourceType == RecurringJournalService.SourceType && e.SourceId == template));
    }

    [SkippableFact]
    public async Task A_document_entry_cannot_become_a_template()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var (ok, err, e) = await s.ServiceProvider.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = new DateTime(Y, 1, 10), SourceType = "SalesInvoice", SourceId = 99,
            Lines = { new() { AccountId = expense, Debit = 10m }, new() { AccountId = accrued, Credit = 10m } },
        }, 7);
        Assert.True(ok, err);
        var (refusal, id) = await s.ServiceProvider.GetRequiredService<IRecurringJournalService>().CreateFromEntryAsync(1, e!.ID,
            new RecurringJournalForm { Name = "x", StartDate = new DateTime(Y, 2, 1) }, 7);
        Assert.NotNull(refusal);
        Assert.Null(id);
    }

    // SYSTEM-GAPS accounting Phase 0 item 11: CreateAndPost saved the draft BEFORE opening its transaction, so a
    // refused post left a stray Draft. On the old code this finds one row; on the fix, none.
    [SkippableFact]
    public async Task A_refused_post_leaves_no_draft_behind()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        int needsCc;
        using (var db = sql.ContextFor(probe!, 1))
        {
            var t = await db.AccountTypes.FirstAsync(x => x.Code == "EXP");
            var a = new Account { CompanyID = 1, Code = "520199", Name = "cc", NameEn = "cc", AccountTypeId = t.ID, IsActive = true, IsPostable = true, RequireCostCenter = true };
            db.Accounts.Add(a); await db.SaveChangesAsync(); needsCc = a.ID;
        }
        using var g = Graph();
        using (var s = g.CreateScope())
        {
            var (ok, err, e) = await s.ServiceProvider.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
            {
                CompanyID = 1, EntryDate = new DateTime(Y, 1, 12), Description = "refused for a cost centre",
                Lines = { new() { AccountId = needsCc, Debit = 5m }, new() { AccountId = accrued, Credit = 5m } },
            }, 7);
            Assert.False(ok);
            Assert.Contains("requires a cost centre", err);
            Assert.Null(e);
        }
        using var v = sql.ContextFor(probe!, 1);
        Assert.Equal(0, await v.JournalEntries.CountAsync(x => x.Description == "refused for a cost centre"));
    }
}
