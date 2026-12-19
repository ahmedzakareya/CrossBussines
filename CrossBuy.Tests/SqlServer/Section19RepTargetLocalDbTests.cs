using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §19 PHASE 1 — the REAL monthly-target writer on the developer's own local CrossBuyDB2, over ONE connection inside
// an outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section19RepTargetLocalDbTests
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
    public async Task On_local_DB2_targets_save_all_or_nothing_update_in_place_copy_forward_and_a_past_month_is_closed()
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
            // a month far ahead, which no screen has touched; "today" is its previous month so both are open
            var month = new DateTime(2031, 3, 1); var today = new DateTime(2031, 2, 10);
            await LocalDb2.Scalar(conn, tx, "DELETE FROM dbo.SalesRepTargets WHERE PeriodMonth IN ('2031-02-01','2031-03-01')");
            var svc = new SalesRepRouteService(db);

            // one bad row refuses the whole save
            var bad = await svc.SaveTargetsAsync(Company, month, new SalesRepRouteService.TargetInput[] { new(emps[0], 1000m, 100m), new(emps[1], -1m, 0m), new(-5, 1m, 1m) }, today, "s19-test");
            Assert.Equal(SalesRepRouteService.TargetNegative, bad["s" + emps[1]]);
            Assert.Equal(SalesRepRouteService.TargetRepNotFound, bad["r-5"]);
            Assert.Equal(0, await db.SalesRepTargets.CountAsync(x => x.PeriodMonth == month));

            // a good save, then an update in place, then zeros remove the row
            Assert.Empty(await svc.SaveTargetsAsync(Company, month, new SalesRepRouteService.TargetInput[] { new(emps[0], 1000m, 100m), new(emps[1], 500m, 0m) }, today, "s19-test"));
            Assert.Empty(await svc.SaveTargetsAsync(Company, month, new SalesRepRouteService.TargetInput[] { new(emps[0], 1200m, 100m), new(emps[1], 0m, 0m) }, today, "s19-test"));
            db.ChangeTracker.Clear();
            var rows = await db.SalesRepTargets.AsNoTracking().Where(x => x.CompanyID == Company && x.PeriodMonth == month).ToListAsync();
            var only = Assert.Single(rows);
            Assert.Equal((emps[0], 1200m, 100m), (only.RepEmployeeID, only.SalesTarget, only.CollectionTarget));
            Assert.NotNull(only.UpdatedAt);

            // copy forward: April gets March's target; a second copy finds nothing to copy
            var april = month.AddMonths(1);
            Assert.Equal((1, (string?)null), await svc.CopyPreviousTargetsAsync(Company, april, today, "s19-test"));
            Assert.Equal((0, SalesRepRouteService.TargetNothingToCopy), await svc.CopyPreviousTargetsAsync(Company, april, today, "s19-test"));

            // the performance figures read the monthly target: the whole month counts the whole target
            var perf = await svc.PerformanceAsync(Company, month, month.AddMonths(1).AddDays(-1), emps[0], true);
            Assert.Equal(1200m, Assert.Single(perf).Target);
            Assert.Equal(100m, perf[0].CollectionTarget);

            // a past month is closed
            var past = await svc.SaveTargetsAsync(Company, month, new SalesRepRouteService.TargetInput[] { new(emps[0], 1m, 1m) }, new DateTime(2031, 4, 2), "s19-test");
            Assert.Equal(SalesRepRouteService.TargetPastMonth, past["month"]);
        }
        finally { await tx.RollbackAsync(); }
    }
}
