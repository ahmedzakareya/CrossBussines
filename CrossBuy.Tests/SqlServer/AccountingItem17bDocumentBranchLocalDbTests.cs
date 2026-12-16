using System.Reflection;
using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// ACCOUNTING item 17b on the developer's own local CrossBuyDB2 (SQL-103 applied), over ONE connection inside an outer
// transaction that is ALWAYS rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine
// or database. The REAL ReceivableService and PayableService write the documents; the journal writer is the shared
// stand-in (LedgerRows), because those services are its callers and what is proved is what they hand it: the branch.
[Collection(LocalDb2Collection.Name)]
public sealed class AccountingItem17bDocumentBranchLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_invoices_receipts_and_payments_keep_their_branch_through_edits_and_returns_and_refuse_another_company()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        Assert.NotNull(await LocalDb2.Scalar(conn, null, "SELECT COL_LENGTH('dbo.SalesInvoices','BranchId')"));

        // what company 1 offers: its own branch and another company's, a customer and a supplier, plain revenue/expense
        // accounts (no project or cost centre needed), a cash account, and an open period this year
        var own = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Branches WHERE CompanyID = {Company} ORDER BY ID"))!;
        var foreign = await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Branches WHERE CompanyID <> {Company} ORDER BY ID");
        Skip.If(foreign is null or DBNull, "no branch of another company to refuse");
        var customer = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Customers WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID"))!;
        var vendor = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Vendors WHERE CompanyID = {Company} AND ControlAccountId IS NOT NULL ORDER BY ID"))!;
        string Plain(string type) => $@"SELECT TOP 1 a.ID FROM dbo.Accounts a JOIN dbo.AccountTypes t ON t.ID = a.AccountTypeId WHERE a.CompanyID = {Company}
            AND t.Code = N'{type}' AND a.IsPostable = 1 AND a.IsActive = 1 AND a.RequireProject = 0 AND a.RequireCostCenter = 0 ORDER BY a.ID";
        var revenue = (int)(await LocalDb2.Scalar(conn, null, Plain("REV")))!;
        var expense = (int)(await LocalDb2.Scalar(conn, null, Plain("EXP")))!;
        var cash = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Accounts WHERE CompanyID = {Company} AND CashFlowCategory = N'Cash' AND IsPostable = 1 AND IsActive = 1 ORDER BY ID"))!;
        var functional = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CurrencyId FROM dbo.JournalEntries WHERE CompanyID = {Company} ORDER BY ID DESC"))!;
        var periods = await LocalDb2.PeriodIdsAsync(conn, Company);
        var today = DateTime.Today;
        Skip.If(!periods.ContainsKey((today.Year, today.Month)), "no open period of company 1 covers this month");

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        await using var db = LocalDb2.Ctx(conn, outer, Company);
        var journals = new LedgerRows(db, periods);
        var currency = Defaults<ICurrencyService>.Create(("GetFunctionalCurrencyIdAsync", _ => Task.FromResult(functional)));
        var rounding = new Fixed3();
        var ar = new ReceivableService(db, journals, Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, rounding,
            Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), Keys.Create());
        var ap = new PayableService(db, journals, Defaults<IStockService>.Create(), Defaults<INotificationService>.Create(), currency, rounding,
            Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create());

        async Task Branch(string table, int id, int? expected)
        {
            var stored = await LocalDb2.Scalar(conn, outer, $"SELECT BranchId FROM dbo.{table} WHERE ID = {id}");
            Assert.Equal(expected, stored is DBNull ? null : (int?)stored);
            var je = (int)(await LocalDb2.Scalar(conn, outer, $"SELECT JournalEntryId FROM dbo.{table} WHERE ID = {id}"))!;
            Assert.Equal(expected, await LocalDb2.Scalar(conn, outer, $"SELECT BranchId FROM dbo.JournalEntries WHERE ID = {je}") is int b ? b : null);
            var wrongLines = (int)(await LocalDb2.Scalar(conn, outer,
                $"SELECT COUNT(*) FROM dbo.JournalEntryLines WHERE JournalEntryId = {je} AND ISNULL(BranchId, -1) <> {expected ?? -1}"))!;
            Assert.Equal(0, wrongLines);
        }
        List<SalesLineInput> Sale(decimal price) => new() { new SalesLineInput { ItemDescription = "Item 17b service", Qty = 1, UnitPrice = price, RevenueAccountId = revenue } };
        List<PurchaseLineInput> Buy(decimal price) => new() { new PurchaseLineInput { ItemDescription = "Item 17b expense", Qty = 1, UnitPrice = price, ExpenseAccountId = expense } };
        var invoicesBefore = (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.SalesInvoices WHERE CompanyID = {Company}"))!;

        // another company's branch: refused, in words, before anything is written - on all four documents
        var (fok, ferr, _) = await ar.CreateSalesInvoiceAsync(Company, customer, today, Sale(100m), null, null, null, null, null, null, (int)foreign);
        Assert.False(fok); Assert.Equal(DocumentBranch.Refusal, ferr);
        Assert.Equal(invoicesBefore, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.SalesInvoices WHERE CompanyID = {Company}"))!);
        Assert.Equal((false, DocumentBranch.Refusal), await ar.CreateReceiptAsync(Company, customer, today, 10m, "Cash", cash, null, null, null, null, null, null, (int)foreign));
        var (pfok, pferr, _) = await ap.CreatePurchaseInvoiceAsync(Company, vendor, today, Buy(50m), null, null, null, null, null, (int)foreign);
        Assert.False(pfok); Assert.Equal(DocumentBranch.Refusal, pferr);
        Assert.Equal((false, DocumentBranch.Refusal), await ap.CreatePaymentAsync(Company, vendor, today, 10m, "Cash", cash, null, null, 0m, null, null, null, (int)foreign));

        // a sales invoice in its own branch: the document, its entry and every line of it
        var (ok, err, inv) = await ar.CreateSalesInvoiceAsync(Company, customer, today, Sale(100m), "17b", null, null, null, null, null, own);
        Assert.True(ok, err);
        await Branch("SalesInvoices", inv!.ID, own);

        // an edit that names no branch keeps the one it has; an edit that names one moves it (and back)
        var (eok, eerr, _) = await ar.EditSalesInvoiceAsync(Company, inv.ID, customer, today, Sale(120m), "17b edited", null);
        Assert.True(eok, eerr);
        await Branch("SalesInvoices", inv.ID, own);
        (eok, eerr, _) = await ar.EditSalesInvoiceAsync(Company, inv.ID, customer, today, Sale(130m), "17b no branch", null, null, null, null, null);
        Assert.True(eok, eerr);
        await Branch("SalesInvoices", inv.ID, null);
        (eok, eerr, _) = await ar.EditSalesInvoiceAsync(Company, inv.ID, customer, today, Sale(140m), "17b own again", null, null, null, null, own);
        Assert.True(eok, eerr);
        await Branch("SalesInvoices", inv.ID, own);
        (eok, eerr, _) = await ar.EditSalesInvoiceAsync(Company, inv.ID, customer, today, Sale(150m), "17b foreign", null, null, null, null, (int)foreign);
        Assert.False(eok); Assert.Equal(DocumentBranch.Refusal, eerr);

        // a credit note carries the branch of the invoice it returns
        var (rok, rerr, ret) = await ar.CreateSalesReturnAsync(Company, customer, inv.ID, today, Sale(20m), "17b return", null);
        Assert.True(rok, rerr);
        Assert.Equal((int?)own, await LocalDb2.Scalar(conn, outer, $"SELECT j.BranchId FROM dbo.SalesReturns r JOIN dbo.JournalEntries j ON j.ID = r.JournalEntryId WHERE r.ID = {ret!.ID}") is int rb ? rb : null);

        // a receipt in its own branch
        Assert.Equal((true, (string?)null), await ar.CreateReceiptAsync(Company, customer, today, 10m, "Cash", cash, "17b receipt", null, null, null, null, null, own));
        var rc = (int)(await LocalDb2.Scalar(conn, outer, $"SELECT MAX(ID) FROM dbo.Receipts WHERE CompanyID = {Company} AND CustomerId = {customer}"))!;
        await Branch("Receipts", rc, own);

        // a purchase invoice and a payment in their own branch; the purchase edit without a branch keeps it
        var (pok, perr, pinv) = await ap.CreatePurchaseInvoiceAsync(Company, vendor, today, Buy(50m), "17b", null, null, null, null, own);
        Assert.True(pok, perr);
        await Branch("PurchaseInvoices", pinv!.ID, own);
        var (peok, peerr, _) = await ap.EditPurchaseInvoiceAsync(Company, pinv.ID, vendor, today, Buy(60m), "17b edited", null);
        Assert.True(peok, peerr);
        await Branch("PurchaseInvoices", pinv.ID, own);
        Assert.Equal((true, (string?)null), await ap.CreatePaymentAsync(Company, vendor, today, 10m, "Cash", cash, "17b payment", null, 0m, null, null, null, own));
        var pay = (int)(await LocalDb2.Scalar(conn, outer, $"SELECT MAX(ID) FROM dbo.Payments WHERE CompanyID = {Company} AND VendorId = {vendor}"))!;
        await Branch("Payments", pay, own);

        // the old signatures still mean "no branch"
        var (nok, nerr, ninv) = await ar.CreateSalesInvoiceAsync(Company, customer, today, Sale(5m), "17b none", null);
        Assert.True(nok, nerr);
        await Branch("SalesInvoices", ninv!.ID, null);

        await outer.RollbackAsync();
        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(invoicesBefore, (int)(await LocalDb2.Scalar(fresh, null, $"SELECT COUNT(*) FROM dbo.SalesInvoices WHERE CompanyID = {Company}"))!);
    }

    private sealed class Fixed3 : ICurrencyRounding
    {
        public Task<int> DecimalsAsync(int companyId, int? currencyId, int? branchId = null) => Task.FromResult(3);
        public Task<decimal> RoundAsync(int companyId, decimal value, int? currencyId, int? branchId = null) => Task.FromResult(Math.Round(value, 3, MidpointRounding.AwayFromZero));
    }

    /// A stand-in that answers every call with an empty result, unless told otherwise by method name. These services reach
    /// it only on paths this test does not take (a foreign currency, a stock line, a stale rate) or for fire-and-forget calls.
    public class Defaults<T> : DispatchProxy where T : class
    {
        private readonly Dictionary<string, Func<object?[]?, object?>> _on = new();
        public static T Create(params (string Method, Func<object?[]?, object?> Answer)[] answers)
        {
            var p = Create<T, Defaults<T>>();
            foreach (var (m, a) in answers) ((Defaults<T>)(object)p)._on[m] = a;
            return p;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (_on.TryGetValue(method!.Name, out var answer)) return answer(args);
            var rt = method.ReturnType;
            if (rt == typeof(Task)) return Task.CompletedTask;
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var t = rt.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(t).Invoke(null, new[] { t.IsValueType ? Activator.CreateInstance(t) : null });
            }
            return rt.IsValueType && rt != typeof(void) ? Activator.CreateInstance(rt) : null;
        }
    }

    /// The localizer answers with the key itself (the English text), as the resources do for English.
    public class Keys : DispatchProxy
    {
        public static IStringLocalizer<CrossBuy.SharedResources> Create() => Create<IStringLocalizer<CrossBuy.SharedResources>, Keys>();
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var name = (string)args![0]!;
            return method!.Name == "get_Item" ? new LocalizedString(name, args.Length > 1 && args[1] is object[] a ? string.Format(name, a) : name) : null;
        }
    }
}
