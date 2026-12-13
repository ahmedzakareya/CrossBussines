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

// ACCOUNTING PHASE 1 (item 11) — the ledger half of the petty-cash proof, on the REAL JournalEntryService (SQL Server
// only: its number reservation). Gated by CROSSBUY_TEST_SQL. Owner policy forbids creating probe databases, so this is
// WRITTEN, NOT RUN here. Balances are asserted against journal lines and the trial-balance identity, never against the
// service's own counters.
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase1PettyCashSqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int fundAcc, bank, fuel, stationery, custodian;
    private static readonly BusinessContext Chief = new() { CompanyId = 1, EmployeeId = 7, UserId = "phase1-pettycash", Source = BusinessContextSource.Test };
    private static readonly int Y = DateTime.Today.Year;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP1P");
        try
        {
            using var db = sql.ContextFor(probe, 1);
            var kwd = new Currency { Code = "KWD", Name = "Dinar", NameEn = "Dinar", DecimalPlaces = 3 };
            var exp = new AccountType { Code = "EXP", Name = "Expense", StatementType = "IncomeStatement" };
            var ast = new AccountType { Code = "ASSET", Name = "Asset", StatementType = "BalanceSheet" };
            db.AddRange(kwd, exp, ast); await db.SaveChangesAsync();
            db.Companies.Add(new Companies { CompanyName = "Petty cash", Address = "", PhoneNumber = "", Email = "", DefaultCurrencyId = kwd.ID });
            Account A(string code, AccountType t) => new() { CompanyID = 1, Code = code, Name = code, NameEn = code, AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            var aFund = A("1104", ast); var aBank = A("110102", ast); var aFuel = A("520130", exp); var aSta = A("520140", exp);
            var fy = FiscalCalendar.NewYear(1, Y, 1);
            db.AddRange(aFund, aBank, aFuel, aSta, fy); await db.SaveChangesAsync();
            db.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy));
            db.BankAccounts.Add(new BankAccount { CompanyID = 1, BankName = "Bank", GlAccountId = aBank.ID, IsActive = true });
            var emp = new Employee { EmpCompanyID = 1, IsActive = true, UserId = "pc-custodian", FullName = "ZZ custodian", FirstName = "ZZ", LastName = "custodian" };
            db.Employee.Add(emp);
            await db.SaveChangesAsync();
            fundAcc = aFund.ID; bank = aBank.ID; fuel = aFuel.ID; stationery = aSta.ID; custodian = emp.ID;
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
        services.AddScoped<IPettyCashService, PettyCashService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = false });
    }

    private static decimal Balance(CrossDbContext db, int acc) =>
        (from l in db.JournalEntryLines join je in db.JournalEntries on l.JournalEntryId equals je.ID
         where l.AccountId == acc && (je.Status == "Posted" || je.Status == "Reversed") select l.Debit - l.Credit).Sum();

    [SkippableFact]
    public async Task Top_up_claim_and_return_move_the_ledger_and_the_fund_closes_at_zero()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var pc = s.ServiceProvider.GetRequiredService<IPettyCashService>();
        var day = new DateTime(Y, 1, 10);

        var (r0, id) = await pc.CreateFundAsync(1, new PettyCashFundForm { Name = "Driver fund", CustodianEmployeeId = custodian, AccountId = fundAcc, FloatLimit = 300m }, 7);
        Assert.Null(r0);
        var fund = id!.Value;

        // Past the float: refused, nothing posted.
        var over = await pc.TopUpAsync(1, new PettyCashCashForm { FundId = fund, Amount = 300.001m, CashAccountId = bank, Date = day }, 7);
        Assert.Equal("amount", over!.Field);
        Assert.Null(await pc.TopUpAsync(1, new PettyCashCashForm { FundId = fund, Amount = 300m, CashAccountId = bank, Date = day }, 7));

        // A claim bigger than the cash held is refused; a fitting one waits for review and moves nothing yet.
        var (big, _) = await pc.SubmitClaimAsync(1, new PettyCashClaimForm { FundId = fund, Date = day, Lines = { new() { AccountId = fuel, Amount = 300.5m } } }, 7);
        Assert.Equal("lines", big!.Field);
        var (r1, claim) = await pc.SubmitClaimAsync(1, new PettyCashClaimForm
        {
            FundId = fund, Date = day,
            Lines = { new() { AccountId = fuel, Amount = 120.250m, ReceiptNo = "F-1" }, new() { AccountId = stationery, Amount = 30m } },
        }, 7);
        Assert.Null(r1);
        using (var db = sql.ContextFor(probe!, 1)) Assert.Equal(300m, Balance(db, fundAcc));

        Assert.Null(await pc.ApproveClaimAsync(1, claim!.Value, 7));
        Assert.NotNull(await pc.ApproveClaimAsync(1, claim.Value, 7));   // never twice

        using (var db = sql.ContextFor(probe!, 1))
        {
            Assert.Equal(149.750m, Balance(db, fundAcc));
            Assert.Equal(120.250m, Balance(db, fuel));
            Assert.Equal(30m, Balance(db, stationery));
            Assert.Equal(-300m, Balance(db, bank));
        }

        // Closing with cash still held is refused; return it, then close.
        Assert.NotNull(await pc.CloseFundAsync(1, fund, 7));
        Assert.Null(await pc.ReturnAsync(1, new PettyCashCashForm { FundId = fund, Amount = 149.750m, CashAccountId = bank, Date = day }, 7));
        Assert.Null(await pc.CloseFundAsync(1, fund, 7));

        using (var db = sql.ContextFor(probe!, 1))
        {
            Assert.Equal(0m, Balance(db, fundAcc));
            Assert.Equal(-150.250m, Balance(db, bank));
            Assert.Equal(PettyCashFundStatuses.Closed, (await db.PettyCashFunds.SingleAsync(f => f.ID == fund)).Status);
            Assert.Equal(3, await db.JournalEntries.CountAsync(e => e.SourceType == PettyCashService.SourceType && e.SourceId == fund));
            Assert.Equal(await db.JournalEntryLines.SumAsync(l => l.Debit), await db.JournalEntryLines.SumAsync(l => l.Credit));   // trial balance
        }
    }

    [SkippableFact]
    public async Task A_fund_refuses_a_bank_account_and_a_rejected_claim_posts_nothing()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        using var g = Graph();
        using var s = g.CreateScope();
        var pc = s.ServiceProvider.GetRequiredService<IPettyCashService>();
        var (onBank, _) = await pc.CreateFundAsync(1, new PettyCashFundForm { Name = "x", CustodianEmployeeId = custodian, AccountId = bank, FloatLimit = 100m }, 7);
        Assert.Equal("accountId", onBank!.Field);

        var (_, id) = await pc.CreateFundAsync(1, new PettyCashFundForm { Name = "Office", CustodianEmployeeId = custodian, AccountId = fundAcc, FloatLimit = 100m }, 7);
        Assert.Null(await pc.TopUpAsync(1, new PettyCashCashForm { FundId = id!.Value, Amount = 100m, CashAccountId = bank, Date = new DateTime(Y, 2, 1) }, 7));
        var (_, claim) = await pc.SubmitClaimAsync(1, new PettyCashClaimForm { FundId = id.Value, Date = new DateTime(Y, 2, 2), Lines = { new() { AccountId = fuel, Amount = 40m } } }, 7);
        Assert.Equal("reason", (await pc.RejectClaimAsync(1, claim!.Value, " ", 7))!.Field);
        Assert.Null(await pc.RejectClaimAsync(1, claim.Value, "No receipt", 7));
        Assert.NotNull(await pc.ApproveClaimAsync(1, claim.Value, 7));   // a rejected claim cannot be approved

        using var db = sql.ContextFor(probe!, 1);
        Assert.Equal(100m, Balance(db, fundAcc));
        Assert.Equal(0m, Balance(db, fuel));
    }
}
