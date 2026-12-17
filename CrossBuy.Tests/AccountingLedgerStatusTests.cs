using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// A balance over journal lines counts Posted AND Reversed entries (LedgerStatus). Taking Posted alone keeps every
	// reversing entry and drops the original it cancels: 1102 read -874,784.729 on the account-map screen against the
	// ledger's -18,742.179 (2026-12-15). TARGET then found the same shape in two HR balances.
	//
	// The inventory below names every production method that reads JournalEntryLines and mentions "Posted" without
	// "Reversed", keyed on file::method, each with a verdict and the reason. A new one fails until someone classifies it;
	// a stale one fails until it is removed. The scan is coarse on purpose (any "Posted" in the method), so some entries
	// are document statuses, not journal filters: they are named as such rather than silently skipped.
	//
	// Two scans, unioned. Per method: a "Posted" anywhere in the method. Per statement (split on ';'): a statement that
	// touches JournalEntryLines/JournalEntries and says "Posted" without "Reversed". The method scan alone missed a method
	// holding one right query and one wrong one (TARGET); the statement scan alone misses a status filter kept in a
	// separate statement. Together they found AiInsightsService.ForecastCashflowAsync, which the method scan had hidden (fixed by the AI tab, 83f7c719).
	//
	// The tree is shared by several tabs and this reads the files on disk. An entry whose verdict is "same bug, not this
	// tab's" may therefore be ABSENT while another tab's fix is in flight; every other entry must match exactly.
	public class AccountingLedgerStatusTests
	{
		private static readonly Dictionary<string, string> KnownPostedOnly = new(StringComparer.Ordinal)
		{
			["BL/AccountingPostingService.cs::AccruedAsync"] = "per document: asks whether one payroll period's own entry is posted, not a balance",
			["BL/AccountingDashboardService.cs::BuildAsync"] = "by design: the posted-entries tile counts entries in status Posted; a count, not a balance",
			["BL/Construction/ConstructionFinancialSourceService.cs::GetAsync"] = "per document: finds each purchase invoice's own posted entry, not a balance",
			["Controllers/Api/AccountingApiController.cs::Summary"] = "by design: the recent-entries list shows Posted entries; a list, not a balance",
			["BL/AiInsightsService.cs::ScanJournalAnomaliesAsync"] = "by design: a duplicate-posting detector keyed on lines, where a reversal differs from its original; changing it changes the detector",
			["BL/BankStatementService.cs::AvailableLedgerQuery"] = "by design: the lines still open for bank matching, a list not a balance; it excludes originals that were reversed",
			["BL/Construction/ConstructionConsumptionWorkspace.cs::ReadAsync"] = "per document: proves one stock movement's own entry is posted, not a balance",
			["BL/Construction/ConstructionMaterialConsumptionService.cs::Load"] = "per document: proves one stock movement's own entry is posted, not a balance",
			["BL/Construction/ConstructionReceiptWitness.cs::ProvenAsync"] = "per document: reads the entries of the receipts being proven, not a balance",
			["BL/Construction/ConstructionUnbilledReceiptWitness.cs::ReadAsync"] = "per document: proves one receipt's own entry is posted, not a balance",
			["BL/GlBudgetService.cs::OverBudgetForEntryAsync"] = "per document: reads one entry's own lines; \"Posted\" is not a balance filter here",
			["BL/IntegrityCheckService.cs::RunAsync"] = "not a journal filter: \"Posted\" is the document status; the GL side goes through GlNetAsync (Posted + Reversed)",
			["BL/LeaseService.cs::GetAsync"] = "per document: one lease's own entries (SourceType Lease, SourceId) still standing; a reversed original drops out with its mirror (SourceType Reversal), so the pair nets as in the ledger",
			["BL/OpeningBalanceService.cs::VerifyAsync"] = "not a journal filter: \"Posted\" is the document status; the trial-balance sums need none",
			["BL/ReceivableService.cs::EditSalesReturnAsync"] = "not a journal filter: \"Posted\" is the return's own status; the project is read from that return's one entry by its id, not a balance",
		};

		[Fact]
		public void The_ledger_statuses_are_posted_and_reversed_and_nothing_else()
		{
			Assert.Equal(new[] { "Posted", "Reversed" }, LedgerStatus.Effective);
			var f = LedgerStatus.IsEffective.Compile();
			Assert.True(f(new JournalEntry { Status = "Posted" }));
			Assert.True(f(new JournalEntry { Status = "Reversed" }));
			Assert.False(f(new JournalEntry { Status = "Draft" }));
			Assert.False(f(new JournalEntry { Status = "Submitted" }));
			Assert.False(f(new JournalEntry { Status = "Cancelled" }));
		}

		// The general ledger and the integrity check are where a wrong set is caught at once (the trial balance must
		// balance), so the helper must agree with them.
		[Fact]
		public void The_helper_agrees_with_the_general_ledger_and_the_integrity_check()
		{
			const string clause = "(e.Status == \"Posted\" || e.Status == \"Reversed\")";
			Assert.Contains(clause, Src("BL", "GeneralLedgerService.cs"));
			Assert.Contains(clause, Src("BL", "IntegrityCheckService.cs"));
			Assert.Contains("e => e.Status == Posted || e.Status == Reversed", Src("BL", "LedgerStatus.cs"));
		}

		[Theory]
		[InlineData("BL/AccountMap.cs", "BalanceAsync")]
		[InlineData("BL/Hr/HrGratuityProvision.cs", "PreviewAsync")]
		[InlineData("BL/LeaveAccrualService.cs", "ProvisionPreviewAsync")]
		// TARGET's sweep, measured before the fix (local): only project advances (2104) differed today, 638,750.00 shown
		// against 625,000.00 in the ledger; the others agreed because nothing in them had been reversed yet.
		[InlineData("BL/ContractService.cs", "GetSummaryAsync")]
		[InlineData("BL/ContractService.cs", "SubRetentionBalanceAsync")]
		[InlineData("BL/ProjectBudgetService.cs", "GetBudgetVsActualAsync")]
		[InlineData("Controllers/ProjectController.cs", "Advance")]
		[InlineData("Controllers/ProjectController.cs", "RetentionRelease")]
		[InlineData("Controllers/ProjectController.cs", "SubRetentionRelease")]
		// this one had NO status filter at all, so a draft counted in the bank's carrying value
		[InlineData("BL/FxRevaluationService.cs", "PreviewAsync")]
		public void The_fixed_balances_use_the_helper(string file, string method)
		{
			var body = Body(file, method);
			Assert.Contains(".Where(LedgerStatus.IsEffective)", body);
			Assert.DoesNotMatch(@"\b(?:e|en|j|entry)\.Status\s*==\s*""Posted""", body);   // a document's own "Posted" may remain
		}

		[Fact]
		public void Every_posted_only_read_of_journal_lines_is_accounted_for()
		{
			var found = PostedOnlyReads();
			Assert.True(found.Count > 0);   // the scan reached the tree
			var added = found.Where(k => !KnownPostedOnly.ContainsKey(k)).ToList();
			Assert.True(added.Count == 0, "Classify (or use LedgerStatus.IsEffective): " + string.Join(", ", added));
			var stale = KnownPostedOnly.Where(k => !found.Contains(k.Key) && !k.Value.StartsWith("same bug, not this tab's:", StringComparison.Ordinal)).Select(k => k.Key).ToList();
			Assert.True(stale.Count == 0, "No longer Posted-only, remove: " + string.Join(", ", stale));
			Assert.All(KnownPostedOnly.Values, v => Assert.Matches(@"^(per document|by design|not a journal filter|same bug, not this tab's|other bug, reported): \S.{10,}", v));
		}

		private static readonly Regex MethodDecl = new(@"\b(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?(?:override\s+)?[\w<>\[\],\s\(\)?.]+?\s(\w+)\s*\(", RegexOptions.Compiled);

		private static SortedSet<string> PostedOnlyReads()
		{
			var root = Path.Combine(Root(), "CrossBuy");
			var sep = Path.DirectorySeparatorChar;
			var found = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(sep + "bin" + sep) && !f.Contains(sep + "obj" + sep) && !f.Contains(sep + "Migrations" + sep)))
			{
				var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
				if (rel == "Controllers/Api/DevSeedController.cs") continue;   // test-only harness
				var src = File.ReadAllText(f);
				if (!src.Contains("JournalEntryLines", StringComparison.Ordinal)) continue;
				var decls = MethodDecl.Matches(src).ToList();
				foreach (Match use in Regex.Matches(src, "JournalEntryLines"))
				{
					var d = decls.LastOrDefault(x => x.Index < use.Index);
					if (d == null) continue;
					var next = decls.FirstOrDefault(x => x.Index > use.Index);
					var body = src[d.Index..(next?.Index ?? src.Length)];
					bool effective = IsEffective(body);
					if (!effective && body.Contains("\"Posted\"", StringComparison.Ordinal)) found.Add(rel + "::" + d.Groups[1].Value);
					foreach (var st in body.Split(';'))
						if ((st.Contains("JournalEntryLines", StringComparison.Ordinal) || st.Contains("JournalEntries", StringComparison.Ordinal))
							&& st.Contains("\"Posted\"", StringComparison.Ordinal) && !IsEffective(st))
							found.Add(rel + "::" + d.Groups[1].Value);
				}
			}
			return found;
		}

		private static bool IsEffective(string text) => text.Contains("LedgerStatus.IsEffective", StringComparison.Ordinal)
			|| (text.Contains("\"Posted\"", StringComparison.Ordinal) && text.Contains("\"Reversed\"", StringComparison.Ordinal));

		private static string Body(string file, string method)
		{
			var src = Src(file.Split('/'));
			var decls = MethodDecl.Matches(src).ToList();
			var i = decls.FindIndex(m => m.Groups[1].Value == method);
			Assert.True(i >= 0, method + " not found in " + file);
			return src[decls[i].Index..(i + 1 < decls.Count ? decls[i + 1].Index : src.Length)];
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
