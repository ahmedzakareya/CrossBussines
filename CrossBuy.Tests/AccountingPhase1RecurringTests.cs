using System;
using System.IO;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, batch 2 (items 3 and 4): recurring journals and automatic reversal — the
	// database-free half. The ledger half is SqlServer/AccountingPhase1RecurringSqlTests.cs (written, not run:
	// owner policy forbids creating databases). None of these types existed before this batch, so every test
	// here fails on the previous HEAD (it does not compile there).
	public class AccountingPhase1RecurringTests
	{
		[Fact]
		public void The_last_day_follows_the_month_and_a_day_past_the_month_end_is_clamped()
		{
			Assert.Equal(new DateTime(2026, 2, 28), RecurringSchedule.DateOn(2026, 2, 0));
			Assert.Equal(new DateTime(2028, 2, 29), RecurringSchedule.DateOn(2028, 2, 0));
			Assert.Equal(new DateTime(2026, 4, 30), RecurringSchedule.DateOn(2026, 4, 0));
			Assert.Equal(new DateTime(2026, 2, 15), RecurringSchedule.DateOn(2026, 2, 15));
		}

		[Fact]
		public void The_first_date_is_on_or_after_the_start()
		{
			Assert.Equal(new DateTime(2026, 3, 10), RecurringSchedule.First(new DateTime(2026, 3, 1), 10));
			Assert.Equal(new DateTime(2026, 4, 5), RecurringSchedule.First(new DateTime(2026, 3, 6), 5));   // the 5th has passed
			Assert.Equal(new DateTime(2026, 3, 31), RecurringSchedule.First(new DateTime(2026, 3, 6), 0));
		}

		[Fact]
		public void Month_end_schedules_do_not_drift_to_the_28th()
		{
			// A naive "add one month" from 31 Jan gives 28 Feb, then 28 Mar: the schedule must keep the LAST day.
			var due = RecurringSchedule.Due(new DateTime(2026, 1, 31), new DateTime(2026, 5, 31), null, RecurringFrequencies.Monthly, 0);
			Assert.Equal(new[] { new DateTime(2026, 1, 31), new DateTime(2026, 2, 28), new DateTime(2026, 3, 31), new DateTime(2026, 4, 30), new DateTime(2026, 5, 31) }, due);
		}

		[Fact]
		public void Quarterly_and_yearly_step_by_three_and_twelve_months_and_stop_at_the_end_date()
		{
			var q = RecurringSchedule.Due(new DateTime(2026, 1, 15), new DateTime(2026, 12, 31), new DateTime(2026, 9, 30), RecurringFrequencies.Quarterly, 15);
			Assert.Equal(new[] { new DateTime(2026, 1, 15), new DateTime(2026, 4, 15), new DateTime(2026, 7, 15) }, q);
			Assert.Equal(new DateTime(2027, 6, 1), RecurringSchedule.Next(new DateTime(2026, 6, 1), RecurringFrequencies.Yearly, 1));
		}

		[Fact]
		public void Nothing_is_due_before_the_next_date()
		{
			Assert.Empty(RecurringSchedule.Due(new DateTime(2026, 7, 1), new DateTime(2026, 6, 30), null, RecurringFrequencies.Monthly, 1));
		}

		[Fact]
		public void An_accrual_is_reversed_on_the_first_day_of_the_next_month()
		{
			Assert.Equal(new DateTime(2026, 2, 1), RecurringSchedule.ReverseOnFor(new DateTime(2026, 1, 31)));
			Assert.Equal(new DateTime(2027, 1, 1), RecurringSchedule.ReverseOnFor(new DateTime(2026, 12, 15)));
		}

		private static string Src(string rel)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy.sln"))) d = d.Parent;
			return File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", rel));
		}

		[Fact]
		public void The_scheduler_never_writes_the_ledger_itself()
		{
			// Two writers only: every amount goes through JournalEntryService.
			var s = Src("BL/RecurringJournalService.cs");
			Assert.DoesNotContain("JournalEntries.Add", s);
			Assert.DoesNotContain("JournalEntryLines.Add", s);
			Assert.DoesNotContain("new JournalEntry {", s);
			Assert.DoesNotContain("new JournalEntryLine", s);
			Assert.Contains("_journals.CreateAndPostAsync(", s);
			Assert.Contains("_journals.ReverseAsync(", s);
		}

		[Fact]
		public void The_run_applies_the_approval_rule_to_the_person_who_runs_it()
		{
			var s = Src("BL/RecurringJournalService.cs");
			Assert.Contains("AccountingApproval.DecideJournalAsync(", s);
			Assert.Contains("AccountingApproval.DecideForEntryAsync(", s);
		}

		[Fact]
		public void The_new_tables_carry_no_trigger_that_EF_does_not_know()
		{
			var sql = Src("deploy/sql/accounting_phase1_recurring_journals.sql");
			Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"CREATE\s+(OR\s+ALTER\s+)?TRIGGER", System.Text.RegularExpressions.RegexOptions.IgnoreCase), sql);
			Assert.Contains("UX_RecurringJournalRuns_Date", sql);   // one run per template and date
		}
	}
}
