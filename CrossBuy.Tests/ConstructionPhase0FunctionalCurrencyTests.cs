using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Admin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

// ==========================================================================================
// GAPS §12 PHASE 0.5 (2026-12-17): A CONSTRUCTION POST IS IN THE COMPANY'S FUNCTIONAL CURRENCY.
// Five posts (customer advance, retention release, subcontract retention release, equipment
// depreciation, project labour) took `Currencies.Select(c => c.ID).FirstOrDefaultAsync()` - the first
// currency in the table, whatever company it belonged to. They now ask CurrencyService, the one place the
// rule lives (branch, then the company's default currency, then the house fallback).
// ==========================================================================================
public sealed class ConstructionPhase0FunctionalCurrencyTests
{
    private const int Foreign = 1, Kwd = 2;

    // The FIRST currency in the table is not the company's. That is exactly the case the old code got wrong.
    private static async Task SeedCurrenciesAsync(ConstructionTestFixture f)
    {
        f.Db.Add(new Currency { ID = Foreign, Code = "USD", Name = "USD", NameEn = "USD" });
        f.Db.Add(new Currency { ID = Kwd, Code = "KWD", Name = "KWD", NameEn = "KWD", DecimalPlaces = 3 });
        f.Db.Companies.Add(new Companies { CompanyID = 1, CompanyName = "Test", Address = "", PhoneNumber = "", Email = "",
            DefaultCurrencyId = Kwd });
        await f.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_resolver_returns_the_companys_currency_not_the_first_in_the_table()
    {
        using var f = new ConstructionTestFixture();
        await SeedCurrenciesAsync(f);

        Assert.Equal(Kwd, await CurrencyService.FunctionalCurrencyIdAsync(f.Db, 1));
        Assert.Equal(Kwd, await new CurrencyService(f.Db).GetFunctionalCurrencyIdAsync(1, null));   // same rule, one copy
    }

    [Fact]
    public async Task A_customer_advance_is_posted_in_the_companys_currency()
    {
        using var f = new ConstructionTestFixture();
        await SeedCurrenciesAsync(f);
        var project = await f.SeedProjectAsync();
        f.Db.Accounts.AddRange(
            new Account { ID = 501, CompanyID = 1, Code = "1101", Name = "cash", IsPostable = true, IsActive = true },
            new Account { ID = 502, CompanyID = 1, Code = ContractService.AdvanceAccountCode, Name = "adv", IsPostable = true, IsActive = true });
        await f.Db.SaveChangesAsync();
        var je = new CapturingJournal();

        var (ok, err, _) = await new ContractService(f.Db, je).ReceiveAdvanceAsync(1, project.ID, 1_000m, 501, DateTime.Today, 7);

        Assert.True(ok, err);
        Assert.Equal(Kwd, je.Posted!.CurrencyId);
    }

    // The five sites are pinned at the source as well, so a sixth copy of the old line fails here.
    [Fact]
    public void No_business_service_takes_the_first_currency_in_the_table()
    {
        var bl = Path.Combine(Root(), "CrossBuy", "BL");
        var offenders = Directory.EnumerateFiles(bl, "*.cs", SearchOption.AllDirectories)
            .Where(p => File.ReadAllText(p).Contains("Currencies.Select(c => c.ID).FirstOrDefaultAsync()", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.Empty(offenders);
    }

    private sealed class CapturingJournal : IJournalEntryService
    {
        public JournalEntryInput? Posted { get; private set; }
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(JournalEntryInput input, int? userId)
        {
            Posted = input;
            return Task.FromResult<(bool, string?, JournalEntry?)>((true, null, new JournalEntry { ID = 1 }));
        }
        private static Exception No([System.Runtime.CompilerServices.CallerMemberName] string m = "")
            => new NotImplementedException($"Not expected: IJournalEntryService.{m}.");
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateDraftAsync(JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error)> PostAsync(int entryId, int? userId) => throw No();
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostNoTxAsync(JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error, int? reversalId)> ReverseAsync(int entryId, int? userId, string? reason) => throw No();
        public Task<(bool ok, string? error)> UpdateDraftAsync(int entryId, int companyId, JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error)> DeleteDraftAsync(int entryId, int companyId, int? userId) => throw No();
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
