using System;
using System.IO;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 0 (ACCOUNTING-GAPS-BRIEF.md): the database-free half of the proof.
	//
	// Two kinds of test live here, and neither opens a database (owner policy: no probe, SQLite or
	// in-memory database may be created):
	//   * the pure rules the fixes were cut down to: AgingEngine and FixedAssetService.MonthsDue;
	//   * source pins on the writers, each one written against a line the OLD code had and the new code
	//     must not have (or the reverse). Every pin below fails on HEAD before Phase 0, which is the point.
	// The ledger-level proofs (closing entry, reopen reversal dated in the closed year, atomic
	// depreciation, VAT carry-forward and lock) are in SqlServer/AccountingPhase0SqlTests.cs. They are
	// written but not run here, for the same policy reason.
	public class AccountingPhase0Tests
	{
		private static readonly DateTime Jan1 = new(2026, 1, 1);

		// ---------------------------------------------------------------- aging (bug 10)

		[Fact]
		public void Aging_buckets_by_days_past_the_due_date_not_by_invoice_date()
		{
			// 60-day terms, invoiced 70 days ago: 10 days late, so Current. The old aging used the invoice
			// date and put it in 61-90.
			var asOf = Jan1.AddDays(70);
			var inv = new AgingEngine.Invoice(1, 7, Jan1, AgingEngine.DueDate(Jan1, 60), 100m);
			var row = AgingEngine.Age(new[] { (7, "C") }, new[] { inv }, Array.Empty<AgingEngine.Credit>(), asOf).Single();
			Assert.Equal(100m, row.Current);
			Assert.Equal(0m, row.D60);
		}

		[Fact]
		public void Aging_is_point_in_time()
		{
			var asOf = new DateTime(2026, 3, 31);
			var march = new AgingEngine.Invoice(1, 7, new DateTime(2026, 3, 10), new DateTime(2026, 3, 10), 100m);
			var april = new AgingEngine.Invoice(2, 7, new DateTime(2026, 4, 2), new DateTime(2026, 4, 2), 900m);
			var aprilReceipt = new AgingEngine.Credit(7, new DateTime(2026, 4, 5), 100m, null);
			var row = AgingEngine.Age(new[] { (7, "C") }, new[] { march, april }, new[] { aprilReceipt }, asOf).Single();
			Assert.Equal(100m, row.Total);   // April's invoice and April's receipt do not exist yet on 31 March
		}

		[Fact]
		public void A_receipt_allocated_to_an_invoice_settles_that_invoice_not_the_oldest()
		{
			var asOf = Jan1.AddDays(120);
			var oldest = new AgingEngine.Invoice(1, 7, Jan1, Jan1, 100m);
			var newer = new AgingEngine.Invoice(2, 7, Jan1.AddDays(100), Jan1.AddDays(100), 100m);
			var paidNewer = new AgingEngine.Credit(7, Jan1.AddDays(110), 100m, InvoiceId: 2);
			var row = AgingEngine.Age(new[] { (7, "C") }, new[] { oldest, newer }, new[] { paidNewer }, asOf).Single();
			Assert.Equal(100m, row.D90);     // the oldest one is still open: FIFO would have closed it
			Assert.Equal(0m, row.Current);
		}

		[Fact]
		public void An_over_allocation_spills_into_the_pool_and_never_vanishes()
		{
			var asOf = Jan1.AddDays(10);
			var a = new AgingEngine.Invoice(1, 7, Jan1, Jan1, 100m);
			var b = new AgingEngine.Invoice(2, 7, Jan1, Jan1, 100m);
			var over = new AgingEngine.Credit(7, Jan1.AddDays(1), 150m, InvoiceId: 1);
			var row = AgingEngine.Age(new[] { (7, "C") }, new[] { a, b }, new[] { over }, asOf).Single();
			Assert.Equal(50m, row.Total);
		}

		// ---------------------------------------------------------------- depreciation catch-up (bug 4)

		[Fact]
		public void Missed_months_are_caught_up_in_the_next_run()
		{
			var a = new FixedAsset { AcquisitionDate = new DateTime(2026, 1, 15), LastDepreciationDate = new DateTime(2026, 1, 31) };
			Assert.Equal(3, FixedAssetService.MonthsDue(a, new DateTime(2026, 4, 30)));   // Feb, Mar, Apr
		}

		[Fact]
		public void A_first_run_counts_from_the_month_of_acquisition_and_a_repeat_run_counts_nothing()
		{
			var a = new FixedAsset { AcquisitionDate = new DateTime(2026, 1, 15) };
			Assert.Equal(1, FixedAssetService.MonthsDue(a, new DateTime(2026, 1, 31)));
			a.LastDepreciationDate = new DateTime(2026, 1, 31);
			Assert.Equal(0, FixedAssetService.MonthsDue(a, new DateTime(2026, 1, 31)));
		}

		// ---------------------------------------------------------------- source pins on the old defects

		[Fact]
		public void No_revenue_or_cash_account_is_guessed_from_a_code_prefix()
		{
			foreach (var f in new[] { "PosOrderService.cs", "SellingService.cs", "GiftCardService.cs" })
			{
				var src = Src("BL", f);
				Assert.DoesNotContain("a.Code.StartsWith(\"4\")", src);
				Assert.DoesNotContain("a.Code.StartsWith(\"1101\")", src);
			}
		}

		[Fact]
		public void The_bank_book_balance_is_the_ledger_alone()
		{
			// The opening balance is already a journal line; adding the bank's OpeningBalance counted it twice.
			Assert.DoesNotContain("bank.OpeningBalance +", Src("BL", "BankService.cs"));
		}

		[Fact]
		public void A_reversal_is_dated_by_the_caller_and_never_before_the_original()
		{
			var src = Src("BL", "JournalEntryService.cs");
			Assert.Contains("EntryDate = (reversalDate ?? DateTime.UtcNow).Date", src);
			Assert.Contains("The reversal date cannot be earlier than the date of the entry it reverses", src);
		}

		[Fact]
		public void Reopening_a_year_reverses_its_closing_entry_inside_the_closed_year()
		{
			var src = Src("BL", "ClosingService.cs");
			Assert.Contains("closing.CloseDate, companyId", src);        // not today, which lands in the new year
			Assert.Contains("_periodControl.CloseAsync(context, p.ID", src);
			Assert.Contains("_periodControl.ReopenAsync(context, p.ID, reason)", src);
		}

		[Fact]
		public void Fx_revaluation_is_atomic_rather_than_compensated()
		{
			var src = Src("BL", "FxRevaluationService.cs");
			Assert.Contains("ScopedTx.BeginOrJoinAsync", src);
			Assert.DoesNotContain("Could not create the automatic reversing entry", src);
		}

		[Fact]
		public void Filed_vat_periods_are_locked_and_may_not_overlap()
		{
			Assert.Contains("an entry that touches VAT cannot be dated inside it", Src("BL", "JournalEntryService.cs"));
			Assert.Contains("This period overlaps the return already filed for", Src("BL", "TaxService.cs"));
		}

		[Fact]
		public void Depreciation_never_borrows_another_cost_centre()
		{
			var src = Src("BL", "FixedAssetService.cs");
			Assert.Contains("has no cost centre, and its depreciation expense account requires one", src);
			Assert.DoesNotContain("CostCenters.Where(c => c.CompanyID == companyId).OrderBy", src);
		}

		// Item 11 (found in the Phase 1 E2E): CreateAndPost saved its draft before opening the transaction, so a
		// refused post left a stray Draft. The transaction must open before CreateDraftAsync is called.
		// The ledger proof is AccountingPhase1RecurringSqlTests.A_refused_post_leaves_no_draft_behind.
		[Fact]
		public void Create_and_post_opens_its_transaction_before_saving_the_draft()
		{
			var src = Src("BL", "JournalEntryService.cs");
			var start = src.IndexOf("public async Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(", StringComparison.Ordinal);
			Assert.True(start >= 0);
			var body = src.Substring(start, src.IndexOf("CreateAndPostNoTxAsync", start, StringComparison.Ordinal) - start);
			int tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
			int draft = body.IndexOf("await CreateDraftAsync(", StringComparison.Ordinal);
			Assert.True(tx >= 0 && draft >= 0, "both calls must be in CreateAndPostAsync");
			Assert.True(tx < draft, "the draft is saved outside the transaction, so a refused post leaves it behind");
		}

		private static string Src(params string[] parts)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "CrossBuy" }.Concat(parts).ToArray()));
		}
	}
}
