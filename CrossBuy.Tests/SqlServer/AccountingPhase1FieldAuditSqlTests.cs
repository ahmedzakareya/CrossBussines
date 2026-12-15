using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING PHASE 1 (item 21) — the change log on a REAL SQL Server: the rows ride the same transaction as the change,
// the sequence hands out IDs without a read-back, the database stamps RecordedAt, the append-only trigger refuses, and
// another company reads nothing. Gated by CROSSBUY_TEST_SQL. Owner policy forbids creating probe databases, so this is
// WRITTEN, NOT RUN here; SQL-93's own behaviour is proved by its rolled-back dry runs on CrossBuyDev (9 files, 20 of 20).
[Collection(UatSqlProbeCollection.Name)]
public sealed class AccountingPhase1FieldAuditSqlTests(UatSqlProbeFixture sql) : IAsyncLifetime
{
    private UatSqlProbeFixture.ProbeDatabase? probe;
    private int accountId;

    public async Task InitializeAsync()
    {
        if (!sql.Available) return;
        probe = await sql.CreateProbeDatabaseAsync("ACCP1AUD");
        try
        {
            // The probe's schema comes from the EF model, which has no triggers and no RecordedAt: replace the model's
            // table and sequence with SQL-93 itself, so the test runs against what the database really gets.
            await using (var c = new SqlConnection(probe.ConnectionString))
            {
                await c.OpenAsync();
                await Exec(c, "IF OBJECT_ID('dbo.AccountingFieldAudits','U') IS NOT NULL DROP TABLE dbo.AccountingFieldAudits; IF OBJECT_ID('dbo.AccountingFieldAuditIds','SO') IS NOT NULL DROP SEQUENCE dbo.AccountingFieldAuditIds;");
                var slice = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "deploy", "sql", "accounting_phase1_field_audit.sql"));
                foreach (var batch in Regex.Split(slice, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => b.Trim().Length > 0))
                    await Exec(c, batch);
            }
            await using var db = Ctx(1);
            var t = new AccountType { Code = "ASSET", Name = "Asset", StatementType = "BalanceSheet" };
            db.Add(t); await db.SaveChangesAsync();
            var a = new Account { CompanyID = 1, Code = "110101", Name = "Cash", NameEn = "Cash", AccountTypeId = t.ID, IsActive = true, IsPostable = true };
            db.Add(a); await db.SaveChangesAsync();
            accountId = a.ID;
        }
        catch (Exception original)
        { try { await DisposeAsync(); probe = null; } catch (Exception cleanup) { throw new AggregateException(original, cleanup); } throw; }
    }

    public async Task DisposeAsync() { if (probe != null) await sql.DropProbeDatabaseAsync(probe); }

    [SkippableFact]
    public async Task A_rolled_back_change_leaves_no_row_and_a_committed_one_leaves_its_rows()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        await using (var db = Ctx(1))
        {
            await using var tx = await ScopedTx.BeginOrJoinAsync(db);
            var acc = await db.Accounts.SingleAsync(x => x.ID == accountId);
            acc.Name = "Rolled back";
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.AccountingFieldAudits.CountAsync());   // inside the transaction it is there
            await tx.RollbackAsync();
        }
        await using (var fresh = Ctx(1))
            Assert.Equal(0, await fresh.AccountingFieldAudits.CountAsync());

        await using (var db = Ctx(1))
        {
            await using var tx = await ScopedTx.BeginOrJoinAsync(db);
            var acc = await db.Accounts.SingleAsync(x => x.ID == accountId);
            acc.Name = "Cash on hand"; acc.RequireCostCenter = true;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using (var fresh = Ctx(1))
        {
            var rows = await fresh.AccountingFieldAudits.AsNoTracking().OrderBy(r => r.Property).ToListAsync();
            Assert.Equal(new[] { "Name", "RequireCostCenter" }, rows.Select(r => r.Property));
            Assert.Equal(("Cash", "Cash on hand"), (rows[0].OldValue, rows[0].NewValue));
            Assert.All(rows, r => Assert.True(r.ID > 0));
            Assert.Single(rows.Select(r => r.CorrelationId).Distinct());
        }
        // RecordedAt is the database's, within the trigger's window of now
        await using var c = new SqlConnection(probe!.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AccountingFieldAudits WHERE ABS(DATEDIFF(second, RecordedAt, SYSUTCDATETIME())) <= 300", c);
        Assert.Equal(2, (int)(await cmd.ExecuteScalarAsync())!);
    }

    [SkippableFact]
    public async Task The_log_cannot_be_edited_or_deleted_through_EF()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        await using (var db = Ctx(1))
        {
            var acc = await db.Accounts.SingleAsync(x => x.ID == accountId);
            acc.NameEn = "audited";
            await db.SaveChangesAsync();
        }
        await using (var db = Ctx(1))
        {
            var up = await Assert.ThrowsAsync<SqlException>(() => db.AccountingFieldAudits.ExecuteUpdateAsync(s => s.SetProperty(r => r.NewValue, "forged")));
            Assert.Equal(51782, up.Number);
        }
        await using (var db = Ctx(1))
        {
            var del = await Assert.ThrowsAsync<SqlException>(() => db.AccountingFieldAudits.ExecuteDeleteAsync());
            Assert.Equal(51782, del.Number);
        }
    }

    [SkippableFact]
    public async Task Another_company_reads_none_of_the_history()
    {
        Skip.If(!sql.Available, sql.SkipReason);
        await using (var db = Ctx(1))
        {
            var acc = await db.Accounts.SingleAsync(x => x.ID == accountId);
            acc.Code = "110102";
            await db.SaveChangesAsync();
        }
        await using (var one = Ctx(1)) Assert.True(await one.AccountingFieldAudits.AnyAsync());
        await using (var two = Ctx(2)) Assert.False(await two.AccountingFieldAudits.AnyAsync());
    }

    private CrossDbContext Ctx(int company)
    {
        var holder = new CrossBuy.BL.Platform.CompanyScopeHolder();
        holder.Set(company, null);
        return new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
            .UseSqlServer(probe!.ConnectionString)
            .AddInterceptors(new AccountingAuditInterceptor(new HttpContextAccessor()))
            .Options, holder);
    }

    private static async Task Exec(SqlConnection c, string sqlText)
    {
        await using var cmd = new SqlCommand(sqlText, c) { CommandTimeout = 120 };
        await cmd.ExecuteNonQueryAsync();
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("repository root");
    }
}
