using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §19 0.6 — the REAL SalesRepRouteService on the developer's own local CrossBuyDB2, over ONE connection inside an
// outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section19VisitLocalDbTests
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
    public async Task On_local_DB2_a_visit_closes_one_way_on_its_own_day_and_keeps_its_first_order()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var rep = (int)(await LocalDb2.Scalar(conn, tx, $"SELECT TOP 1 ID FROM dbo.Employee WHERE EmpCompanyID = {Company} AND IsActive = 1 ORDER BY ID DESC"))!;
            var customers = await db.Customers.AsNoTracking().Where(c => c.CompanyID == Company && c.IsActive).OrderBy(c => c.ID).Select(c => c.ID).Take(2).ToListAsync();
            var orders = await db.SalesOrders.AsNoTracking().Where(o => o.CompanyID == Company).OrderBy(o => o.ID).Select(o => o.ID).Take(2).ToListAsync();
            Assert.Equal(2, customers.Count);
            Assert.Equal(2, orders.Count);
            var today = new SalesRepVisit { CompanyID = Company, RepEmployeeID = rep, CustomerID = customers[0], VisitDate = DateTime.Today, Seq = 901, CreatedBy = "s19-test" };
            var old = new SalesRepVisit { CompanyID = Company, RepEmployeeID = rep, CustomerID = customers[0], VisitDate = DateTime.Today.AddDays(-2), Seq = 902, CreatedBy = "s19-test" };
            db.SalesRepVisits.AddRange(today, old);
            await db.SaveChangesAsync();
            var svc = new SalesRepRouteService(db);

            // two days ago: nothing moves it any more
            Assert.False((await svc.ArriveAsync(Company, rep, old.ID)).ok);
            Assert.False((await svc.CloseAsync(Company, rep, old.ID, true, "late")).ok);
            Assert.False((await svc.CheckWorkableAsync(Company, rep, old.ID, customers[0], DateTime.Now)).ok);
            // today's: another customer's order or collection is not attached to it
            Assert.Equal("The visit is for another customer", (await svc.CheckWorkableAsync(Company, rep, today.ID, customers[1], DateTime.Now)).error);
            Assert.True((await svc.CheckWorkableAsync(Company, rep, today.ID, customers[0], DateTime.Now)).ok);

            // the first order stays linked; a second adds its value; a visit with an order is not skipped
            await svc.RecordOrderAsync(Company, rep, today.ID, orders[0], 10m);
            await svc.RecordOrderAsync(Company, rep, today.ID, orders[1], 5m);
            var v = await db.SalesRepVisits.AsNoTracking().SingleAsync(x => x.ID == today.ID);
            Assert.Equal(orders[0], v.SalesOrderID);
            Assert.Equal(15m, v.OrderTotal);
            Assert.Equal(SalesRepVisit.Done, v.Status);
            Assert.Equal("The visit is already closed", (await svc.CloseAsync(Company, rep, today.ID, true, "shop closed")).error);
            Assert.Equal(SalesRepVisit.Done, (await db.SalesRepVisits.AsNoTracking().SingleAsync(x => x.ID == today.ID)).Status);

            // another day is read, not generated
            var before = await db.SalesRepVisits.CountAsync(x => x.CompanyID == Company && x.RepEmployeeID == rep);
            await svc.DayAsync(Company, rep, DateTime.Today.AddDays(30));
            Assert.Equal(before, await db.SalesRepVisits.CountAsync(x => x.CompanyID == Company && x.RepEmployeeID == rep));
        }
        finally { await tx.RollbackAsync(); }
    }
}
