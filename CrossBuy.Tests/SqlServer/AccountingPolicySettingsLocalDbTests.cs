using System.Globalization;
using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// The accounting POLICY settings (owner 2026-12-18: a policy choice is a company setting) on the developer's own local
// CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS rolled back: nothing survives, the
// company's own setting included. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// The REAL PayableService, ManufService and StockService run; the journal writer is the shared stand-in (LedgerRows).
// Each policy runs under BOTH of its options; the default option is the behaviour the product had before the setting.
[Collection(LocalDb2Collection.Name)]
public sealed class AccountingPolicySettingsLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private static async Task SetPolicyAsync(SqlConnection conn, SqlTransaction tx, string column, string value)
    {
        // inside the outer transaction: the company's real setting comes back on rollback
        await using var cmd = new SqlCommand(
            $"UPDATE dbo.AccountingSettings SET [{column}] = @v WHERE CompanyID = {Company}; " +
            $"IF @@ROWCOUNT = 0 INSERT dbo.AccountingSettings (CompanyID, ApprovalThreshold, RateMaxAgeDays, RateStaleBehavior, [{column}]) VALUES ({Company}, 0, 0, N'Warn', @v);",
            conn, tx);
        cmd.Parameters.AddWithValue("@v", value);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<SqlConnection> OpenCheckedAsync(string cs)
    {
        var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        return conn;
    }

    // GAPS §13 0.2. Bought 5 at 10 on a first invoice, then 5 at 20 (average 15). A return of 2 against the first invoice
    // leaves at 15 under "Average" (debit note 30) or at 10 under "Invoice" (debit note 20). The cap, the item check and
    // the supplier check hold under both options.
    [SkippableTheory]
    [InlineData("Average", 15, 120)]
    [InlineData("Invoice", 10, 130)]
    public async Task On_local_DB2_a_purchase_return_leaves_at_the_cost_the_company_chose_and_never_for_more_than_the_invoice_left(
        string basis, int unitCost, int valueLeft)
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        var category = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.ItemCategories WHERE CompanyID = {Company} AND InventoryAccountId IS NOT NULL AND GrniAccountId IS NOT NULL ORDER BY ID"))!;
        var uom = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.UnitsOfMeasure WHERE CompanyID = {Company} ORDER BY ID"))!;
        var vendors = new List<int>();
        await using (var cmd = new SqlCommand($"SELECT TOP 2 ID FROM dbo.Vendors WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID", conn))
        await using (var rd = await cmd.ExecuteReaderAsync()) while (await rd.ReadAsync()) vendors.Add(rd.GetInt32(0));
        Skip.If(vendors.Count < 2, "company 1 needs two suppliers");
        int vendor = vendors[0], otherVendor = vendors[1];
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var tag = "ZZ-POLR-" + Guid.NewGuid().ToString("N")[..6];

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await SetPolicyAsync(conn, outer, "PurchaseReturnCostBasis", basis);
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var journals = new LedgerRows(db, periods);
            var currency = D.Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional)));
            var stock = new StockService(db, journals, new FiscalPeriodService(db), currency, NullLogger<StockService>.Instance, new Fixed3());
            var ap = new PayableService(db, journals, stock, D.Defaults<INotificationService>.Create(), currency, new Fixed3(),
                D.Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create());

            var wh = new Warehouse { CompanyID = Company, Code = tag, Name = tag, NameEn = tag };
            db.Warehouses.Add(wh);
            Item NewItem(string suffix) => new() { CompanyID = Company, ItemCode = tag + suffix, Barcode = tag + suffix, Name = tag + suffix, ItemCategoryId = category, BaseUoMId = uom, CostingMethod = "Moving" };
            var item = NewItem("-A"); var other = NewItem("-B");
            db.Items.AddRange(item, other);
            await db.SaveChangesAsync();
            List<PurchaseLineInput> Line(int itemId, decimal qty, decimal price = 0m) => new() { new PurchaseLineInput { ItemDescription = tag, ItemId = itemId, WarehouseId = wh.ID, Qty = qty, UnitPrice = price } };
            async Task<int> ReturnsAsync() => (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.PurchaseReturns WHERE CompanyID = {Company} AND Notes LIKE N'{tag}%'"))!;

            var (i1ok, i1err, inv1) = await ap.CreatePurchaseInvoiceAsync(Company, vendor, today, Line(item.ID, 5m, 10m), tag, null);
            Assert.True(i1ok, i1err);
            var (i2ok, i2err, _) = await ap.CreatePurchaseInvoiceAsync(Company, vendor, today, Line(item.ID, 5m, 20m).Concat(Line(other.ID, 1m, 7m)).ToList(), tag, null);
            Assert.True(i2ok, i2err);

            // the invoice checks hold under either option, and a refusal writes nothing
            Assert.Equal("The original invoice belongs to another supplier", (await ap.CreatePurchaseReturnAsync(Company, otherVendor, inv1!.ID, today, Line(item.ID, 1m), tag, null)).error);
            Assert.Equal("An item on the return is not on the original invoice", (await ap.CreatePurchaseReturnAsync(Company, vendor, inv1.ID, today, Line(other.ID, 1m), tag, null)).error);
            Assert.Equal("The returned quantity is more than what is left of the original invoice", (await ap.CreatePurchaseReturnAsync(Company, vendor, inv1.ID, today, Line(item.ID, 6m), tag, null)).error);
            Assert.Equal(0, await ReturnsAsync());

            // 2 back against the first invoice, at the chosen cost
            var (r1ok, r1err, r1) = await ap.CreatePurchaseReturnAsync(Company, vendor, inv1.ID, today, Line(item.ID, 2m), tag + " r1", null);
            Assert.True(r1ok, r1err);
            Assert.Equal((decimal)unitCost, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT UnitCost FROM dbo.StockMovements WHERE SourceType = N'PurchaseReturn' AND SourceId = {r1!.ID}"))!);
            Assert.Equal(2m * unitCost, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT SubTotal FROM dbo.PurchaseReturns WHERE ID = {r1.ID}"))!);
            Assert.Equal((decimal)valueLeft, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT TotalValue FROM dbo.StockBalances WHERE ItemId = {item.ID} AND WarehouseId = {wh.ID}"))!);

            // 3 are left on the first invoice: 4 is refused, 3 goes; an edit is held to the same cap
            Assert.Equal("The returned quantity is more than what is left of the original invoice", (await ap.CreatePurchaseReturnAsync(Company, vendor, inv1.ID, today, Line(item.ID, 4m), tag, null)).error);
            var (r2ok, r2err, _) = await ap.CreatePurchaseReturnAsync(Company, vendor, inv1.ID, today, Line(item.ID, 3m), tag + " r2", null);
            Assert.True(r2ok, r2err);
            Assert.Equal("The returned quantity is more than what is left of the original invoice", (await ap.EditPurchaseReturnAsync(Company, r1.ID, vendor, inv1.ID, today, Line(item.ID, 3m), tag + " r1", null)).error);
            Assert.Equal(2, await ReturnsAsync());
        }
        finally
        {
            await outer.RollbackAsync();
        }

        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Items WHERE ItemCode LIKE N'{tag}%'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.PurchaseReturns WHERE Notes LIKE N'{tag}%'"))!);
    }

    // GAPS §14 0.3b. An order of 4, routing labour 10/h at 60 min a unit, received 1 + 1 + 2 with the rate raised to
    // 30/h after the first receipt. "DayEstimate": receipts at 10, 30, 30 a unit. "FirstReceipt": 10, 10, 10.
    // Under both, the final receipt clears work in progress to zero.
    [SkippableTheory]
    [InlineData("DayEstimate", 10, 30, 30)]
    [InlineData("FirstReceipt", 10, 10, 10)]
    public async Task On_local_DB2_partial_receipts_are_costed_the_way_the_company_chose_and_WIP_ends_at_zero(
        string policy, int first, int second, int third)
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        await using var conn = await OpenCheckedAsync(cs!);
        var category = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.ItemCategories WHERE CompanyID = {Company} AND InventoryAccountId IS NOT NULL ORDER BY ID"))!;
        var uom = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.UnitsOfMeasure WHERE CompanyID = {Company} ORDER BY ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var tag = "ZZ-POLW-" + Guid.NewGuid().ToString("N")[..6];

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await SetPolicyAsync(conn, outer, "WoPartialReceiptCost", policy);
            await using var a = LocalDb2.Ctx(conn, outer, Company);
            StockService Stock(Models.Context.CrossDbContext db) => new(db, new LedgerRows(db, periods), new FiscalPeriodService(db),
                D.Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional))),
                NullLogger<StockService>.Instance, new Fixed3());
            ManufService Manuf(Models.Context.CrossDbContext db) => new(db, Stock(db), D.Defaults<IEmployeeCostService>.Create(),
                D.Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), new BomExplosionService(db));

            var wh = new Warehouse { CompanyID = Company, Code = tag, Name = tag, NameEn = tag, AllowNegativeStock = true };
            a.Warehouses.Add(wh);
            Item NewItem(string suffix) => new() { CompanyID = Company, ItemCode = tag + suffix, Barcode = tag + suffix, Name = tag + suffix, ItemCategoryId = category, BaseUoMId = uom };
            var comp = NewItem("-C"); var fin = NewItem("-F");
            a.Items.AddRange(comp, fin);
            var wc = new ManufWorkCenter { CompanyID = Company, Code = tag, Name = tag, CostPerHour = 10m, OverheadPerHour = 0m, IsActive = true };
            a.ManufWorkCenters.Add(wc);
            await a.SaveChangesAsync();
            a.ItemComponents.Add(new ItemComponent { CompanyID = Company, ParentItemId = fin.ID, ComponentItemId = comp.ID, Quantity = 1m, UoMId = uom });
            a.ManufRoutingOps.Add(new ManufRoutingOp { CompanyID = Company, ItemId = fin.ID, Seq = 1, WorkCenterId = wc.ID, OperationName = tag, SetupMins = 0m, RunMinsPerUnit = 60m });
            await a.SaveChangesAsync();

            var (cok, cerr, woId) = await Manuf(a).CreateAsync(Company, fin.ID, 4m, wh.ID, null, null, 0, 0, tag, "t");
            Assert.True(cok, cerr);
            var (rok, rerr) = await Manuf(a).ReleaseAsync(Company, woId, today, "t");
            Assert.True(rok, rerr);
            async Task<List<decimal>> ReceiptCostsAsync()
            {
                await using var r = LocalDb2.Ctx(conn, outer, Company);
                return await r.StockMovements.AsNoTracking()
                    .Where(m => m.SourceType == "WorkOrder" && m.SourceId == woId && m.ItemId == fin.ID && m.Direction == 1)
                    .OrderBy(m => m.ID).Select(m => m.UnitCost).ToListAsync();
            }

            var (p1, pe1, _) = await Manuf(a).ProducePartialAsync(Company, woId, 1m, false, today, "t");
            Assert.True(p1, pe1);
            await a.ManufWorkCenters.Where(w => w.ID == wc.ID).ExecuteUpdateAsync(s => s.SetProperty(w => w.CostPerHour, 30m));
            var (p2, pe2, _) = await Manuf(a).ProducePartialAsync(Company, woId, 1m, false, today, "t");
            Assert.True(p2, pe2);
            var (p3, pe3, _) = await Manuf(a).ProducePartialAsync(Company, woId, 2m, true, today, "t");
            Assert.True(p3, pe3);

            Assert.Equal(new[] { (decimal)first, second, third }, await ReceiptCostsAsync());
            Assert.Equal("Completed", (string)(await LocalDb2.Scalar(conn, outer, $"SELECT Status FROM dbo.ManufWorkOrders WHERE ID = {woId}"))!);
            Assert.Equal(0m, (decimal)(await LocalDb2.Scalar(conn, outer, $"SELECT WipBalance FROM dbo.ManufWorkOrders WHERE ID = {woId}"))!);
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Items WHERE ItemCode LIKE N'{tag}%'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.ManufWorkCenters WHERE Code LIKE N'{tag}%'"))!);
    }

    private sealed class Fixed3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }
}
