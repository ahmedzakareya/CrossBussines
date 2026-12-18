using System.Globalization;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// GAPS §18 0.4 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// (A) A cheque receipt posts at once, so a post-dated cheque in hand lowered the outstanding and the credit block let a
//     customer paying in cheques buy without limit. The block now adds the cheques not cleared yet.
// (B) The cash forecast left cheques on no date: a receipt cheque in 1106 and an issued cheque in cheques-payable are
//     neither cash nor open items. They are now placed on their due dates unless that account is counted as cash.
// (C) The revaluation invented a base for a document with no stored rate ("?? 1") and revalued legacy documents at
//     whatever rate they carry. Such documents are now listed with their number and left out of the posting.
[Collection(LocalDb2Collection.Name)]
public sealed class ChequeExposureLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_uncleared_cheques_count_against_credit_sit_on_their_due_dates_and_unbooked_documents_are_not_revalued()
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
        var tag = "ZZ-CQ" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var currency = new CurrencyService(db);
            var functional = await currency.GetFunctionalCurrencyIdAsync(Company, null);
            var control = await db.Customers.AsNoTracking().Where(c => c.CompanyID == Company).Select(c => c.ControlAccountId).FirstAsync();
            var holding = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == Company && a.Code == ChequeService.HoldingAccountCode).Select(a => a.ID).FirstAsync();
            var revenue = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == Company && a.Code.StartsWith("4") && a.IsPostable && a.IsActive).Select(a => a.ID).FirstAsync();

            // ---- (A) limit 1,000; an invoice of 600 paid by a cheque of 600 still in hand ----
            var cust = new Customer { CompanyID = Company, Name = tag, NameEn = tag, ControlAccountId = control, CreditLimit = 1000m, IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Customers.Add(cust); await db.SaveChangesAsync();
            db.SalesInvoices.Add(new SalesInvoice { CompanyID = Company, InvoiceNo = tag + "-1", InvoiceDate = new DateTime(2031, 7, 1), CustomerId = cust.ID, CurrencyId = functional, SubTotal = 600m, GrandTotal = 600m, ExchangeRate = 1m, GrandTotalBase = 600m, Status = "Posted", CreatedAt = DateTime.UtcNow });
            var receipt = new Receipt { CompanyID = Company, ReceiptNo = tag + "-R", ReceiptDate = new DateTime(2031, 7, 2), CustomerId = cust.ID, Amount = 600m, AmountBase = 600m, CurrencyId = functional, ExchangeRate = 1m, Method = "Cheque", CashAccountId = holding, Status = "Posted", CreatedAt = DateTime.UtcNow };
            db.Receipts.Add(receipt); await db.SaveChangesAsync();
            var cheque = new ReceiptCheque { CompanyID = Company, ReceiptID = receipt.ID, ChequeNo = tag, DueDate = new DateTime(2031, 12, 31), Bank = tag };
            db.ReceiptCheques.Add(cheque); await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var ar = new ReceivableService(db, D.Defaults<IJournalEntryService>.Create(), D.Defaults<IStockService>.Create(), D.Defaults<INotificationService>.Create(),
                currency, new CurrencyRounding(db, currency, D.Keys.Create()), D.Defaults<CrossBuy.BL.Platform.IBusinessEventService>.Create(), D.Keys.Create());
            var line = new List<SalesLineInput> { new() { ItemDescription = tag, Qty = 1, UnitPrice = 600m, RevenueAccountId = revenue } };
            Assert.Equal(0m, await ar.CustomerOutstandingAsync(Company, cust.ID));          // the AR balance itself is unchanged
            var (ok1, err1, _) = await ar.CreateSalesInvoiceAsync(Company, cust.ID, new DateTime(2031, 7, 3), line, null, null);
            Assert.False(ok1);
            Assert.StartsWith("Credit limit exceeded: the current outstanding 0.00 + uncleared cheques 600.00 + this invoice 600.00 = 1,200.00", err1);

            // once the cheque has cleared, the same invoice passes the credit block (the stand-in writer then stops it)
            var c = await db.ReceiptCheques.FirstAsync(x => x.ID == cheque.ID);
            c.Status = ReceiptCheque.Cleared; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var (_, err2, _) = await ar.CreateSalesInvoiceAsync(Company, cust.ID, new DateTime(2031, 7, 3), line, null, null);
            Assert.False((err2 ?? "").StartsWith("Credit limit exceeded"), err2);
            var c2 = await db.ReceiptCheques.FirstAsync(x => x.ID == cheque.ID);
            c2.Status = ReceiptCheque.InHand; await db.SaveChangesAsync(); db.ChangeTracker.Clear();

            // ---- (B) the forecast's cheques: on their due dates, unless the account is counted as cash ----
            var bankCard = await db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == Company).Select(b => b.ID).FirstAsync();
            var payable = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == Company && a.Code == "2106").Select(a => a.ID).FirstAsync();
            // a direct cheque (no supplier): CK_IssuedCheques_Payee wants the account it pays instead
            var expense = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == Company && a.Code.StartsWith("5") && a.IsActive).OrderBy(a => a.Code).Select(a => a.ID).FirstAsync();
            db.IssuedCheques.Add(new IssuedCheque { CompanyID = Company, ChequeNo = tag, BankAccountId = bankCard, PayeeName = tag, Amount = 701.75m, IssueDate = new DateTime(2031, 7, 5), DueDate = new DateTime(2031, 8, 20), Status = IssuedChequeStatuses.Outstanding, PayableAccountId = payable, DebitAccountId = expense });
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var none = Array.Empty<int>();
            var flows = await AiInsightsService.ChequeFlowsAsync(db, Company, none);
            Assert.Contains((new DateTime(2031, 12, 31), 600m), flows.inflows);
            Assert.Contains((new DateTime(2031, 8, 20), 701.75m), flows.outflows);
            var holdingIsCash = await AiInsightsService.ChequeFlowsAsync(db, Company, new[] { holding });
            Assert.DoesNotContain((new DateTime(2031, 12, 31), 600m), holdingIsCash.inflows);
            var payableIsCash = await AiInsightsService.ChequeFlowsAsync(db, Company, new[] { payable });
            Assert.DoesNotContain((new DateTime(2031, 8, 20), 701.75m), payableIsCash.outflows);

            // ---- (C) revaluation: documents without an honest booked rate are listed and left out ----
            var foreignCur = await db.Currencies.AsNoTracking().Where(x => x.ID != functional).OrderBy(x => x.ID).Select(x => x.ID).FirstAsync();
            var bookedJe = await db.JournalEntries.AsNoTracking().Where(e => e.CompanyID == Company && e.FunctionalCurrencyId == functional).Select(e => e.ID).FirstAsync();
            var odd = new Customer { CompanyID = Company, Name = tag + "A", NameEn = tag + "A", ControlAccountId = control, IsActive = true, CreatedAt = DateTime.UtcNow };
            var good = new Customer { CompanyID = Company, Name = tag + "B", NameEn = tag + "B", ControlAccountId = control, IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Customers.AddRange(odd, good); await db.SaveChangesAsync();
            SalesInvoice F(Customer who, string no, decimal? rate, int? je) => new()
            {
                CompanyID = Company, InvoiceNo = tag + no, InvoiceDate = new DateTime(2031, 7, 10), CustomerId = who.ID, CurrencyId = foreignCur,
                SubTotal = 100m, GrandTotal = 100m, ExchangeRate = rate, GrandTotalBase = 100m * (rate ?? 1m), Status = "Posted", JournalEntryId = je, CreatedAt = DateTime.UtcNow,
            };
            db.SalesInvoices.AddRange(F(odd, "-NR", null, bookedJe), F(odd, "-R1", 1m, bookedJe), F(odd, "-LG", 0.3m, null), F(good, "-OK", 0.3m, bookedJe));
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();

            var posted = new List<JournalEntryInput>();
            var anyJe = bookedJe;
            var journals = D.Defaults<IJournalEntryService>.Create(("CreateAndPostAsync", a =>
            {
                posted.Add((JournalEntryInput)a![0]!);
                return Task.FromResult<(bool ok, string? error, JournalEntry? entry)>((true, null, new JournalEntry { ID = anyJe }));
            }));
            var reval = new FxRevaluationService(db, currency, journals);
            var p = await reval.PreviewAsync(Company, new DateTime(2031, 7, 31), "Central");
            string? Why(string no) => p.Excluded.SingleOrDefault(x => x.DocumentNo == tag + no)?.Reason;
            Assert.Equal(FxRevalExcluded.NoRate, Why("-NR"));
            Assert.Equal(FxRevalExcluded.NoRate, Why("-R1"));
            Assert.Equal(FxRevalExcluded.NoBookingCurrency, Why("-LG"));
            Assert.Null(Why("-OK"));
            Assert.Equal(100m, p.Excluded.Single(x => x.DocumentNo == tag + "-LG").ForeignOutstanding);
            Assert.DoesNotContain(p.Lines, l => l.Party == tag + "A");
            var ok = Assert.Single(p.Lines, l => l.Party == tag + "B");
            Assert.Equal(30m, ok.BookBase);

            var (posts, perr, _) = await reval.PostAsync(Company, new DateTime(2031, 7, 31), "Central", "4242");
            Assert.True(posts, perr);
            Assert.DoesNotContain(posted[0].Lines, l => (l.Description ?? "").EndsWith(tag + "A"));
            Assert.Contains(posted[0].Lines, l => l.Description == $"Revaluation of receivables for {tag}B");
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var check = new SqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, $"SELECT COUNT(*) FROM dbo.Customers WHERE Name LIKE N'{tag}%'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, $"SELECT COUNT(*) FROM dbo.IssuedCheques WHERE ChequeNo = N'{tag}'"))!);
    }
}
