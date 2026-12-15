using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// Every accounting GET must carry an AccPerm guard. Module "read" is open to everyone today, so a missing guard
	// fails nothing; the day read is narrowed, an unguarded screen would stay open and no one would notice. TARGET
	// found AccountMap and ChangeLog (item 20 / item 21) without one on 2026-12-15.
	//
	// The partial files (AccountingController.<Area>.cs) are fully guarded and must stay so. The original
	// AccountingController.cs predates the convention: its unguarded GETs are frozen below by name. The list may only
	// shrink. Adding a guard to one of them means deleting its name here, and a new unguarded GET fails the test.
	public class AccountingGetGuardTests
	{
		private static readonly string[] LegacyUnguarded =
		{
			"AiInsights", "Index", "Executive", "ChartOfAccounts", "JournalEntry", "SalesInvoiceDetail", "PrintInvoice",
			"PurchaseInvoiceDetail", "CustomerStatement", "MovementSummary", "VendorStatement", "Journals", "JournalsData",
			"CreateJournal", "TrialBalance", "CostCenters", "Periods", "Payroll", "PayrollDisbursement", "PayrollTaxSettings",
			"Payslips", "Payslip", "Customers", "CustomersData", "CustomersExport", "VendorsExport", "SalesInvoicesExport",
			"PurchaseInvoicesExport", "ReceiptsExport", "PaymentsExport", "JournalsExport", "CustomersSuggest", "SalesInvoices",
			"SalesInvoicesData", "NewSalesInvoice", "SalesReturns", "NewSalesReturn", "SalesReturnDetail", "Receipts",
			"ReceiptsData", "ArAging", "CustomerAnalytics", "CustomerAnalyticsExport", "Vendors", "VendorsData", "VendorsSuggest",
			"PurchaseInvoices", "PurchaseInvoicesData", "NewPurchaseInvoice", "PurchaseInvoicesForVendor",
			"PurchaseInvoiceLinesForCopy", "SalesInvoicesForCustomer", "SalesInvoiceLinesForCopy", "MatchReceipts",
			"PurchaseReturns", "NewPurchaseReturn", "PurchaseReturnDetail", "Payments", "PaymentsData", "ApAging",
			"BankAccounts", "CashBoxes", "Transfer", "Reconcile", "Reconciliations", "Ledger", "FixedAssets",
			"FixedAssetDetail", "MaintenanceDue", "AssetCategories", "DepreciationRuns", "DepreciationRunDetail", "TaxCodes",
			"VatReturns", "VatReturnDetail", "EtaStatus", "IncomeStatement", "BalanceSheet", "CashFlow", "YearEndClose",
			"InvoiceConversationMentions", "InvoiceConversation",
		};

		[Fact]
		public void Every_partial_GET_is_guarded_and_the_legacy_list_does_not_grow()
		{
			var all = UnguardedGets();
			Assert.True(all.Count > 0 || LegacyUnguarded.Length == 0);   // the scanner found the files at all

			var inPartials = all.Where(x => x.File != "AccountingController.cs").Select(x => x.File + "::" + x.Action).ToList();
			Assert.True(inPartials.Count == 0, "Unguarded accounting GET(s): " + string.Join(", ", inPartials) + ". Add [AccPerm(\"read\")].");

			var legacy = all.Where(x => x.File == "AccountingController.cs").Select(x => x.Action).ToList();
			var added = legacy.Except(LegacyUnguarded).ToList();
			Assert.True(added.Count == 0, "New unguarded GET(s) in AccountingController.cs: " + string.Join(", ", added) + ". Add [AccPerm(\"read\")].");
			var nowGuarded = LegacyUnguarded.Except(legacy).ToList();
			Assert.True(nowGuarded.Count == 0, "Now guarded, delete from LegacyUnguarded: " + string.Join(", ", nowGuarded));
		}

		[Fact]
		public void The_two_screens_TARGET_found_carry_the_read_guard()
		{
			var all = UnguardedGets();
			Assert.DoesNotContain(all, x => x.Action is "AccountMap" or "ChangeLog");
			Assert.Contains(Gets(), x => x.Action == "AccountMap");
			Assert.Contains(Gets(), x => x.Action == "ChangeLog");
		}

		private static List<(string File, string Action)> UnguardedGets() => Gets().Where(g => !g.Guarded).Select(g => (g.File, g.Action)).ToList();

		private static List<(string File, string Action, bool Guarded)> Gets()
		{
			var dir = Path.Combine(Root(), "CrossBuy", "Controllers");
			var res = new List<(string, string, bool)>();
			foreach (var path in Directory.GetFiles(dir, "AccountingController*.cs").OrderBy(p => p, StringComparer.Ordinal))
			{
				var lines = File.ReadAllLines(path);
				for (int i = 0; i < lines.Length; i++)
				{
					if (!Regex.IsMatch(lines[i], @"^\s*\[.*\bHttpGet\b")) continue;
					var block = new List<string> { lines[i] };
					for (int j = i - 1; j >= 0 && lines[j].TrimStart().StartsWith("["); j--) block.Add(lines[j]);
					int k = i + 1;
					for (; k < lines.Length && lines[k].TrimStart().StartsWith("["); k++) block.Add(lines[k]);
					var m = Regex.Match(lines[k], @"^\s*public\s+(?:async\s+)?[\w<>\[\],.? ]+?\s+(\w+)\s*\(");
					Assert.True(m.Success, "No action after [HttpGet] at " + Path.GetFileName(path) + ":" + (i + 1));
					res.Add((Path.GetFileName(path), m.Groups[1].Value, block.Any(b => b.Contains("AccPerm("))));
				}
			}
			return res;
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
