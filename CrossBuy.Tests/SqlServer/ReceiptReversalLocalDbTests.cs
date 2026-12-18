using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Data.SqlClient;
using Xunit;
using static CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// ReceivableService.ReverseReceiptAsync on the developer's own local CrossBuyDB2, inside a transaction that is always rolled
// back (gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database; leaves nothing behind). A posted receipt
// is reversed: its entry reversed (not deleted), the voucher Reversed, the invoices it settled open again by equal and
// opposite allocation rows; a second reversal, an empty reason, another company and a cheque receipt are refused; a
// refused journal reversal leaves the voucher Posted even inside the caller's transaction.
[Collection(LocalDb2Collection.Name)]
public sealed class ReceiptReversalLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_receipt_reverses_once_and_reopens_what_it_settled()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);

        var customer = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Customers WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID"))!;
        var revenue = (int)(await LocalDb2.Scalar(conn, null, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId WHERE a.CompanyID = {Company}
            AND t.Code = N'REV' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.RequireProject = 0 AND a.RequireCostCenter = 0 ORDER BY a.ID"))!;
        var cash = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND CashFlowCategory = N'Cash' AND IsPostable = 1 AND IsActive = 1 ORDER BY ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");
        var receiptsBefore = (int)(await LocalDb2.Scalar(conn, null, $"SELECT COUNT(*) FROM dbo.Receipts WHERE CompanyID = {Company}"))!;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var currency = Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional)));
            var ar = new ReceivableService(db, new LedgerRows(db, periods), Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, new Rounding3(),
                Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), Keys.Create());

            async Task<object?> Q(string sql) => await LocalDb2.Scalar(conn, outer, sql);
            async Task<decimal> SettledOfCustomer() => (decimal)(await Q($@"SELECT ISNULL(SUM(a.ForeignAmount), 0) FROM dbo.ReceiptAllocations a
                JOIN dbo.SalesInvoices i ON i.ID = a.SalesInvoiceId WHERE a.CompanyID = {Company} AND i.CustomerId = {customer}"))!;

            // an invoice, then a receipt that settles part of what the customer owes
            var (iok, ierr, _) = await ar.CreateSalesInvoiceAsync(Company, customer, today, new() { new SalesLineInput { ItemDescription = "Receipt reversal test", Qty = 1, UnitPrice = 100m, RevenueAccountId = revenue } }, "RR test", null);
            Assert.True(iok, ierr);
            var settledBefore = await SettledOfCustomer();
            Assert.Equal((true, (string?)null), await ar.CreateReceiptAsync(Company, customer, today, 60m, "Cash", cash, "RR test", null));
            var rc = (int)(await Q($"SELECT MAX(ID) FROM dbo.Receipts WHERE CompanyID = {Company} AND CustomerId = {customer}"))!;
            var je = (int)(await Q($"SELECT JournalEntryId FROM dbo.Receipts WHERE ID = {rc}"))!;
            Assert.True(await SettledOfCustomer() > settledBefore);

            // refused, nothing written: no reason; another company's id (in the screen's language)
            var ui = System.Globalization.CultureInfo.CurrentUICulture;
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            try { Assert.Equal("اذكر سبب عكس سند القبض", (await ar.ReverseReceiptAsync(Company, rc, "", null)).error); }
            finally { System.Globalization.CultureInfo.CurrentUICulture = ui; }
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en");
            Assert.Equal("Say why the receipt is reversed", (await ar.ReverseReceiptAsync(Company, rc, "  ", null)).error);
            Assert.Equal("Receipt not found", (await ar.ReverseReceiptAsync(Company + 1, rc, "wrong company", null)).error);
            Assert.Equal("Posted", (string)(await Q($"SELECT Status FROM dbo.Receipts WHERE ID = {rc}"))!);

            // a refused journal reversal inside the caller's transaction leaves the voucher Posted and adds no allocation row
            var refusing = new ReceivableService(db, Defaults<IJournalEntryService>.Create(("ReverseAsync", _ => Task.FromResult<(bool ok, string? error, int? reversalId)>((false, "period closed", null)))),
                Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, new Rounding3(), Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), Keys.Create());
            var allocRows = (int)(await Q($"SELECT COUNT(*) FROM dbo.ReceiptAllocations WHERE ReceiptId = {rc}"))!;
            Assert.Equal("period closed", (await refusing.ReverseReceiptAsync(Company, rc, "should not pass", null)).error);
            Assert.Equal("Posted", (string)(await Q($"SELECT Status FROM dbo.Receipts WHERE ID = {rc}"))!);
            Assert.Equal(allocRows, (int)(await Q($"SELECT COUNT(*) FROM dbo.ReceiptAllocations WHERE ReceiptId = {rc}"))!);

            // the reversal
            var (ok, err, reversalId) = await ar.ReverseReceiptAsync(Company, rc, "Entered twice", null);
            Assert.True(ok, err);
            Assert.NotNull(reversalId);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.Receipts WHERE ID = {rc}"))!);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.JournalEntries WHERE ID = {je}"))!);
            // the receipt keeps its one entry; the mirror is a "Reversal" of that entry, as JournalEntryService stamps it
            Assert.Equal(1, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntries WHERE SourceType = N'Receipt' AND SourceId = {rc}"))!);
            Assert.Equal(1, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntries WHERE SourceType = N'Reversal' AND SourceId = {je} AND ID = {reversalId}"))!);
            Assert.Equal(0m, (decimal)(await Q($@"SELECT SUM(l.Debit - l.Credit) FROM dbo.JournalEntryLines l WHERE l.JournalEntryId IN ({je}, {reversalId})"))!);
            // what it settled is open again, by rows added (none deleted)
            Assert.Equal(settledBefore, await SettledOfCustomer());
            Assert.Equal(0m, (decimal)(await Q($"SELECT ISNULL(SUM(ForeignAmount), 0) FROM dbo.ReceiptAllocations WHERE ReceiptId = {rc}"))!);
            Assert.True((int)(await Q($"SELECT COUNT(*) FROM dbo.ReceiptAllocations WHERE ReceiptId = {rc}"))! >= allocRows);

            // once only
            Assert.Equal("Only a posted receipt can be reversed", (await ar.ReverseReceiptAsync(Company, rc, "again", null)).error);
            Assert.Equal(1, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntries WHERE SourceType = N'Receipt' AND SourceId = {rc}"))!);
            Assert.Equal(1, (int)(await Q($"SELECT COUNT(*) FROM dbo.JournalEntries WHERE SourceType = N'Reversal' AND SourceId = {je}"))!);

            // a cheque receipt goes back through the cheque register, not here
            Assert.Equal((true, (string?)null), await ar.CreateReceiptAsync(Company, customer, today, 5m, "Cheque", cash, "RR cheque", null));
            var chq = (int)(await Q($"SELECT MAX(ID) FROM dbo.Receipts WHERE CompanyID = {Company} AND CustomerId = {customer}"))!;
            db.ReceiptCheques.Add(new ReceiptCheque { CompanyID = Company, ReceiptID = chq, ChequeNo = "RR-TEST", DueDate = today });
            await db.SaveChangesAsync();
            Assert.Equal("This receipt was paid by cheque: record the bounce in the cheque register instead", (await ar.ReverseReceiptAsync(Company, chq, "bounced", null)).error);
            Assert.Equal("Posted", (string)(await Q($"SELECT Status FROM dbo.Receipts WHERE ID = {chq}"))!);
        }
        finally
        {
            await outer.RollbackAsync();
        }
        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(receiptsBefore, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.Receipts WHERE CompanyID = {Company}"))!);
    }

    // The cheque bounce now reopens the invoices through the helper the receipt reversal shares: it must still reverse the
    // clearing entry and the receipt's entry, turn the receipt Reversed and the cheque Bounced, and give back exactly what
    // the receipt had settled.
    [SkippableFact]
    public async Task On_local_DB2_a_cleared_cheque_that_bounces_reverses_both_entries_and_reopens_what_it_settled()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        Skip.If(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND Code = N'1106' AND IsPostable = 1 AND IsActive = 1") is null or DBNull, "no 1106 account");

        var customer = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Customers WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID"))!;
        var revenue = (int)(await LocalDb2.Scalar(conn, null, $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId WHERE a.CompanyID = {Company}
            AND t.Code = N'REV' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.RequireProject = 0 AND a.RequireCostCenter = 0 ORDER BY a.ID"))!;
        var bank = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND CashFlowCategory = N'Cash' AND IsPostable = 1 AND IsActive = 1 ORDER BY ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var journals = new LedgerRows(db, periods);
            var currency = Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional)));
            var ar = new ReceivableService(db, journals, Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, new Rounding3(),
                Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), Keys.Create());
            var cheques = new ChequeService(db, ar, journals, currency);
            async Task<object?> Q(string sql) => await LocalDb2.Scalar(conn, outer, sql);
            async Task<decimal> SettledOfCustomer() => (decimal)(await Q($@"SELECT ISNULL(SUM(a.ForeignAmount), 0) FROM dbo.ReceiptAllocations a
                JOIN dbo.SalesInvoices i ON i.ID = a.SalesInvoiceId WHERE a.CompanyID = {Company} AND i.CustomerId = {customer}"))!;

            var (iok, ierr, _) = await ar.CreateSalesInvoiceAsync(Company, customer, today, new() { new SalesLineInput { ItemDescription = "Cheque bounce test", Qty = 1, UnitPrice = 80m, RevenueAccountId = revenue } }, "CB test", null);
            Assert.True(iok, ierr);
            var settledBefore = await SettledOfCustomer();
            var (rok, rerr, rc) = await cheques.ReceiveAsync(Company, customer, today, 50m, "CB-" + Guid.NewGuid().ToString("N")[..8], today, "Test bank", null, null, null);
            Assert.True(rok, rerr);
            var settledAfterReceipt = await SettledOfCustomer();
            Assert.True(settledAfterReceipt > settledBefore);
            var chequeId = (int)(await Q($"SELECT ID FROM dbo.ReceiptCheques WHERE ReceiptID = {rc!.ID}"))!;
            var (cok, cerr) = await cheques.ClearAsync(Company, chequeId, bank, today, null);
            Assert.True(cok, cerr);
            var clearing = (int)(await Q($"SELECT ClearingEntryID FROM dbo.ReceiptCheques WHERE ID = {chequeId}"))!;
            var receiptJe = (int)(await Q($"SELECT JournalEntryId FROM dbo.Receipts WHERE ID = {rc.ID}"))!;
            var perInvoice = await AllocationsOf(Q, rc.ID);

            var (bok, berr) = await cheques.BounceAsync(Company, chequeId, "Returned unpaid", null);
            Assert.True(bok, berr);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.JournalEntries WHERE ID = {clearing}"))!);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.JournalEntries WHERE ID = {receiptJe}"))!);
            Assert.Equal("Reversed", (string)(await Q($"SELECT Status FROM dbo.Receipts WHERE ID = {rc.ID}"))!);
            Assert.Equal(ReceiptCheque.Bounced, (string)(await Q($"SELECT Status FROM dbo.ReceiptCheques WHERE ID = {chequeId}"))!);
            // exactly as before the move: one equal and opposite row per invoice, the originals kept
            var after = await AllocationsOf(Q, rc.ID);
            Assert.Equal(perInvoice.Count * 2, after.Count);
            foreach (var (inv, amount, arBase) in perInvoice)
                Assert.Contains(after, x => x.inv == inv && x.amount == -amount && x.arBase == -arBase);
            Assert.Equal(settledBefore, await SettledOfCustomer());
        }
        finally
        {
            await outer.RollbackAsync();
        }
    }

    private static async Task<List<(int inv, decimal amount, decimal arBase)>> AllocationsOf(Func<string, Task<object?>> q, int receipt)
    {
        var n = (int)(await q($"SELECT COUNT(*) FROM dbo.ReceiptAllocations WHERE ReceiptId = {receipt}"))!;
        var rows = new List<(int, decimal, decimal)>();
        for (var i = 0; i < n; i++)
        {
            var inv = (int)(await q($"SELECT SalesInvoiceId FROM dbo.ReceiptAllocations WHERE ReceiptId = {receipt} ORDER BY ID OFFSET {i} ROWS FETCH NEXT 1 ROWS ONLY"))!;
            var amount = (decimal)(await q($"SELECT ForeignAmount FROM dbo.ReceiptAllocations WHERE ReceiptId = {receipt} ORDER BY ID OFFSET {i} ROWS FETCH NEXT 1 ROWS ONLY"))!;
            var arBase = (decimal)(await q($"SELECT ArBase FROM dbo.ReceiptAllocations WHERE ReceiptId = {receipt} ORDER BY ID OFFSET {i} ROWS FETCH NEXT 1 ROWS ONLY"))!;
            rows.Add((inv, amount, arBase));
        }
        return rows;
    }

    private sealed class Rounding3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }
}
