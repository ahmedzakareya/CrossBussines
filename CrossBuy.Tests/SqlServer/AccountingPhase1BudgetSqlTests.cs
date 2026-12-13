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

// ACCOUNTING PHASE 1 (item 7) — the ledger half of the GL budget proof, on the REAL JournalEntryService (SQL Server
// only: its number reservation). Gated by CROSSBUY_TEST_SQL. Owner policy forbids creating probe databases, so this
// is WRITTEN, NOT RUN here. Actuals are asserted against journal lines, never against the service's own totals.
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase1BudgetSqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int expense, revenue, cash, yearId;
    private static readonly BusinessContext Chief = new() { CompanyId = 1, EmployeeId = 7, UserId = "phase1-budget", Source = BusinessContextSource.Test };
    private static readonly int Y = DateTime.Today.Year - 1;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP1B");
        try
        {
            using var db = sql.ContextFor(probe, 1);
            var kwd = new Currency { Code = "KWD", Name = "Dinar", NameEn = "Dinar", DecimalPlaces = 3 };
            var exp = new AccountType { Code = "EXP", Name = "Expense", StatementType = "IncomeStatement" };
            var rev = new AccountType { Code = "REV", Name = "Revenue", NormalBalance = "C", StatementType = "IncomeStatement" };
            var ast = new AccountType { Code = "ASSET", Name = "Asset", StatementType = "BalanceSheet" };
            db.AddRange(kwd, exp, rev, ast); await db.SaveChangesAsync();
            db.Companies.Add(new Companies { CompanyName = "Budget", Address = "", PhoneNumber = "", Email = "", DefaultCurrencyId = kwd.ID });
            Account A(string code, AccountType t) => new() { CompanyID = 1, Code = code, Name = code, NameEn = code, AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            var aExp = A("520101", exp); var aRev = A("4101", rev); var aCash = A("110101", ast);
            var fy = FiscalCalendar.NewYear(1, Y, 1);
            db.AddRange(aExp, aRev, aCash, fy); await db.SaveChangesAsync();
            db.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy));
            await db.SaveChangesAsync();
            expense = aExp.ID; revenue = aRev.ID; cash = aCash.ID; yearId = fy.ID;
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
        services.AddScoped<IGlBudgetService, GlBudgetService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = false });
    }

    private async Task PostAsync(IServiceProvider g, DateTime date, int debit, int credit, decimal amount)
    {
        var (ok, err, _) = await g.GetRequiredService<IJournalEntryService>().CreateAndPostAsync(new JournalEntryInput
        {
            CompanyID = 1, EntryDate = date, Description = "budget probe",
            Lines = { new() { AccountId = debit, Debit = amount }, new() { AccountId = credit, Credit = amount } },
        }, 7);
        Assert.True(ok, err);
    }

    [SkippableFact]
    public async Task Budget_vs_actual_reads_the_ledger_signed_per_normal_side()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var bud = s.ServiceProvider.GetRequiredService<IGlBudgetService>();
        var (r1, id) = await bud.CreateAsync(1, yearId, "Plan", null, true, 7);
        Assert.Null(r1);
        Assert.Null(await bud.SaveLineAsync(1, id!.Value, new GlBudgetLineForm { AccountId = expense, Annual = 1200m }, 7));   // 100 a month
        Assert.Null(await bud.SaveLineAsync(1, id.Value, new GlBudgetLineForm { AccountId = revenue, Annual = 2400m }, 7));   // 200 a month
        Assert.Null(await bud.ApproveAsync(1, id.Value, 7));

        await PostAsync(s.ServiceProvider, new DateTime(Y, 1, 10), expense, cash, 130.500m);   // over the 100 of January
        await PostAsync(s.ServiceProvider, new DateTime(Y, 2, 10), cash, revenue, 150.250m);   // revenue is credit-normal
        await PostAsync(s.ServiceProvider, new DateTime(Y, 3, 10), expense, cash, 20m);        // March: outside "through February"

        var rep = (await bud.VarianceAsync(1, id.Value, 2, null))!;
        var e = rep.Rows.Single(x => x.AccountId == expense);
        var v = rep.Rows.Single(x => x.AccountId == revenue);
        using var db = sql.ContextFor(probe!, 1);
        decimal Ledger(int acc, bool creditNormal) => (from l in db.JournalEntryLines join je in db.JournalEntries on l.JournalEntryId equals je.ID
                                                       where l.AccountId == acc && je.Status == "Posted" && je.EntryDate <= new DateTime(Y, 2, 28)
                                                       select creditNormal ? l.Credit - l.Debit : l.Debit - l.Credit).Sum();
        Assert.Equal(Ledger(expense, false), e.ActualToDate);
        Assert.Equal(130.500m, e.ActualToDate);
        Assert.Equal(200m, e.BudgetToDate);
        Assert.Equal(150.250m, v.ActualToDate);
        Assert.Equal(Ledger(revenue, true), v.ActualToDate);
        Assert.True(v.Unfavourable);          // 150.250 of a 400 revenue budget to date
        Assert.False(e.Unfavourable);         // 130.500 of a 200 expense budget to date
    }

    [SkippableFact]
    public async Task Approving_a_new_version_leaves_exactly_one_active_budget()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var bud = s.ServiceProvider.GetRequiredService<IGlBudgetService>();
        var (_, v1) = await bud.CreateAsync(1, yearId, "Plan", null, true, 7);
        Assert.Null(await bud.SaveLineAsync(1, v1!.Value, new GlBudgetLineForm { AccountId = expense, Annual = 120m }, 7));
        Assert.Null(await bud.ApproveAsync(1, v1.Value, 7));
        var (_, v2) = await bud.NewVersionAsync(1, v1.Value, 7);
        Assert.NotNull(await bud.SaveLineAsync(1, v1.Value, new GlBudgetLineForm { AccountId = revenue, Annual = 1m }, 7));   // approved = read-only
        Assert.Null(await bud.ApproveAsync(1, v2!.Value, 7));

        using var db = sql.ContextFor(probe!, 1);
        var active = await db.GlBudgets.Where(b => b.FiscalYearId == yearId && b.IsActive).Select(b => b.ID).ToListAsync();
        Assert.Equal(new[] { v2.Value }, active);
        Assert.Equal(GlBudgetStatuses.Approved, (await db.GlBudgets.SingleAsync(b => b.ID == v1.Value)).Status);   // the old one stays on record
        Assert.Equal(120m, (await db.GlBudgetLines.Where(l => l.GlBudgetId == v2.Value).ToListAsync()).Sum(l => l.Total));   // copied with its lines
    }
}
