using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §12 0.8: the project accounts come from the account map. On the developer's own local CrossBuyDB2, over ONE
// connection inside an outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other
// machine or database. The REAL ContractService and AccountMap run; the journal writer is the shared stand-in (LedgerRows).
[Collection(LocalDb2Collection.Name)]
public sealed class ProjectAccountMapLocalDbTests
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

    private static async Task MapAsync(SqlConnection conn, SqlTransaction tx, AccountRole role, int accountId)
    {
        await using var cmd = new SqlCommand(
            $"UPDATE dbo.PostingRules SET DebitAccountId = {accountId} WHERE CompanyID = {Company} AND SourceType = N'AccountMap' AND ComponentCode = N'{role}'; " +
            $"IF @@ROWCOUNT = 0 INSERT dbo.PostingRules (CompanyID, SourceType, ComponentCode, DebitAccountId, CreatedAt) VALUES ({Company}, N'AccountMap', N'{role}', {accountId}, SYSUTCDATETIME());",
            conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    // "Default": no mapping, the advance credits 2104 as before. "Mapped": the company mapped the role to another liability
    // account, and the advance credits that one. "Broken": the mapped account was deactivated, and the post refuses naming
    // the role instead of falling back to 2104.
    [SkippableTheory]
    [InlineData("Default")]
    [InlineData("Mapped")]
    [InlineData("Broken")]
    public async Task On_local_DB2_a_project_advance_credits_the_account_the_company_mapped(string mode)
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var project = (int?)await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Projects WHERE CompanyID = {Company} ORDER BY ID");
        var cash = (int?)await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND Code LIKE '1101%' AND IsPostable = 1 AND IsActive = 1 ORDER BY ID");
        var dflt = (int?)await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND Code = '2104' ORDER BY ID");
        var other = (int?)await LocalDb2.Scalar(conn, null, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId
            WHERE a.CompanyID = {Company} AND t.Code = 'LIAB' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.Code <> '2104' ORDER BY a.ID");
        Skip.If(project == null || cash == null || dflt == null || other == null, "company 1 needs a project, a cash account, 2104 and another liability account");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            // the role starts unmapped whatever the company has: the theory's mode alone decides
            await using (var cmd = new SqlCommand($"DELETE dbo.PostingRules WHERE CompanyID = {Company} AND SourceType = N'AccountMap' AND ComponentCode = N'{AccountRole.ProjectCustomerAdvances}'", conn, outer))
                await cmd.ExecuteNonQueryAsync();
            if (mode != "Default") await MapAsync(conn, outer, AccountRole.ProjectCustomerAdvances, other.Value);
            if (mode == "Broken")
                await using (var cmd = new SqlCommand($"UPDATE dbo.Accounts SET IsActive = 0 WHERE ID = {other.Value}", conn, outer)) await cmd.ExecuteNonQueryAsync();

            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var svc = new ContractService(db, new LedgerRows(db, periods));
            var (ok, err, entryId) = await svc.ReceiveAdvanceAsync(Company, project!.Value, 123.457m, cash!.Value, today, null);

            if (mode == "Broken")
            {
                Assert.False(ok);
                Assert.Contains("Customer advances on projects", err);
                Assert.Null(entryId);
                return;
            }
            Assert.True(ok, err);
            await using var fresh = LocalDb2.Ctx(conn, outer, Company);
            var credited = await fresh.JournalEntryLines.AsNoTracking().Where(l => l.JournalEntryId == entryId && l.Credit > 0).Select(l => l.AccountId).SingleAsync();
            Assert.Equal(mode == "Mapped" ? other.Value : dflt.Value, credited);

            // the project summary reads the advance balance from the same account the post used
            var summary = await new ContractService(fresh, new LedgerRows(fresh, periods)).GetSummaryAsync(Company, project.Value);
            var expected = await fresh.JournalEntryLines.AsNoTracking()
                .Where(l => l.AccountId == credited && l.ProjectId == project.Value && l.JournalEntry!.CompanyID == Company && (l.JournalEntry.Status == "Posted" || l.JournalEntry.Status == "Reversed"))
                .SumAsync(l => l.Credit - l.Debit);
            Assert.Equal(Math.Round(expected, 2), summary.AdvanceBalance);
        }
        finally { await outer.RollbackAsync(); }
    }

    // A control role cannot move while the account it uses carries a balance: once an advance sits on 2104, mapping the
    // role elsewhere is refused, or the project's advance balance would vanish from its screen.
    [SkippableFact]
    public async Task On_local_DB2_the_advances_role_cannot_move_while_its_account_carries_a_balance()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var project = (int?)await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Projects WHERE CompanyID = {Company} ORDER BY ID");
        var cash = (int?)await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND Code LIKE '1101%' AND IsPostable = 1 AND IsActive = 1 ORDER BY ID");
        var other = (int?)await LocalDb2.Scalar(conn, null, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId
            WHERE a.CompanyID = {Company} AND t.Code = 'LIAB' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.Code <> '2104' ORDER BY a.ID");
        Skip.If(project == null || cash == null || other == null, "company 1 needs a project, a cash account and another liability account");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using (var cmd = new SqlCommand($"DELETE dbo.PostingRules WHERE CompanyID = {Company} AND SourceType = N'AccountMap' AND ComponentCode = N'{AccountRole.ProjectCustomerAdvances}'", conn, outer))
                await cmd.ExecuteNonQueryAsync();
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var (ok, err, _) = await new ContractService(db, new LedgerRows(db, periods)).ReceiveAdvanceAsync(Company, project!.Value, 77.777m, cash!.Value, today, null);
            Assert.True(ok, err);

            var refusal = await new AccountMap(db).SaveAsync(Company, AccountRole.ProjectCustomerAdvances, other!.Value, null);
            Assert.NotNull(refusal);
            Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, outer,
                $"SELECT COUNT(*) FROM dbo.PostingRules WHERE CompanyID = {Company} AND SourceType = N'AccountMap' AND ComponentCode = N'{AccountRole.ProjectCustomerAdvances}' AND DebitAccountId IS NOT NULL"))!);
        }
        finally { await outer.RollbackAsync(); }
    }
}
