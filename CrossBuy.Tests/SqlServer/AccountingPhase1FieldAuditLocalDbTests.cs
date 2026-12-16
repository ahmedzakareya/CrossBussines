using System.Data.Common;
using CrossBuy.BL;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING PHASE 1 (item 21) — the change log's core promise on a REAL database WITHOUT creating one (owner policy:
// no new databases, so the probe fixture is not used). It runs against the developer's own local CrossBuyDB2, where
// SQL-93 is applied, over ONE connection inside an outer transaction that is ALWAYS rolled back: nothing it does
// survives. Gated by CROSSBUY_TEST_LOCAL_DB2 (a connection string); refuses any server that is not this computer and any other
// database name. The refusal last (51782) dooms the outer transaction on purpose — the run ends there.
[Collection(LocalDb2Collection.Name)]
public sealed class AccountingPhase1FieldAuditLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";

    [SkippableFact]
    public async Task On_local_DB2_rows_ride_the_save_roll_back_with_it_stay_in_their_company_and_cannot_be_edited()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        var dbName = (string)(await Scalar(conn, null, "SELECT DB_NAME()"))!;
        // only the developer's own machine: the server must BE this computer (MachineName, not @@SERVERNAME, which keeps a
        // computer's old name after a rename)
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", dbName);
        Assert.NotNull(await Scalar(conn, null, "SELECT OBJECT_ID('dbo.AccountingFieldAudits','U')"));

        // a company-1 account to edit, and what it holds now
        var (accountId, company, name, notes) = await FirstAccountAsync(conn);
        var recordBefore = (int)(await Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.AccountingFieldAudits WHERE EntityType = N'Account' AND EntityId = N'{accountId}'"))!;

        await using (var outer = (SqlTransaction)await conn.BeginTransactionAsync())
        {
            await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();

            // 1) ROLLED BACK: a save inside a savepoint, then back to the savepoint — no audit row, account as it was
            await using (var db = Ctx(conn, outer, company))
            {
                outer.Save("item21");
                var acc = await db.Accounts.SingleAsync(a => a.ID == accountId);
                acc.NameEn = "item21 rolled back";
                await db.SaveChangesAsync();
                var key = accountId.ToString();
                Assert.Equal(recordBefore + 1, await db.AccountingFieldAudits.CountAsync(a => a.EntityType == nameof(Account) && a.EntityId == key));
                outer.Rollback("item21");
            }
            // scoped to this record: the running app may write other rows to the same table meanwhile
            Assert.Equal(recordBefore, (int)(await Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.AccountingFieldAudits WHERE EntityType = N'Account' AND EntityId = N'{accountId}'"))!);
            Assert.Equal(notes, (string?)NullIfDb(await Scalar(conn, outer, $"SELECT NameEn FROM dbo.Accounts WHERE ID = {accountId}")));

            // 2) SAVED: the rows are there, with sequence IDs, one correlation, the database's RecordedAt
            Guid correlation;
            await using (var db = Ctx(conn, outer, company))
            {
                var acc = await db.Accounts.SingleAsync(a => a.ID == accountId);
                acc.Name = name + " (item21)";
                acc.NameEn = "item21 saved";
                await db.SaveChangesAsync();
            }
            await using (var db = Ctx(conn, outer, company))
            {
                var key = accountId.ToString();
                var rows = await db.AccountingFieldAudits.AsNoTracking().Where(a => a.EntityType == nameof(Account) && a.EntityId == key)
                    .OrderByDescending(a => a.ID).Take(2).ToListAsync();
                Assert.Equal(new[] { "Name", "NameEn" }, rows.Select(r => r.Property).OrderBy(p => p));
                Assert.Equal(name, rows.Single(r => r.Property == "Name").OldValue);
                Assert.All(rows, r => Assert.Equal((company, "U", "system"), (r.CompanyID, r.Operation, r.Source)));
                Assert.Single(rows.Select(r => r.CorrelationId).Distinct());
                correlation = rows[0].CorrelationId;
            }
            var stamped = (int)(await Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.AccountingFieldAudits WHERE CorrelationId = '{correlation}' AND RecordedAt > DATEADD(minute,-5,SYSUTCDATETIME())"))!;
            Assert.Equal(2, stamped);

            // 3) ANOTHER COMPANY reads none of them, on the same transaction
            await using (var other = Ctx(conn, outer, company + 100000))
                Assert.False(await other.AccountingFieldAudits.AnyAsync(a => a.CorrelationId == correlation));

            // 4) LAST: the log cannot be edited through EF (the trigger's THROW dooms the outer transaction)
            await using (var db = Ctx(conn, outer, company))
            {
                var ex = await Assert.ThrowsAsync<SqlException>(() => db.AccountingFieldAudits.Where(a => a.CorrelationId == correlation)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.NewValue, "forged")));
                Assert.Equal(51782, ex.Number);
            }
            try { await outer.RollbackAsync(); } catch (InvalidOperationException) { /* already ended by the doomed batch */ }
        }

        // FRESH CONNECTION: nothing survived
        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(recordBefore, (int)(await Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.AccountingFieldAudits WHERE EntityType = N'Account' AND EntityId = N'{accountId}'"))!);
        Assert.Equal(name, (string)(await Scalar(fresh, null, $"SELECT Name FROM dbo.Accounts WHERE ID = {accountId}"))!);
        Assert.Equal(notes, (string?)NullIfDb(await Scalar(fresh, null, $"SELECT NameEn FROM dbo.Accounts WHERE ID = {accountId}")));
    }

    private static async Task<(int id, int company, string name, string? notes)> FirstAccountAsync(SqlConnection c)
    {
        await using var cmd = new SqlCommand("SELECT TOP 1 ID, CompanyID, Name, NameEn FROM dbo.Accounts WHERE CompanyID = 1 ORDER BY ID", c);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync(), "company 1 has no account");
        return (r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));
    }

    private static CrossDbContext Ctx(DbConnection conn, DbTransaction tx, int company)
    {
        var holder = new CrossBuy.BL.Platform.CompanyScopeHolder();
        holder.Set(company, null);
        var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
            .UseSqlServer(conn)
            .AddInterceptors(new AccountingAuditInterceptor(new HttpContextAccessor()))
            .Options, holder);
        db.Database.UseTransaction(tx);
        return db;
    }

    private static async Task<object?> Scalar(SqlConnection c, SqlTransaction? t, string sql)
    {
        await using var cmd = new SqlCommand(sql, c, t);
        return await cmd.ExecuteScalarAsync();
    }

    private static object? NullIfDb(object? v) => v is DBNull ? null : v;
}
