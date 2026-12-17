using System.Globalization;
using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// GAPS §14 0.4 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is
// ALWAYS rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// The REAL ManufService and StockService run; the journal writer is the shared stand-in (LedgerRows). Items, a warehouse
// that allows negative stock and a plan are made inside the transaction.
//
// 0.4  Plan generation swallowed refusals and had no transaction: the order of the first item stayed, the refused one was
//      skipped silently, and the plan was marked Generated. Now the run stops, names the item, and keeps no order; and a
//      generated plan refuses a second run (MRP does not net open orders, so it would duplicate them).
//      The service JOINS this test's transaction here, so the "caller rolls back" half is played by a savepoint, as the
//      controller's own owned transaction does it in production (ScopedTx disposes unsettled = rolled back).
[Collection(LocalDb2Collection.Name)]
public sealed class ManufGap14PlanLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;
    private const int OtherCompany = 65;

    [SkippableFact]
    public async Task On_local_DB2_plan_generation_is_all_or_nothing_and_runs_once()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");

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
        var tag = "ZZ-G14P-" + Guid.NewGuid().ToString("N")[..6];

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var a = LocalDb2.Ctx(conn, outer, Company);
            StockService Stock(Models.Context.CrossDbContext db) => new(db, new LedgerRows(db, periods), new FiscalPeriodService(db),
                D.Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional))),
                NullLogger<StockService>.Instance, new Fixed3());
            ManufService Manuf(Models.Context.CrossDbContext db) => new(db, Stock(db), D.Defaults<IEmployeeCostService>.Create(),
                D.Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), new BomExplosionService(db));

            var wh = new Warehouse { CompanyID = Company, Code = tag, Name = tag, NameEn = tag, AllowNegativeStock = true };
            a.Warehouses.Add(wh);
            Item NewItem(string suffix, int company = Company) => new() { CompanyID = company, ItemCode = tag + suffix, Barcode = tag + suffix, Name = tag + suffix, ItemCategoryId = category, BaseUoMId = uom };
            var comp = NewItem("-C"); var f1 = NewItem("-F1"); var f2 = NewItem("-F2");
            a.Items.AddRange(comp, f1, f2);
            await a.SaveChangesAsync();
            await using (var other = LocalDb2.Ctx(conn, outer, OtherCompany))
            {
                var foreign = NewItem("-X", OtherCompany);
                other.Items.Add(foreign); await other.SaveChangesAsync();
                a.ItemComponents.Add(new ItemComponent { CompanyID = Company, ParentItemId = f2.ID, ComponentItemId = foreign.ID, Quantity = 1m, UoMId = uom });
            }
            a.ItemComponents.Add(new ItemComponent { CompanyID = Company, ParentItemId = f1.ID, ComponentItemId = comp.ID, Quantity = 1m, UoMId = uom });
            await a.SaveChangesAsync();

            // ---- 0.4: a plan of two shortages whose second cannot be made ----
            var plan = new ManufPlan { CompanyID = Company, Name = tag, Status = "Draft" };
            a.ManufPlans.Add(plan); await a.SaveChangesAsync();
            a.ManufPlanDemands.AddRange(
                new ManufPlanDemand { CompanyID = Company, PlanId = plan.ID, ItemId = f1.ID, Qty = 2m },
                new ManufPlanDemand { CompanyID = Company, PlanId = plan.ID, ItemId = f2.ID, Qty = 3m });
            await a.SaveChangesAsync();
            async Task<int> OrdersAsync() => (int)(await LocalDb2.Scalar(conn, outer,
                $"SELECT COUNT(*) FROM dbo.ManufWorkOrders WHERE ItemId IN ({f1.ID}, {f2.ID})"))!;
            async Task<string> PlanStatusAsync() => (string)(await LocalDb2.Scalar(conn, outer, $"SELECT Status FROM dbo.ManufPlans WHERE ID = {plan.ID}"))!;

            outer.Save("halfway");
            await using (var h = LocalDb2.Ctx(conn, outer, Company))
            {
                var (gok, gerr, created, failedItem) = await Manuf(h).GeneratePlanWorkOrdersAsync(Company, plan.ID, wh.ID, "t");
                Assert.False(gok);
                Assert.Equal(0, created);
                Assert.Equal(tag + "-F2", failedItem);
                Assert.Equal("The bill of materials contains a component that does not belong to this company", gerr);
                Assert.Equal(1, await OrdersAsync());   // F1's order WAS written before F2 refused: a real halfway failure
            }
            outer.Rollback("halfway");                  // the caller's rollback (the owned ScopedTx in production)
            Assert.Equal(0, await OrdersAsync());
            Assert.Equal("Draft", await PlanStatusAsync());

            // repaired recipe: both orders, then a second run is refused and creates nothing
            await a.ItemComponents.Where(c => c.ParentItemId == f2.ID).ExecuteUpdateAsync(s => s.SetProperty(c => c.ComponentItemId, comp.ID));
            await using (var g = LocalDb2.Ctx(conn, outer, Company))
            {
                var (gok, gerr, created, failedItem) = await Manuf(g).GeneratePlanWorkOrdersAsync(Company, plan.ID, wh.ID, "t");
                Assert.True(gok, gerr);
                Assert.Equal(2, created);
                Assert.Null(failedItem);
            }
            Assert.Equal(2, await OrdersAsync());
            Assert.Equal("Generated", await PlanStatusAsync());
            await using (var g2 = LocalDb2.Ctx(conn, outer, Company))
            {
                var (gok, gerr, created, _) = await Manuf(g2).GeneratePlanWorkOrdersAsync(Company, plan.ID, wh.ID, "t");
                Assert.False(gok);
                Assert.Equal(0, created);
                Assert.StartsWith("Work orders were already created from this plan.", gerr);
            }
            Assert.Equal(2, await OrdersAsync());
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Items WHERE ItemCode LIKE N'{tag}%'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.ManufPlans WHERE Name LIKE N'{tag}%'"))!);
    }

    private sealed class Fixed3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }
}
