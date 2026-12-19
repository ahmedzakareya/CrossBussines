using CrossBuy.BL.Platform;
using Microsoft.Data.SqlClient;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §21 — the security log read on the developer's own local CrossBuyDB2, over ONE connection inside an outer
// transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section21SecurityLogLocalDbTests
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
    public async Task On_local_DB2_the_log_reads_one_company_newest_first_and_finds_by_reason_and_kind()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var other = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 EmpCompanyID FROM dbo.Employee WHERE EmpCompanyID > 1 ORDER BY EmpCompanyID") ?? 0);
            var mark = "s21-log-" + Guid.NewGuid().ToString("N")[..8];
            db.SecurityAuditLog.Add(ControlChangeAudit.Entry(Company, "Test", 5, null, new[] { new ControlChangeAudit.Change("X", "1", "2") }, mark + " older", "127.0.0.1"));
            await db.SaveChangesAsync();
            db.SecurityAuditLog.Add(ControlChangeAudit.Entry(Company, "Test", 5, null, new[] { new ControlChangeAudit.Change("X", "2", "3") }, mark + " newer", "127.0.0.1"));
            if (other > 0) db.SecurityAuditLog.Add(ControlChangeAudit.Entry(other, "Test", null, null, new[] { new ControlChangeAudit.Change("X", "0", "9") }, mark + " foreign", null));
            await db.SaveChangesAsync();

            var reader = new SecurityAuditReader(db);
            var (rows, total) = await reader.ListAsync(Company, mark, null, null, null, 1, 25);
            Assert.Equal(2, total);                                     // the other company's line never shows
            Assert.EndsWith("newer", rows[0].Reason);                   // newest first
            Assert.Equal("X: 2 -> 3", rows[0].Detail);
            Assert.NotNull(rows[0].Actor);                              // the person, not only a number
            Assert.Equal(2, (await reader.ListAsync(Company, mark, ControlChangeAudit.Category, null, null, 1, 25)).Total);
            Assert.Equal(0, (await reader.ListAsync(Company, mark, "RoleGranted", null, null, 1, 25)).Total);
            Assert.Equal(0, (await reader.ListAsync(Company, mark, null, DateTime.Today.AddDays(1), null, 1, 25)).Total);
            Assert.Single((await reader.ListAsync(Company, mark, null, null, null, 2, 1)).Rows);
            Assert.Contains(ControlChangeAudit.Category, await reader.KindsPresentAsync(Company));
        }
        finally { await tx.RollbackAsync(); }
    }
}
