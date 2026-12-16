using CrossBuy.BL;
using CrossBuy.Models.Context;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING item 17 — the income statement by branch adds up to the income statement, on the developer's own local
// CrossBuyDB2 (owner policy: no new databases). READ-ONLY: it opens no transaction and writes nothing. Gated by
// CROSSBUY_TEST_LOCAL_DB2; refuses any server that is not this computer and any other database name.
[Collection(LocalDb2Collection.Name)]
public sealed class AccountingBranchPnlLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";

    [SkippableTheory]
    [InlineData("2000-01-01")]   // the whole ledger
    [InlineData("year-start")]   // this calendar year
    public async Task On_local_DB2_every_account_across_the_branches_equals_the_income_statement(string fromText)
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using (var c1 = new SqlCommand("SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256)), DB_NAME()", conn))
        await using (var r = await c1.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync());
            Assert.StartsWith(Environment.MachineName, r.GetString(0), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("CrossBuyDB2", r.GetString(1));
        }

        var to = DateTime.Today;
        var from = fromText == "year-start" ? new DateTime(to.Year, 1, 1) : DateTime.Parse(fromText);
        const int company = 1;
        var holder = new CrossBuy.BL.Platform.CompanyScopeHolder();
        holder.Set(company, null);
        await using var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>().UseSqlServer(conn).Options, holder);

        var statement = await new FinancialStatementService(db).IncomeStatementAsync(company, from, to);   // 2 decimals, no rounding service
        var byBranch = await BranchPnl.LoadAsync(db, company, from, to, 2);

        var expected = statement.Revenue.Lines.Concat(statement.Expenses.Lines).ToDictionary(l => l.AccountId, l => l.Amount);
        var actual = byBranch.Revenue.Concat(byBranch.Expenses).Where(r => r.Total != 0).ToDictionary(r => r.AccountId, r => r.Total);
        Assert.Equal(expected.OrderBy(k => k.Key), actual.OrderBy(k => k.Key));
        Assert.Equal(statement.NetProfit, byBranch.NetTotal);
        // every column adds into the total: no line is counted in two branches or in none
        Assert.Equal(byBranch.NetTotal, byBranch.Columns.Sum(c => byBranch.NetOf(c.BranchId)));
    }
}
