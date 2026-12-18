using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// A manual reversal of an entry owned by a source document is refused at BOTH reverse endpoints (the MVC action and
	// the API), before the approval check and before JournalEntryService.ReverseAsync. DB-free: the rule is pure, and the
	// wiring is read from the source, because the service itself is deliberately untouched.
	public class AccountingManualReversalGuardTests
	{
		[Theory]
		[InlineData(null, null, false)]
		[InlineData("", null, false)]
		[InlineData("  ", null, false)]
		[InlineData("Manual", null, false)]
		[InlineData(RecurringJournalService.SourceType, 7, false)]
		[InlineData("Receipt", 11553, true)]
		[InlineData("SalesInvoice", 1, true)]
		[InlineData("Inventory", 5, true)]
		[InlineData("Reversal", 16598, true)]          // reversing a reversal re-posts money a document already cancelled
		[InlineData("FxRevaluation", null, true)]      // system run with its own reversal path
		[InlineData("KwLevy", null, true)]
		[InlineData("Manual", 3, true)]                // a "Manual" code that still points at a record is not hand-written
		[InlineData(null, 3, true)]
		public void Document_owned_entries_are_refused(string? sourceType, int? sourceId, bool owned)
			=> Assert.Equal(owned, ManualReversalGuard.IsDocumentOwned(sourceType, sourceId));

		[Fact]
		public void Mvc_action_refuses_before_approval_and_reverse_and_returns_to_the_entry()
		{
			var body = Method(Src("Controllers", "AccountingController.cs"), "ReverseJournal");
			var guard = body.IndexOf("ManualReversalGuard.IsDocumentOwned", StringComparison.Ordinal);
			Assert.True(guard > 0, "ReverseJournal does not call the guard");
			Assert.True(guard < body.IndexOf("DecideForEntryAsync", StringComparison.Ordinal));
			Assert.True(guard < body.IndexOf("ReverseAsync(", StringComparison.Ordinal));
			Assert.Matches(@"e\.ID == id && e\.CompanyID == co", body);
			Assert.Contains("TempData[\"RevErr\"]", body);
			Assert.Contains("RedirectToAction(nameof(JournalEntry), new { id })", body);
		}

		[Fact]
		public void Api_refuses_before_approval_and_reverse()
		{
			var body = Method(Src("Controllers", "Api", "AccountingApiController.cs"), "Reverse");
			var guard = body.IndexOf("ManualReversalGuard.IsDocumentOwned", StringComparison.Ordinal);
			Assert.True(guard > 0, "the API Reverse does not call the guard");
			Assert.True(guard < body.IndexOf("DecideForEntryAsync", StringComparison.Ordinal));
			Assert.True(guard < body.IndexOf("ReverseAsync(", StringComparison.Ordinal));
			Assert.Matches(@"e\.ID == id && e\.CompanyID == auth\.CompanyId", body);
		}

		[Fact]
		public void Automatic_reversal_refuses_at_schedule()
		{
			var src = Src("BL", "RecurringJournalService.cs");
			var schedule = Method(src, "ScheduleReversalAsync", "public async Task<RecurringRefusal?> ");
			var g = schedule.IndexOf("ManualReversalGuard.IsDocumentOwned(e.SourceType, e.SourceId)", StringComparison.Ordinal);
			Assert.True(g > 0, "scheduling an automatic reversal does not call the guard");
			Assert.True(g < schedule.IndexOf("_db.JournalAutoReversals.Add", StringComparison.Ordinal));
			Assert.True(g < schedule.IndexOf("SaveChangesAsync", StringComparison.Ordinal));
		}

		[Fact]
		public void Automatic_reversal_refuses_at_run()
		{
			var src = Src("BL", "RecurringJournalService.cs");
			var run = Method(src, "RunReversalsAsync", "private async Task ");
			var r = run.IndexOf("ManualReversalGuard.IsDocumentOwned(e.SourceType, e.SourceId)", StringComparison.Ordinal);
			Assert.True(r > 0, "running a due automatic reversal does not call the guard");
			Assert.True(r < run.IndexOf("_journals.ReverseAsync(", StringComparison.Ordinal));
			Assert.Contains("x.SourceType, x.SourceId", run);
		}

		// Every way into ReverseAsync, keyed on FILE + METHOD, so a new caller fails here until someone decides whether a
		// person can choose the entry through it. Per file was not enough: a second method in a listed file inherited the
		// first one's verdict (RecurringJournalService was "a template service" until its auto-reversal schedule was read).
		// Dev seed stays per file: it is [DevOnly] test plumbing.
		// The value is the verdict AND where the reversed entry's id comes from. That phrase is what tells the two kinds
		// apart: a document's own path passes the document's own field; a door a person uses passes an id the caller chose.
		// A test cannot check a verdict; a reader can check the phrase in seconds. Write it for every new pair.
		private static readonly Dictionary<string, string> KnownReverseCallers = new(StringComparer.Ordinal)
		{
			["Controllers/AccountingController.cs::ReverseJournal"] = "guarded: id from the request, a person picks the entry",
			["Controllers/Api/AccountingApiController.cs::Reverse"] = "guarded: id from the route, a caller picks the entry",
			["BL/RecurringJournalService.cs::RunReversalsAsync"] = "guarded: r.JournalEntryId, from a schedule a person set on any posted entry",
			["BL/AccountingPostingService.cs::ReversePayrollRunAsync"] = "document: entry.ID from PostedPayrollEntryAsync, the month's own posted payroll entry (the caller picks a month, never an entry)",
			["BL/ChequeService.cs::BounceAsync"] = "document: c.ClearingEntryID and rc.JournalEntryId, the bounced cheque's clearing entry and its receipt's entry",
			["BL/ClosingService.cs::ReopenYearAsync"] = "document: closing.JournalEntryId, the fiscal year's own closing entry",
			["BL/IssuedChequeService.cs::VoidAsync"] = "document: c.IssueEntryId, the voided cheque's own issue entry",
			["BL/KwLevyService.cs::ReverseAsync"] = "document: row.JournalEntryId, the levy computation's own entry",
			["BL/LeaseService.cs::CancelAsync"] = "document: lease.RecognitionJournalEntryId, the cancelled lease's own recognition entry (refused once a month has posted)",
			["BL/PayableService.cs::EditPurchaseInvoiceCoreAsync"] = "document: inv.JournalEntryId, the edited invoice's own entry",
			["BL/PayableService.cs::EditPurchaseReturnAsync"] = "document: m.JournalEntryId and ret.JournalEntryId, the edited return's own stock and credit entries",
			["BL/PosOrderService.cs::VoidPaidOrderAsync"] = "document: inv/rc/o.TipJournalEntryId and loyalty entries sourced to the order, all the voided order's own",
			["BL/ReceivableService.cs::EditSalesInvoiceCoreAsync"] = "document: inv.JournalEntryId, the edited invoice's own entry",
			["BL/ReceivableService.cs::ReverseReceiptAsync"] = "document: rc.JournalEntryId, the reversed receipt's own entry (the receipt id is the caller's; the entry is never chosen)",
			["BL/ReceivableService.cs::EditSalesReturnAsync"] = "document: m.JournalEntryId and ret.JournalEntryId, the edited return's own stock and credit entries",
			["Controllers/AccountingController.KwLevies.cs::KwLevyReverse"] = "document: id is a LEVY id, passed to KwLevyService.ReverseAsync, which reverses that levy's own entry",
		};

		private static readonly Regex MethodDecl = new(@"\b(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?(?:override\s+)?[\w<>\[\],\s\(\)?.]+?\s(\w+)\s*\(", RegexOptions.Compiled);

		[Fact]
		public void Every_caller_of_reverse_is_accounted_for()
		{
			var root = Path.Combine(Root(), "CrossBuy");
			var found = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
			{
				var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
				if (rel is "BL/JournalEntryService.cs" or "Controllers/Api/DevSeedController.cs") continue;
				var src = File.ReadAllText(f);
				foreach (Match call in Regex.Matches(src, @"\.ReverseAsync\("))
				{
					var decl = MethodDecl.Matches(src[..call.Index]).LastOrDefault();
					found.Add(rel + "::" + (decl?.Groups[1].Value ?? "?"));
				}
			}
			Assert.Empty(found.Where(c => !KnownReverseCallers.ContainsKey(c)));      // a new door: classify it
			Assert.Empty(KnownReverseCallers.Keys.Where(k => !found.Contains(k)));    // a stale entry: remove it
			Assert.All(KnownReverseCallers.Values, v => Assert.Matches(@"^(guarded|document): \S.{10,}", v));   // a verdict AND where the id comes from
			foreach (var g in KnownReverseCallers.Where(k => k.Value.StartsWith("guarded:", StringComparison.Ordinal)))
			{
				var parts = g.Key.Split("::");
				var src = Src(parts[0].Split('/'));
				var body = src[MethodDecl.Matches(src).First(m => m.Groups[1].Value == parts[1]).Index..];
				body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
				Assert.True(body.IndexOf("ManualReversalGuard.IsDocumentOwned", StringComparison.Ordinal) is var i && i > 0
					&& i < body.IndexOf("ReverseAsync(", StringComparison.Ordinal), g.Key + " reverses before the guard");
			}
		}

		[Fact]
		public void Service_stays_untouched()
			=> Assert.DoesNotContain("ManualReversalGuard", Src("BL", "JournalEntryService.cs"));

		[Fact]
		public void Screen_hides_the_reverse_action_and_shows_the_refusal_in_red()
		{
			var v = Src("Views", "Accounting", "JournalEntry.cshtml");
			Assert.Contains("ManualReversalGuard.IsDocumentOwned(Model.SourceType, Model.SourceId)", v);
			Assert.Contains("var canAutoRev = Model.Status == \"Posted\" && Model.ReversedByEntryId == null && !docOwned;", v);   // no «عكس تلقائي» either
			Assert.Contains("@if (Model.Status == \"Posted\" && !docOwned)\n            {\n                <button type=\"button\" class=\"btn btn-sm btn-light-danger\" data-bs-toggle=\"modal\" data-bs-target=\"#mReverse\"", v.Replace("\r\n", "\n"));
			Assert.Matches(@"class=""[^""]*text-danger[^""]*"" id=""revRefusal"">@\(revErr \?\? SR\[CrossBuy\.BL\.ManualReversalGuard\.RefusalKey\]", v);
			Assert.Contains("@if (Model.Status == \"Posted\" && !docOwned)\n{\n<div class=\"modal fade\" id=\"mReverse\"", v.Replace("\r\n", "\n"));
		}

		[Fact]
		public void Refusal_is_translated_in_three_languages_without_tatweel()
		{
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", $"SharedResources.{lang}.resx");
				var m = Regex.Matches(resx, "<data name=\"([^\"]*)\"[^>]*>\\s*<value>([^<]*)</value>")
					.FirstOrDefault(x => System.Net.WebUtility.HtmlDecode(x.Groups[1].Value) == ManualReversalGuard.RefusalKey);
				Assert.True(m != null, $"{lang}: refusal key missing");
				Assert.False(m!.Groups[2].Value.Contains((char)0x0640), $"{lang}: tatweel");   // ordinal: culture compare ignores tatweel
				if (lang == "ar") Assert.Contains(m.Groups[2].Value, c => c >= (char)0x0600 && c <= (char)0x06FF);
			}
		}

		[Fact]
		public void No_ai_act_reverses_a_journal()
		{
			var hits = Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
				.Where(f => { var t = File.ReadAllText(f); return t.Contains("IPageAction") && (t.Contains("ReverseAsync(") || t.Contains("ScheduleReversalAsync") || t.Contains("ReverseJournal") || t.Contains("/reverse")); })
				.ToList();
			Assert.Empty(hits);
		}

		private static string Method(string src, string name, string prefix = "public async Task<IActionResult> ")
		{
			var m = Regex.Match(src, Regex.Escape(prefix) + name + @"\(");
			Assert.True(m.Success, name + " not found");
			var end = src.IndexOf("\n\t\t}", m.Index, StringComparison.Ordinal);
			return src.Substring(m.Index, end - m.Index);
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
