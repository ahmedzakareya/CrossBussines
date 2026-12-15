using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
    // ==========================================================================================
    // A DEV TEST THAT POSTS AN INVOICE AND THEN DELETES IT MUST ALSO UNDO THE INVOICE'S OWN ENTRY.
    //
    // purchase-default-location-test (DevSeedController) posted a purchase invoice, collected the
    // entry ids to reverse FROM ITS STOCK MOVEMENTS, then deleted the invoice row. The invoice's own
    // entry (Dr inventory / Cr AP) sits on no movement, so it was never reversed: it stayed Posted
    // with no document behind it, and ap_sub has read +50 on every integrity run since 2026-10-14.
    //
    // DB-free: the rule is checked on the source. Each endpoint of DevSeedController is one segment
    // (split at its [Http...] attribute). A segment that POSTS an invoice through the real service
    // and DELETES invoice rows must read that invoice's JournalEntryId somewhere, to reverse it or
    // remove it with the row. Comments are stripped so a comment cannot satisfy the rule.
    // ==========================================================================================
    public class DevSeedTeardownLedgerTests
    {
        private static string DevSeedCode()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "Program.cs"))) dir = dir.Parent;
            Assert.NotNull(dir);
            var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "CrossBuy", "Controllers", "Api", "DevSeedController.cs"));
            return string.Join("\n", lines.Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
        }

        private static IEnumerable<string> Endpoints(string code) =>
            Regex.Split(code, @"(?=\[Http(Get|Post)\()").Where(s => s.StartsWith("[Http", StringComparison.Ordinal));

        private static string Name(string segment) => Regex.Match(segment, "\\[Http(Get|Post)\\(\"([^\"]+)\"").Groups[2].Value;

        public static TheoryData<string, string, string> Kinds => new()
        {
            // posts through …, deletes rows of …, and must then read <document>.JournalEntryId
            { "CreatePurchaseInvoiceAsync", "PurchaseInvoices", "PurchaseInvoices" },
            { "CreateSalesInvoiceAsync", "SalesInvoices", "SalesInvoices" },
        };

        [Theory]
        [MemberData(nameof(Kinds))]
        public void An_endpoint_that_posts_and_deletes_an_invoice_handles_its_own_entry(string create, string table, string doc)
        {
            var deletes = new Regex($@"_db\.{table}\.(Remove|RemoveRange)\(|_db\.{table}\.Where\([^;]*\)\.ExecuteDelete");
            // the invoice's entry read through a variable (inv.JournalEntryId), straight off the table, or found
            // by its source (JournalEntries.Where(... SourceType == "SalesInvoice" ...), as crm-test-creditlimit does)
            string sourceType = doc.TrimEnd('s');
            var readsEntry = new Regex($@"\b(inv|invoice|pi|si|ainv|sinv)\w*\??\.JournalEntryId\b|_db\.{doc}[^;]*\.JournalEntryId\b"
                + $@"|_db\.JournalEntries\.Where\([^;]*SourceType == ""{sourceType}""");

            var offenders = Endpoints(DevSeedCode())
                .Where(s => s.Contains(create, StringComparison.Ordinal) && deletes.IsMatch(s) && !readsEntry.IsMatch(s))
                .Select(Name).ToList();

            Assert.True(offenders.Count == 0,
                $"These dev endpoints post through {create} and delete {table} rows without touching the invoice's own entry: "
                + string.Join(", ", offenders));
        }

        [Fact]
        public void Purchase_default_location_test_reverses_the_invoice_entry_before_deleting_the_invoice()
        {
            var seg = Endpoints(DevSeedCode()).Single(s => Name(s) == "purchase-default-location-test");
            int fin = seg.IndexOf("finally", StringComparison.Ordinal);
            Assert.True(fin > 0, "the endpoint has no finally block");
            var cleanup = seg[fin..];

            int readEntry = cleanup.IndexOf(".Select(i => i.JournalEntryId)", StringComparison.Ordinal);
            int reverse = cleanup.IndexOf("ReverseAsync(", StringComparison.Ordinal);
            int delete = cleanup.IndexOf("_db.PurchaseInvoices.Remove(", StringComparison.Ordinal);
            Assert.True(readEntry > 0, "the cleanup never reads the invoice's JournalEntryId");
            Assert.True(readEntry < reverse && reverse < delete, "the entry must be collected, then reversed, before the invoice row is deleted");
        }
    }
}
