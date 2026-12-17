using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Xunit;
using static CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// §12 0.9 on the developer's own local CrossBuyDB2, inside a transaction that is always rolled back (gated by
// CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database; leaves nothing behind). A credit note created with a
// project tags every line of its entry with it - the revenue debit, the VAT debit and the AR credit - exactly as the
// invoice tags its own, so the project's revenue nets back; an edit keeps the tag; one created without a project tags none.
[Collection(LocalDb2Collection.Name)]
public sealed class SalesReturnProjectLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_credit_note_for_a_project_takes_its_revenue_back_out_of_that_project()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);

        var project = await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Projects WHERE CompanyID = {Company} ORDER BY ID");
        Skip.If(project is null or DBNull, "company 1 has no project");
        var customer = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Customers WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID"))!;
        var revenue = (int)(await LocalDb2.Scalar(conn, null, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId WHERE a.CompanyID = {Company}
            AND t.Code = N'REV' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.RequireCostCenter = 0 ORDER BY a.ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var p = (int)project!;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var currency = Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional)));
            var ar = new ReceivableService(db, new LedgerRows(db, periods), Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, new Rounding3(),
                Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), Keys.Create());
            async Task<object?> Q(string sql) => await LocalDb2.Scalar(conn, outer, sql);
            List<SalesLineInput> Line(decimal price) => new() { new SalesLineInput { ItemDescription = "Project return test", Qty = 1, UnitPrice = price, TaxRate = 5m, RevenueAccountId = revenue } };

            // the certificate's invoice, on the project
            var (iok, ierr, inv) = await ar.CreateSalesInvoiceAsync(Company, customer, today, Line(200m), "PR test", null, null, null, p);
            Assert.True(iok, ierr);
            var projectRevenueAfterInvoice = (decimal)(await Q($"SELECT ISNULL(SUM(Credit - Debit), 0) FROM dbo.JournalEntryLines WHERE ProjectId = {p} AND AccountId = {revenue}"))!;

            // its reversal, on the same project: every line carries it, and the project's revenue nets back
            var (rok, rerr, ret) = await ar.CreateSalesReturnAsync(Company, customer, inv!.ID, today, Line(200m), "PR return", null, null, null, null, p);
            Assert.True(rok, rerr);
            var je = (int)(await Q($"SELECT JournalEntryId FROM dbo.SalesReturns WHERE ID = {ret!.ID}"))!;
            var lines = (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {je}"))!;
            Assert.True(lines >= 2);
            Assert.Equal(lines, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {je} AND ProjectId = {p}"))!);
            Assert.Equal(projectRevenueAfterInvoice - 200m,
                (decimal)(await Q($"SELECT ISNULL(SUM(Credit - Debit), 0) FROM dbo.JournalEntryLines WHERE ProjectId = {p} AND AccountId = {revenue}"))!);

            // an edit keeps the credit note's project: the new entry is tagged, the old one reversed, the project nets back again
            var (eok, eerr, _) = await ar.EditSalesReturnAsync(Company, ret.ID, customer, inv.ID, today, Line(150m), "PR return edited", null);
            Assert.True(eok, eerr);
            var eje = (int)(await Q($"SELECT JournalEntryId FROM dbo.SalesReturns WHERE ID = {ret.ID}"))!;
            Assert.NotEqual(je, eje);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.JournalEntries WHERE ID = {je}"))!);
            var elines = (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {eje}"))!;
            Assert.True(elines >= 2);
            Assert.Equal(elines, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {eje} AND ProjectId = {p}"))!);
            Assert.Equal(projectRevenueAfterInvoice - 150m,
                (decimal)(await Q($"SELECT ISNULL(SUM(Credit - Debit), 0) FROM dbo.JournalEntryLines WHERE ProjectId = {p} AND AccountId = {revenue}"))!);

            // the old signature still means "no project"
            var (nok, nerr, nret) = await ar.CreateSalesReturnAsync(Company, customer, inv.ID, today, Line(10m), "PR none", null);
            Assert.True(nok, nerr);
            var nje = (int)(await Q($"SELECT JournalEntryId FROM dbo.SalesReturns WHERE ID = {nret!.ID}"))!;
            Assert.Equal(0, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {nje} AND ProjectId IS NOT NULL"))!);
            // and its edit stays without one
            var (neok, neerr, _) = await ar.EditSalesReturnAsync(Company, nret.ID, customer, inv.ID, today, Line(8m), "PR none edited", null);
            Assert.True(neok, neerr);
            var neje = (int)(await Q($"SELECT JournalEntryId FROM dbo.SalesReturns WHERE ID = {nret.ID}"))!;
            Assert.Equal(0, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {neje} AND ProjectId IS NOT NULL"))!);
        }
        finally
        {
            await outer.RollbackAsync();
        }
    }

    private sealed class Rounding3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }
}
