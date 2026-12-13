using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.Controllers;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 8: comparative periods on the trial balance, income statement and balance sheet.
	// Database-free (owner policy). Against the OLD code: ComparativePeriod / Comparison did not exist (the file does
	// not compile on HEAD), the three actions took no "compare" argument, and no statement view offered the picker.
	public class AccountingPhase1ComparativeTests
	{
		private static DateTime D(int y, int m, int d) => new(y, m, d);

		// ---------------------------------------------------------------- the comparison window

		[Fact]
		public void A_quarter_compares_with_the_quarter_before_it()
		{
			var (f, t) = ComparativePeriod.PriorRange(D(2026, 4, 1), D(2026, 6, 30), ComparisonModes.PreviousPeriod);
			Assert.Equal(D(2026, 1, 1), f);
			Assert.Equal(D(2026, 3, 31), t);
		}

		[Fact]
		public void March_compares_with_the_whole_of_February_not_31_days_back()
		{
			var (f, t) = ComparativePeriod.PriorRange(D(2026, 3, 1), D(2026, 3, 31), ComparisonModes.PreviousPeriod);
			Assert.Equal(D(2026, 2, 1), f);
			Assert.Equal(D(2026, 2, 28), t);
		}

		[Fact]
		public void A_window_of_days_shifts_by_its_own_length()
		{
			var (f, t) = ComparativePeriod.PriorRange(D(2026, 12, 1), D(2026, 12, 13), ComparisonModes.PreviousPeriod);
			Assert.Equal(D(2026, 11, 18), f);
			Assert.Equal(D(2026, 11, 30), t);
			Assert.Equal((D(2026, 12, 13) - D(2026, 12, 1)).Days, (t - f).Days);
		}

		[Fact]
		public void A_fiscal_year_starting_in_July_compares_with_the_fiscal_year_before()
		{
			var (f, t) = ComparativePeriod.PriorRange(D(2026, 7, 1), D(2027, 6, 30), ComparisonModes.PreviousPeriod);
			Assert.Equal(D(2025, 7, 1), f);
			Assert.Equal(D(2026, 6, 30), t);
		}

		[Fact]
		public void Last_year_keeps_a_February_month_end_a_month_end()
		{
			Assert.Equal(D(2023, 2, 28), ComparativePeriod.PriorRange(D(2024, 2, 1), D(2024, 2, 29), ComparisonModes.PriorYear).To);
			Assert.Equal(D(2024, 2, 29), ComparativePeriod.PriorRange(D(2025, 2, 1), D(2025, 2, 28), ComparisonModes.PriorYear).To);
			Assert.Equal(D(2025, 12, 13), ComparativePeriod.PriorAsOf(D(2026, 12, 13), ComparisonModes.PriorYear));
		}

		[Fact]
		public void A_balance_sheet_compares_with_the_last_month_end_before_it()
		{
			Assert.Equal(D(2026, 11, 30), ComparativePeriod.PriorAsOf(D(2026, 12, 13), ComparisonModes.PreviousPeriod));
			Assert.Equal(D(2026, 11, 30), ComparativePeriod.PriorAsOf(D(2026, 12, 31), ComparisonModes.PreviousPeriod));
			Assert.Equal(D(2025, 12, 31), ComparativePeriod.PriorAsOf(D(2026, 1, 31), ComparisonModes.PreviousPeriod));
		}

		[Fact]
		public void Only_the_two_known_modes_are_accepted()
		{
			Assert.True(ComparisonModes.IsValid("prev"));
			Assert.True(ComparisonModes.IsValid("py"));
			Assert.False(ComparisonModes.IsValid(null));
			Assert.False(ComparisonModes.IsValid(""));
			Assert.False(ComparisonModes.IsValid("PY"));
		}

		// ---------------------------------------------------------------- the merged lines

		private static StatementLine L(int id, string code, decimal amt) => new() { AccountId = id, Code = code, NameAr = code, NameEn = code, Amount = amt };

		[Fact]
		public void An_account_that_moved_only_last_period_keeps_its_line_so_both_columns_add_up()
		{
			var cur = new List<StatementLine> { L(1, "4101", 1000.250m), L(2, "4102", 50.000m) };
			var pri = new List<StatementLine> { L(1, "4101", 800.125m), L(3, "4103", 75.500m) };

			var m = Comparison.Merge(cur, pri);

			Assert.Equal(new[] { "4101", "4102", "4103" }, m.Select(x => x.Code));
			Assert.Equal(cur.Sum(x => x.Amount), m.Sum(x => x.Current));   // the current column = the current total
			Assert.Equal(pri.Sum(x => x.Amount), m.Sum(x => x.Prior));     // the prior column = the prior total
			Assert.Equal(0m, m.Single(x => x.Code == "4103").Current);
			Assert.Equal(m.Sum(x => x.Current) - m.Sum(x => x.Prior), m.Sum(x => x.Change));
		}

		[Fact]
		public void The_percentage_is_on_the_size_of_the_prior_and_absent_when_there_is_no_prior()
		{
			var m = Comparison.Merge(new[] { L(1, "5101", 150m), L(2, "5102", 10m), L(3, "3101", -50m) },
									 new[] { L(1, "5101", 100m), L(3, "3101", -100m) });
			Assert.Equal(50.0m, m.Single(x => x.Code == "5101").ChangePercent);
			Assert.Null(m.Single(x => x.Code == "5102").ChangePercent);
			Assert.Equal(50.0m, m.Single(x => x.Code == "3101").ChangePercent);   // -100 -> -50 is an improvement of half
		}

		[Fact]
		public void No_comparison_leaves_the_prior_column_at_zero_and_loses_no_line()
		{
			var cur = new[] { L(1, "1101", 5.125m), L(2, "1201", 7m) };
			var m = Comparison.Merge(cur, null);
			Assert.Equal(2, m.Count);
			Assert.All(m, x => Assert.Equal(0m, x.Prior));
		}

		[Fact]
		public void The_trial_balance_compares_each_account_on_its_signed_balance()
		{
			var cur = new[] { new TrialBalanceRow { AccountId = 9, Code = "2102", Debit = 10m, Credit = 40m, Balance = 30m, NormalBalance = "C" } };
			var pri = new[] { new TrialBalanceRow { AccountId = 9, Code = "2102", Debit = 0m, Credit = 20m, Balance = 20m, NormalBalance = "C" } };
			var m = Comparison.Merge(cur, pri).Single();
			Assert.Equal(30m, m.Current);
			Assert.Equal(20m, m.Prior);
			Assert.Equal(10m, m.Change);
		}

		// ---------------------------------------------------------------- the screens

		[Theory]
		[InlineData(nameof(AccountingController.TrialBalance))]
		[InlineData(nameof(AccountingController.IncomeStatement))]
		[InlineData(nameof(AccountingController.BalanceSheet))]
		public void Each_statement_action_takes_a_compare_choice(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			Assert.Contains(m.GetParameters(), p => p.Name == "compare" && p.ParameterType == typeof(string));
		}

		[Theory]
		[InlineData("TrialBalance.cshtml")]
		[InlineData("IncomeStatement.cshtml")]
		[InlineData("BalanceSheet.cshtml")]
		public void Each_statement_screen_offers_the_picker_and_shows_the_comparison(string view)
		{
			var s = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Accounting", view));
			Assert.Contains("<partial name=\"_CompareSelect\" />", s);
			Assert.Contains("Comparison.Merge(", s);
			Assert.DoesNotContain("data-kt-countup-decimal-places=\"2\"", s);   // the KWD third decimal on the counters too
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
