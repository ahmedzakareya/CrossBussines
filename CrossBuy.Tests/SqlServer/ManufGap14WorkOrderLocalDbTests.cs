using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// GAPS §14 0.1 and 0.2 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is
// ALWAYS rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// The REAL StockService runs the work orders; the journal writer is the shared stand-in (LedgerRows). A warehouse that
// allows negative stock and two new items (a component and a finished good) are made inside the transaction, so the
// component is issued at a cost of 0 - the input that exposed both defects.
//
// 0.1  Two requests on one order both read it before either wrote. Here the second request's context already holds the
//      order as it was before the first Complete (a stale read, as a concurrent request would have); without the lock
//      and the re-read it passed the state check and produced the finished goods a second time.
// 0.2  Cancel decided "nothing was issued" from the order's VALUE (WipBalance <= 0). Materials issued at a cost of 0
//      were never returned; it is decided by the issued quantity now.
[Collection(LocalDb2Collection.Name)]
public sealed class ManufGap14WorkOrderLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_work_order_is_completed_once_and_a_cancel_returns_what_was_issued()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        var category = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.ItemCategories WHERE CompanyID = {Company} AND InventoryAccountId IS NOT NULL ORDER BY ID"))!;
        var uom = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.UnitsOfMeasure WHERE CompanyID = {Company} ORDER BY ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var tag = "ZZ-G14-" + Guid.NewGuid().ToString("N")[..6];

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var a = LocalDb2.Ctx(conn, outer, Company);
            await using var b = LocalDb2.Ctx(conn, outer, Company);
            await using var c = LocalDb2.Ctx(conn, outer, Company);
            StockService Svc(Models.Context.CrossDbContext db) => new(db, new LedgerRows(db, periods), new FiscalPeriodService(db),
                D.Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional))),
                NullLogger<StockService>.Instance, new Fixed3());

            var wh = new Warehouse { CompanyID = Company, Code = tag, Name = tag, NameEn = tag, AllowNegativeStock = true };
            a.Warehouses.Add(wh);
            Item NewItem(string suffix) => new() { CompanyID = Company, ItemCode = tag + suffix, Barcode = tag + suffix, Name = tag + suffix, ItemCategoryId = category, BaseUoMId = uom };
            var comp = NewItem("-C"); var fin = NewItem("-F");
            a.Items.AddRange(comp, fin);
            await a.SaveChangesAsync();

            async Task<int> NewOrderAsync(string no)
            {
                var wo = new ManufWorkOrder { CompanyID = Company, WoNo = tag + no, ItemId = fin.ID, Qty = 2m, WarehouseId = wh.ID, Status = "Draft", Mode = "OrderBased" };
                a.ManufWorkOrders.Add(wo); await a.SaveChangesAsync();
                a.ManufWorkOrderComponents.Add(new ManufWorkOrderComponent { CompanyID = Company, WorkOrderId = wo.ID, ItemId = comp.ID, PlannedQty = 3m, UoMId = uom });
                await a.SaveChangesAsync();
                return wo.ID;
            }
            async Task<decimal> NetAsync(int woId, int itemId) => (decimal)(await LocalDb2.Scalar(conn, outer,
                $"SELECT ISNULL(SUM(Direction * QtyBase), 0) FROM dbo.StockMovements WHERE SourceType = N'WorkOrder' AND SourceId = {woId} AND ItemId = {itemId}"))!;

            // 0.1: released, then a second context reads the order (as a concurrent request would), then the first completes
            var wo1 = await NewOrderAsync("-1");
            var (rok, rerr) = await Svc(a).ReleaseWorkOrderAsync(Company, wo1, today, "t");
            Assert.True(rok, rerr);
            var stale = await b.ManufWorkOrders.FirstAsync(w => w.ID == wo1);
            Assert.Equal("Released", stale.Status);
            var staleForCancel = await c.ManufWorkOrders.FirstAsync(w => w.ID == wo1);
            Assert.Equal("Released", staleForCancel.Status);
            var (c1, e1, _) = await Svc(a).CompleteWorkOrderAsync(Company, wo1, today, "t");
            Assert.True(c1, e1);
            var (c2, e2, _) = await Svc(b).CompleteWorkOrderAsync(Company, wo1, today, "t");
            Assert.False(c2);
            Assert.Equal("The work order is already complete", e2);
            Assert.Equal(2m, await NetAsync(wo1, fin.ID));     // produced once
            Assert.Equal(-3m, await NetAsync(wo1, comp.ID));   // issued once

            // a cancel that read the order before it was completed: refused, and nothing comes back into stock
            var (x1, xe) = await Svc(c).CancelWorkOrderAsync(Company, wo1, today, "t");
            Assert.False(x1);
            Assert.Equal("A completed order cannot be cancelled", xe);
            Assert.Equal(-3m, await NetAsync(wo1, comp.ID));

            // 0.2: released at a cost of 0 (WipBalance stays 0), then cancelled: the 3 issued come back
            var wo2 = await NewOrderAsync("-2");
            Assert.True((await Svc(a).ReleaseWorkOrderAsync(Company, wo2, today, "t")).ok);
            Assert.Equal(0m, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT WipBalance FROM dbo.ManufWorkOrders WHERE ID = {wo2}"))!);
            Assert.Equal(-3m, await NetAsync(wo2, comp.ID));
            var (k, ke) = await Svc(a).CancelWorkOrderAsync(Company, wo2, today, "t");
            Assert.True(k, ke);
            Assert.Equal(0m, await NetAsync(wo2, comp.ID));
            Assert.Equal(0m, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT IssuedQty FROM dbo.ManufWorkOrderComponents WHERE WorkOrderId = {wo2}"))!);
            Assert.Equal("Cancelled", (string)(await LocalDb2.Scalar(conn, outer, $"SELECT Status FROM dbo.ManufWorkOrders WHERE ID = {wo2}"))!);

            // a draft that issued nothing is still cancelled with no movement
            var wo3 = await NewOrderAsync("-3");
            Assert.True((await Svc(a).CancelWorkOrderAsync(Company, wo3, today, "t")).ok);
            Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.StockMovements WHERE SourceType = N'WorkOrder' AND SourceId = {wo3}"))!);
        }
        finally
        {
            await outer.RollbackAsync();
        }

        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Items WHERE ItemCode LIKE N'{tag}%'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.ManufWorkOrders WHERE WoNo LIKE N'{tag}%'"))!);
    }

    private sealed class Fixed3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }
}
