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

// ACCOUNTING PHASE 1 (item 18) — the ledger half of the prepaid / deferred proof, on the REAL JournalEntryService
// (SQL Server only: its number reservation). Gated by CROSSBUY_TEST_SQL. Owner policy forbids creating probe
// databases, so this is WRITTEN, NOT RUN here. Balances are asserted against journal lines and the trial-balance
// identity, never against the service's own counters.
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase1AmortizationSqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int rent, prepaid, cash, deferred, subs;
    private static readonly BusinessContext Chief = new() { CompanyId = 1, EmployeeId = 7, UserId = "phase1-amortization", Source = BusinessContextSource.Test };
    private static readonly int Y = DateTime.Today.Year;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP1A");
        try
        {
            using var db = sql.ContextFor(probe, 1);
            var kwd = new Currency { Code = "KWD", Name = "Dinar", NameEn = "Dinar", DecimalPlaces = 3 };
            var exp = new AccountType { Code = "EXP", Name = "Expense", StatementType = "IncomeStatement" };
            var rev = new AccountType { Code = "REV", Name = "Revenue", NormalBalance = "C", StatementType = "IncomeStatement" };
            var ast = new AccountType { Code = "ASSET", Name = "Asset", StatementType = "BalanceSheet" };
            var lia = new AccountType { Code = "LIAB", Name = "Liability", NormalBalance = "C", StatementType = "BalanceSheet" };
            db.AddRange(kwd, exp, rev, ast, lia); await db.SaveChangesAsync();
            db.Companies.Add(new Companies { CompanyName = "Amortization", Address = "", PhoneNumber = "", Email = "", DefaultCurrencyId = kwd.ID });
            Account A(string code, AccountType t) => new() { CompanyID = 1, Code = code, Name = code, NameEn = code, AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            var aRent = A("520120", exp); var aPre = A("1150", ast); var aCash = A("110101", ast); var aDef = A("2150", lia); var aSubs = A("4120", rev);
            var fy = FiscalCalendar.NewYear(1, Y - 1, 1);
            var fy2 = FiscalCalendar.NewYear(1, Y, 1);
            db.AddRange(aRent, aPre, aCash, aDef, aSubs, fy, fy2); await db.SaveChangesAsync();
            db.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy)); db.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy2));
            await db.SaveChangesAsync();
            rent = aRent.ID; prepaid = aPre.ID; cash = aCash.ID; deferred = aDef.ID; subs = aSubs.ID;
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
        services.AddScoped<IAmortizationService, AmortizationService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = false });
    }

    private decimal Balance(CrossDbContext db, int acc) =>
        (from l in db.JournalEntryLines join je in db.JournalEntries on l.JournalEntryId equals je.ID
         where l.AccountId == acc && je.Status == "Posted" select l.Debit - l.Credit).Sum();

    [SkippableFact]
    public async Task A_prepaid_rent_moves_from_the_asset_to_the_expense_month_by_month_and_never_twice()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var amz = s.ServiceProvider.GetRequiredService<IAmortizationService>();
        // The year's rent paid in advance: Dr prepaid / Cr cash 1,000.000 (the user's own entry).
        var (ok, err, _) = await s.ServiceProvider.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = new DateTime(Y - 1, 1, 1), Description = "rent paid ahead",
            Lines = { new() { AccountId = prepaid, Debit = 1000m }, new() { AccountId = cash, Credit = 1000m } },
        }, 7);
        Assert.True(ok, err);

        var (refusal, id) = await amz.CreateAsync(1, new AmortizationForm
        {
            Kind = AmortizationKinds.Prepaid, Name = "Rent", TotalAmount = 1000m, Months = 12, StartDate = new DateTime(Y - 1, 1, 20),
            BalanceAccountId = prepaid, PlAccountId = rent,
        }, 7);
        Assert.Null(refusal);

        var run1 = await amz.RunDueAsync(1, new DateTime(Y - 1, 3, 31), 7);    // January, February, March
        Assert.Equal(3, run1.Posted);
        var again = await amz.RunDueAsync(1, new DateTime(Y - 1, 3, 31), 7);   // the same day again: nothing new
        Assert.Equal(0, again.Posted);

        using (var db = sql.ContextFor(probe!, 1))
        {
            Assert.Equal(3 * 83.333m, Balance(db, rent));
            Assert.Equal(1000m - 3 * 83.333m, Balance(db, prepaid));
            Assert.Equal(3, await db.JournalEntries.CountAsync(e => e.SourceType == AmortizationService.SourceType && e.SourceId == id));
            var dates = await db.JournalEntries.Where(e => e.SourceType == AmortizationService.SourceType).OrderBy(e => e.EntryDate).Select(e => e.EntryDate).ToListAsync();
            Assert.Equal(new[] { new DateTime(Y - 1, 1, 31), new DateTime(Y - 1, 2, DateTime.DaysInMonth(Y - 1, 2)), new DateTime(Y - 1, 3, 31) }, dates);
            Assert.Equal(await db.JournalEntryLines.SumAsync(l => l.Debit), await db.JournalEntryLines.SumAsync(l => l.Credit));   // trial balance
        }

        var run2 = await amz.RunDueAsync(1, new DateTime(Y - 1, 12, 31), 7);   // the rest of the year
        Assert.Equal(9, run2.Posted);
        using (var db = sql.ContextFor(probe!, 1))
        {
            Assert.Equal(1000m, Balance(db, rent));       // the whole amount, the remainder in December (83.337)
            Assert.Equal(0m, Balance(db, prepaid));        // nothing left on the asset
            Assert.Equal(AmortizationStatuses.Completed, (await db.AmortizationSchedules.SingleAsync(x => x.ID == id)).Status);
        }
    }

    [SkippableFact]
    public async Task Deferred_revenue_is_released_to_revenue_and_a_stopped_schedule_keeps_the_rest_on_the_liability()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var amz = s.ServiceProvider.GetRequiredService<IAmortizationService>();
        var (ok, err, _) = await s.ServiceProvider.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = new DateTime(Y - 1, 1, 1), Description = "subscriptions collected ahead",
            Lines = { new() { AccountId = cash, Debit = 600m }, new() { AccountId = deferred, Credit = 600m } },
        }, 7);
        Assert.True(ok, err);
        var (_, id) = await amz.CreateAsync(1, new AmortizationForm
        {
            Kind = AmortizationKinds.Deferred, Name = "Subscriptions", TotalAmount = 600m, Months = 6, StartDate = new DateTime(Y - 1, 1, 1),
            BalanceAccountId = deferred, PlAccountId = subs,
        }, 7);
        Assert.Equal(2, (await amz.RunDueAsync(1, new DateTime(Y - 1, 2, 28), 7)).Posted);
        Assert.Null(await amz.CancelAsync(1, id!.Value, 7));
        Assert.Equal(0, (await amz.RunDueAsync(1, new DateTime(Y - 1, 12, 31), 7)).Posted);   // stopped: nothing more

        using var db = sql.ContextFor(probe!, 1);
        Assert.Equal(-200m, Balance(db, subs));       // revenue credited 2 x 100
        Assert.Equal(-400m, Balance(db, deferred));   // 400 still owed to customers
        Assert.Equal(4, await db.AmortizationLines.CountAsync(l => l.ScheduleId == id && l.Status == AmortizationLineStatuses.Cancelled));
    }

    [SkippableFact]
    public async Task A_schedule_refuses_accounts_of_the_wrong_kind()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var amz = s.ServiceProvider.GetRequiredService<IAmortizationService>();
        var (r1, _) = await amz.CreateAsync(1, new AmortizationForm { Kind = AmortizationKinds.Prepaid, Name = "x", TotalAmount = 10m, Months = 2, StartDate = DateTime.Today, BalanceAccountId = deferred, PlAccountId = rent }, 7);
        Assert.Equal("balanceAccountId", r1!.Field);
        var (r2, _) = await amz.CreateAsync(1, new AmortizationForm { Kind = AmortizationKinds.Deferred, Name = "x", TotalAmount = 10m, Months = 2, StartDate = DateTime.Today, BalanceAccountId = deferred, PlAccountId = rent }, 7);
        Assert.Equal("plAccountId", r2!.Field);
        var (r3, _) = await amz.CreateAsync(1, new AmortizationForm { Kind = AmortizationKinds.Prepaid, Name = "x", TotalAmount = 0.005m, Months = 12, StartDate = DateTime.Today, BalanceAccountId = prepaid, PlAccountId = rent }, 7);
        Assert.Equal("totalAmount", r3!.Field);   // too small to give every month a fils
    }
}
