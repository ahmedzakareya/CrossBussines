using CrossBuy.BL;
using CrossBuy.BL.CrmImport;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Crm;
using Microsoft.Data.SqlClient;
using Xunit;
using static CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// CRM gaps §7 PHASE 1 item 6 on the developer's own local CrossBuyDB2, inside a transaction that is always rolled back
// (gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database; leaves nothing behind). The accounts export
// as a rep who sees only owner 31: the scoped search (real SQL) returns the rep's account and not the colleague's, and
// the export's second check (CrmOwnerScope) agrees. The pure rule is pinned in CrmImportRulesTests.
[Collection(LocalDb2Collection.Name)]
public sealed class CrmExportVisibilityLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1, Rep = 31, Colleague = 32;

    [SkippableFact]
    public async Task On_local_DB2_the_accounts_export_holds_only_the_rows_the_rep_can_see()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);

        var tag = "ZZ-EXPORT-SCOPE-" + Guid.NewGuid().ToString("N")[..8];   // unique per run: nothing to collide with
        await using (var outer = (SqlTransaction)await conn.BeginTransactionAsync())
        {
            await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
            try
            {
                await using var db = LocalDb2.Ctx(conn, outer, Company);
                db.CrmAccounts.Add(new CrmAccount { CompanyID = Company, Name = tag + "-mine", OwnerEmployeeId = Rep, IsActive = true });
                db.CrmAccounts.Add(new CrmAccount { CompanyID = Company, Name = tag + "-theirs", OwnerEmployeeId = Colleague, IsActive = true });
                await db.SaveChangesAsync();
                Assert.Equal(2, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.CrmAccounts WHERE Name LIKE N'{tag}%'"))!);   // armed

                HashSet<int>? scope = new() { Rep };
                var access = Defaults<ICrmAccessService>.Create(
                    ("VisibleOwnerIdsAsync", _ => Task.FromResult(scope)),
                    ("CurrentEmployeeId", _ => (int?)Rep));
                var crm = new CrmService(db, null!, null!, access, null!, Defaults<IBusinessEventService>.Create());

                var (found, total) = await crm.SearchAccountsAsync(Company, tag, 1, 100000);
                Assert.Equal(1, total);                                             // the SQL predicate
                var rows = CrmOwnerScope.Visible(found, a => a.OwnerEmployeeId, scope);
                var row = Assert.Single(rows);                                      // the export's second check
                Assert.Equal((tag + "-mine", (int?)Rep), (row.Name, row.OwnerEmployeeId));

                // positive control: an unrestricted reader (scope null) gets both, so the narrowing above is the scope's doing
                scope = null;
                var (all, allTotal) = await crm.SearchAccountsAsync(Company, tag, 1, 100000);
                Assert.Equal(2, allTotal);
                Assert.Equal(2, CrmOwnerScope.Visible(all, a => a.OwnerEmployeeId, scope).Count);
            }
            finally
            {
                await outer.RollbackAsync();
            }
        }
        Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.CrmAccounts WHERE Name LIKE N'{tag}%'"))!);   // nothing left behind
    }
}
