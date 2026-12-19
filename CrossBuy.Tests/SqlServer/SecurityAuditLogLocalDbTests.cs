using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Platform;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §21 0.7 / 0.11 — dbo.SecurityAuditLog (slice security_audit_log.sql) on the developer's own local CrossBuyDB2,
// inside a transaction that is ALWAYS rolled back. EF writes an entry through the append-only trigger (HasTrigger), and the
// trigger refuses any change or removal of it. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class SecurityAuditLogLocalDbTests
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
    public async Task On_local_DB2_an_entry_is_written_and_can_never_be_changed()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var e = ModuleRoleAudit.Entry(Company, true, "Accounting", 5, 6, "Auditor", null, "quarter-end audit", "127.0.0.1");
            db.SecurityAuditLog.Add(e);
            await db.SaveChangesAsync();
            Assert.True(e.ID > 0);
            Assert.Equal("role=Auditor", (string)(await LocalDb2.Scalar(conn, tx, $"SELECT Detail FROM dbo.SecurityAuditLog WHERE ID = {e.ID}"))!);

            e.Reason = "rewritten";
            var update = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains(53122, ((SqlException)update.InnerException!).Errors.Cast<SqlError>().Select(x => x.Number));
        }
        finally { if (tx.Connection != null) await tx.RollbackAsync(); }
    }

    [SkippableFact]
    public async Task On_local_DB2_an_entry_cannot_be_deleted_or_written_without_a_company()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using (var conn = await OpenCheckedAsync(cs!))
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
            try
            {
                await using var db = LocalDb2.Ctx(conn, tx, Company);
                var e = ModuleRoleAudit.Entry(Company, false, "Crm", 5, 6, "SalesRep", null, "left the team", null);
                db.SecurityAuditLog.Add(e);
                await db.SaveChangesAsync();
                db.SecurityAuditLog.Remove(e);
                var delete = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Contains(53122, ((SqlException)delete.InnerException!).Errors.Cast<SqlError>().Select(x => x.Number));
            }
            finally { if (tx.Connection != null) await tx.RollbackAsync(); }
        }
        await using (var conn = await OpenCheckedAsync(cs!))
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
            try
            {
                await using var db = LocalDb2.Ctx(conn, tx, Company);
                db.SecurityAuditLog.Add(ModuleRoleAudit.Entry(0, true, "Crm", 5, 6, "SalesRep", null, "no company at all", null));
                var none = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Contains(547, ((SqlException)none.InnerException!).Errors.Cast<SqlError>().Select(x => x.Number));
            }
            finally { if (tx.Connection != null) await tx.RollbackAsync(); }
        }
    }
}
