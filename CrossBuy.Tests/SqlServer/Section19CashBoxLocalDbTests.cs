using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §19 PHASE 1 — the REAL RepCashHandoverService on the developer's own local CrossBuyDB2, over ONE connection inside
// an outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section19CashBoxLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private static async Task<SqlConnection> OpenCheckedAsync(string cs)
    {
        var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        return conn;
    }

    [SkippableFact]
    public async Task On_local_DB2_a_box_with_cash_keeps_its_custodian_and_the_list_shows_the_ledger_balance()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var emps = await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == Company && e.IsActive).OrderByDescending(e => e.ID).Select(e => e.ID).Take(2).ToListAsync();
            Assert.Equal(2, emps.Count);
            // an account that holds money, and one no entry has ever touched
            var funded = (int)(await LocalDb2.Scalar(conn, tx, $@"SELECT TOP 1 l.AccountId FROM dbo.JournalEntryLines l JOIN dbo.JournalEntries e ON e.ID = l.JournalEntryId
                WHERE e.CompanyID = {Company} AND e.Status IN ('Posted','Reversed') GROUP BY l.AccountId HAVING SUM(l.Debit - l.Credit) > 0 ORDER BY l.AccountId"))!;
            var empty = (int)(await LocalDb2.Scalar(conn, tx, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a WHERE a.CompanyID = {Company}
                AND NOT EXISTS (SELECT 1 FROM dbo.JournalEntryLines l WHERE l.AccountId = a.ID) ORDER BY a.ID"))!;
            var full = new CashBox { CompanyID = Company, Name = "s19-test full", GlAccountId = funded, CustodianEmployeeId = emps[0], IsActive = true, CreatedAt = DateTime.UtcNow };
            var bare = new CashBox { CompanyID = Company, Name = "s19-test empty", GlAccountId = empty, CustodianEmployeeId = emps[0], IsActive = true, CreatedAt = DateTime.UtcNow };
            db.CashBoxes.AddRange(full, bare);
            await db.SaveChangesAsync();
            var svc = new RepCashHandoverService(db);
            var balance = await svc.BalanceAsync(Company, funded);
            Assert.True(balance > 0);

            // the list reads the ledger
            var (rows, _) = await svc.ListAsync(Company, "s19-test full", 1, 20, DateTime.Today);
            Assert.Equal(balance, Assert.Single(rows).Balance);

            // a box with cash does not change hands; an empty one does; a stranger is refused
            Assert.Equal(RepCashHandoverService.CustodianBoxNotEmpty, (await svc.SetCustodianAsync(Company, full.ID, emps[1]))?.Message);
            Assert.Null(await svc.SetCustodianAsync(Company, bare.ID, emps[1]));
            Assert.Equal(emps[1], (await db.CashBoxes.AsNoTracking().SingleAsync(b => b.ID == bare.ID)).CustodianEmployeeId);
            Assert.Equal(RepCashHandoverService.CustodianNotEmployee, (await svc.SetCustodianAsync(Company, bare.ID, -5))?.Message);

            // receiving more than the box holds, or into a custody box, is refused before anything is posted
            Assert.Equal("amount", (await svc.ReceiveAsync(null!, Company, full.ID, balance + 1m, null, null, null, DateTime.Today))?.Field);
            Assert.Equal("toAccountId", (await svc.ReceiveAsync(null!, Company, full.ID, 1m, empty, null, null, DateTime.Today))?.Field);
        }
        finally { await tx.RollbackAsync(); }
    }
}
