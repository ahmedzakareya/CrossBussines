using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §19 PHASE 1 — the van reads on the developer's own local CrossBuyDB2, over ONE connection inside an outer
// transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section19RepVanLocalDbTests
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
    public async Task On_local_DB2_a_van_needs_a_keeper_belongs_to_its_rep_and_lists_what_it_holds()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var rep = await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == Company && e.IsActive).OrderByDescending(e => e.ID).Select(e => e.ID).FirstAsync();
            var item = await db.Items.AsNoTracking().Where(i => i.CompanyID == Company).OrderBy(i => i.ID).Select(i => new { i.ID, i.ItemCode }).FirstAsync();
            var wh = new WarehouseService(db);

            // a van without a keeper is refused; with one it is saved - and a form that left the English name empty
            // (null from the model binder) no longer fails on the NOT NULL column with a 500
            Assert.Equal((false, WarehouseService.VanNeedsKeeper), await wh.CreateWarehouseAsync(Company, new Warehouse { Code = "S19-VAN-T", Name = "s19 van", WarehouseType = WarehouseService.VanType }, "s19-test"));
            Assert.Equal((true, (string?)null), await wh.CreateWarehouseAsync(Company, new Warehouse { Code = "S19-VAN-T", Name = "s19 van", NameEn = null!, WarehouseType = WarehouseService.VanType, KeeperEmployeeId = rep }, "s19-test"));
            var vanId = await db.Warehouses.AsNoTracking().Where(w => w.CompanyID == Company && w.Code == "S19-VAN-T").Select(w => w.ID).SingleAsync();

            var svc = new SalesRepVanService(db);
            var lowest = await db.Warehouses.AsNoTracking().Where(w => w.CompanyID == Company && w.IsActive && w.WarehouseType == "Van" && w.KeeperEmployeeId == rep).MinAsync(w => w.ID);
            Assert.Equal(lowest, await svc.VanOfAsync(Company, rep));
            Assert.Null(await svc.VanOfAsync(Company, -5));

            // what it holds, from the stock balance (written here directly: this test reads, the writers are not under test)
            db.StockBalances.Add(new StockBalance { CompanyID = Company, ItemId = item.ID, WarehouseId = vanId, QtyOnHand = 12m, AvgCost = 1.5m, TotalValue = 18m });
            await db.SaveChangesAsync();
            var (rows, total) = await svc.ListAsync(Company, "S19-VAN-T", 1, 20);
            Assert.Equal(1, total);
            Assert.Equal((1, 12m, 18m, rep), (rows[0].Items, rows[0].Qty, rows[0].Value, rows[0].KeeperId!.Value));
            var (stock, n) = await svc.StockAsync(Company, vanId, item.ItemCode, 1, 25);
            Assert.Equal(1, n);
            Assert.Equal((item.ID, 12m), (stock[0].ItemId, stock[0].Qty));
        }
        finally { await tx.RollbackAsync(); }
    }
}
