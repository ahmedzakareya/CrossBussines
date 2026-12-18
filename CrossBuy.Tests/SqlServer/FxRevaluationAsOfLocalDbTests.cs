using System.Globalization;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// GAPS §18 0.2 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// FX revaluation was not "as of" its date: AR/AP counted every posted invoice and every settlement whatever its date, and
// a foreign bank account was restated from BankAccount.ForeignBalance, written once when the card was created. Now the
// invoices and settlements are those on or before the date, the bank's foreign balance comes from its imported
// statement as of the date (an account without one is listed, not revalued), one revaluation stands per date, and the
// person who posts it is recorded. The journal writer is a recording stand-in: no entry is written.
[Collection(LocalDb2Collection.Name)]
public sealed class FxRevaluationAsOfLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_revaluation_counts_only_what_stood_on_its_date_and_runs_once_per_date()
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
        var tag = "ZZ-FX" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var postedJe = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.JournalEntries WHERE CompanyID = {Company} AND Status = N'Posted' ORDER BY ID"))!;
        var reversedJe = await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.JournalEntries WHERE CompanyID = {Company} AND Status = N'Reversed' ORDER BY ID") as int?;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var currency = new CurrencyService(db);
            var functional = await currency.GetFunctionalCurrencyIdAsync(Company, null);
            var foreignCur = await db.Currencies.AsNoTracking().Where(c => c.ID != functional).OrderBy(c => c.ID).Select(c => c.ID).FirstAsync();
            var control = await db.Customers.AsNoTracking().Where(c => c.CompanyID == Company).Select(c => c.ControlAccountId).FirstAsync();
            // §18 0.4: a document is revalued only when its entry records today's functional currency
            var bookedJe = await db.JournalEntries.AsNoTracking().Where(e => e.CompanyID == Company && e.FunctionalCurrencyId == functional).Select(e => e.ID).FirstAsync();

            // ---- AR: an invoice in March, a receipt and an invoice in April, the receipt reversed in May ----
            var cust = new Customer { CompanyID = Company, Name = tag, NameEn = tag, ControlAccountId = control, IsActive = true, CreatedAt = DateTime.UtcNow };
            db.Customers.Add(cust); await db.SaveChangesAsync();
            SalesInvoice Inv(string no, DateTime d, decimal total, decimal rate) => new()
            {
                CompanyID = Company, InvoiceNo = tag + no, InvoiceDate = d, CustomerId = cust.ID, CurrencyId = foreignCur,
                SubTotal = total, GrandTotal = total, ExchangeRate = rate, GrandTotalBase = total * rate, Status = "Posted", JournalEntryId = bookedJe, CreatedAt = DateTime.UtcNow,
            };
            var march = Inv("-1", new DateTime(2031, 3, 15), 1000m, 0.30m);
            var april = Inv("-2", new DateTime(2031, 4, 10), 500m, 0.31m);
            db.SalesInvoices.AddRange(march, april); await db.SaveChangesAsync();
            var receipt = new Receipt { CompanyID = Company, ReceiptNo = tag + "-R", ReceiptDate = new DateTime(2031, 4, 5), CustomerId = cust.ID, Amount = 400m, CurrencyId = foreignCur, ExchangeRate = 0.30m, AmountBase = 120m, CashAccountId = control, Status = "Posted", CreatedAt = DateTime.UtcNow };
            db.Receipts.Add(receipt); await db.SaveChangesAsync();
            db.ReceiptAllocations.Add(new ReceiptAllocation { CompanyID = Company, ReceiptId = receipt.ID, SalesInvoiceId = march.ID, ForeignAmount = 400m, InvoiceRate = 0.30m, ReceiptRate = 0.30m, ArBase = 120m, CreatedAt = new DateTime(2031, 4, 5) });
            // the counter row the receipt's reversal writes, on 2 May: the invoice is open again only from that day
            db.ReceiptAllocations.Add(new ReceiptAllocation { CompanyID = Company, ReceiptId = receipt.ID, SalesInvoiceId = march.ID, ForeignAmount = -400m, InvoiceRate = 0.30m, ReceiptRate = 0.30m, ArBase = -120m, CreatedAt = new DateTime(2031, 5, 2) });

            // ---- Bank: the card says 999 (set at creation); the statements say 700 at 31 March, +50 on 3 April, +25 on 20 April ----
            var bank = new BankAccount { CompanyID = Company, BankName = tag + "B", BankNameEn = tag + "B", CurrencyId = foreignCur, GlAccountId = control, ForeignBalance = 999m, IsActive = true, CreatedAt = DateTime.UtcNow };
            db.BankAccounts.Add(bank); await db.SaveChangesAsync();
            BankStatement Stmt(string n, DateTime from, DateTime to, decimal close) => new()
            {
                CompanyID = Company, BankAccountId = bank.ID, FileName = tag + n, FileHash = (tag + n).PadRight(64, '0')[..64],
                PeriodFrom = from, PeriodTo = to, OpeningBalance = 0m, ClosingBalance = close, LineCount = 1, CreatedAt = DateTime.UtcNow,
            };
            var s1 = Stmt("1", new DateTime(2031, 3, 1), new DateTime(2031, 3, 31), 700m);
            var s2 = Stmt("2", new DateTime(2031, 4, 1), new DateTime(2031, 4, 30), 775m);
            db.BankStatements.AddRange(s1, s2); await db.SaveChangesAsync();
            db.BankStatementLines.AddRange(
                new BankStatementLine { CompanyID = Company, BankStatementId = s1.ID, RowNo = 1, ValueDate = new DateTime(2031, 3, 20), Amount = 700m },
                new BankStatementLine { CompanyID = Company, BankStatementId = s2.ID, RowNo = 1, ValueDate = new DateTime(2031, 4, 3), Amount = 50m },
                new BankStatementLine { CompanyID = Company, BankStatementId = s2.ID, RowNo = 2, ValueDate = new DateTime(2031, 4, 20), Amount = 25m });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            // the journal writer records what it is asked to post and writes nothing
            var posted = new List<(JournalEntryInput input, int? user)>();
            var journals = D.Defaults<IJournalEntryService>.Create(("CreateAndPostAsync", a =>
            {
                posted.Add(((JournalEntryInput)a![0]!, (int?)a[1]));
                return Task.FromResult<(bool ok, string? error, JournalEntry? entry)>((true, null, new JournalEntry { ID = postedJe }));
            }));
            var reval = new FxRevaluationService(db, currency, journals);
            async Task<(FxRevalLine? ar, FxRevalLine? bank)> At(int y, int m, int d)
            {
                var p = await reval.PreviewAsync(Company, new DateTime(y, m, d), "Central");
                return (p.Lines.SingleOrDefault(l => l.PartyType == "AR" && l.Party == tag), p.Lines.SingleOrDefault(l => l.PartyType == "Bank" && l.Party == tag + "B"));
            }

            // (a) a run on its own date, with nothing after it: the same numbers as before the change
            var (ar, bk) = await At(2031, 4, 30);
            Assert.Equal(1100m, ar!.ForeignOutstanding);                       // 600 left on March + 500 April
            Assert.Equal(180m + 155m, ar.BookBase);
            Assert.Equal(775m, bk!.ForeignOutstanding);                       // the April statement's close, not the card's 999
            Assert.Equal(new DateTime(2031, 4, 30), bk.StatementTo);
            Assert.False(bk.NotRevalued);

            // (b) back-dated to 31 March: the April receipt and the April invoice did not exist yet
            (ar, bk) = await At(2031, 3, 31);
            Assert.Equal(1000m, ar!.ForeignOutstanding);
            Assert.Equal(300m, ar.BookBase);
            // (c) the bank from the statement ending that day; the April lines are left out
            Assert.Equal(700m, bk!.ForeignOutstanding);
            Assert.Equal(new DateTime(2031, 3, 31), bk.StatementTo);

            // mid-April: the statement ending 31 March plus the 3 April line only
            (_, bk) = await At(2031, 4, 10);
            Assert.Equal(750m, bk!.ForeignOutstanding);

            // after the receipt's reversal on 2 May the settlement is gone
            (ar, _) = await At(2031, 5, 31);
            Assert.Equal(1500m, ar!.ForeignOutstanding);

            // no statement on or before the date: listed as not revalued, nothing to post for it
            (_, bk) = await At(2031, 3, 30);
            Assert.True(bk!.NotRevalued);
            Assert.Equal(0m, bk.Diff);

            // ---- posting from the screen records who posted, labels the bank line as a bank, and runs once per date ----
            CurrencyController Screen()
            {
                var http = new DefaultHttpContext();
                return new CurrencyController(db, currency, reval, D.Keys.Create(),
                    D.Defaults<CrossBuy.BL.Platform.IRequestCompanyResolver>.Create(("ResolveAsync", _ => Task.FromResult(new CrossBuy.BL.Platform.CompanyResolution { Ok = true, CompanyId = Company }))),
                    D.Defaults<IAccountingAccessService>.Create(("CurrentEmployeeId", _ => (int?)4242)))
                {
                    ControllerContext = new ControllerContext { HttpContext = http },
                    TempData = new TempDataDictionary(http, D.Defaults<ITempDataProvider>.Create()),
                };
            }
            var first = Screen();
            await first.PostRevaluation(new DateTime(2031, 4, 30), "Central");
            Assert.Null(first.TempData["AccErr"]);
            Assert.Equal(2, posted.Count);                                     // the revaluation and its next-day reversal
            Assert.All(posted, p => Assert.Equal(4242, p.user));
            var lines = posted[0].input.Lines;
            Assert.Contains(lines, l => l.Description == $"Revaluation of bank account {tag}B");
            Assert.DoesNotContain(lines, l => l.Description == $"Revaluation of receivables for {tag}B");
            Assert.Contains(lines, l => l.Description == $"Revaluation of receivables for {tag}");
            var run = await db.FxRevaluationRuns.AsNoTracking().SingleAsync(r => r.CompanyID == Company && r.AsOfDate == new DateTime(2031, 4, 30));
            Assert.Equal("4242", run.CreatedBy);

            // (d) a second run for the same date is refused while the first one stands
            var second = Screen();
            await second.PostRevaluation(new DateTime(2031, 4, 30), "Central");
            Assert.StartsWith("A revaluation is already posted for 2031-04-30", (string)second.TempData["AccErr"]!);
            Assert.Equal(2, posted.Count);
            Assert.Equal(1, await db.FxRevaluationRuns.CountAsync(r => r.CompanyID == Company && r.AsOfDate == new DateTime(2031, 4, 30)));

            // a run whose entry has been reversed no longer stands: the date may be revalued again
            if (reversedJe is int rj)
            {
                db.FxRevaluationRuns.Add(new FxRevaluationRun { CompanyID = Company, AsOfDate = new DateTime(2031, 5, 31), RateType = "Central", Status = "Posted", JournalEntryId = rj, ReversalEntryId = rj, CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
                var again = await reval.PostAsync(Company, new DateTime(2031, 5, 31), "Central", "4242");
                Assert.True(again.ok, again.error);
            }
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var check = new SqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, $"SELECT COUNT(*) FROM dbo.Customers WHERE Name = N'{tag}'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, "SELECT COUNT(*) FROM dbo.FxRevaluationRuns WHERE AsOfDate >= '2031-01-01'"))!);
    }
}
