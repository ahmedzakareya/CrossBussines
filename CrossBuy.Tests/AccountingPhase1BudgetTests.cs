using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 7: GL budgets. Database-free (owner policy); the ledger half is in
	// SqlServer/AccountingPhase1BudgetSqlTests.cs (written, not run). Against the OLD code none of BudgetMath,
	// GlBudgetLine or the budget screens existed, so this file does not compile on HEAD.
	public class AccountingPhase1BudgetTests
	{
		// ---------------------------------------------------------------- spreading an annual amount

		[Theory]
		[InlineData(1000, 3)]      // KWD: 83.333 x 11 + 83.337
		[InlineData(1000, 2)]
		[InlineData(100, 0)]
		[InlineData(0.012, 3)]     // smaller than twelve fils: eleven zeros and the whole amount last
		[InlineData(12345.678, 3)]
		[InlineData(10, 0)]        // a whole-unit currency: rounding up gave 1 x 11 and month 12 = -1
		[InlineData(0.010, 3)]     // ten fils: rounding up gave 0.001 x 11 and month 12 = -0.001
		[InlineData(200, 2)]       // 16.666..: cut to 16.66, not rounded up to 16.67
		public void A_spread_adds_up_to_the_annual_amount_exactly(double annualD, int dp)
		{
			var annual = (decimal)annualD;
			var m = BudgetMath.Spread(annual, dp);
			Assert.Equal(12, m.Length);
			Assert.Equal(annual, m.Sum());
			Assert.All(m.Take(11), v => Assert.Equal(Math.Round(annual / 12m, dp, MidpointRounding.ToZero), v));
			Assert.All(m, v => Assert.True(v >= 0, "no month may be negative"));
			Assert.True(m[11] >= m[0], "the remainder only ever adds to the last month");
			Assert.All(m, v => Assert.Equal(Math.Round(v, dp), v));   // nothing beyond the currency's decimals
		}

		[Fact]
		public void Kuwaiti_dinars_spread_by_the_fils()
		{
			var m = BudgetMath.Spread(1000m, 3);
			Assert.Equal(83.333m, m[0]);
			Assert.Equal(83.337m, m[11]);
		}

		[Fact]
		public void Budget_to_date_is_the_first_n_months()
		{
			var months = Enumerable.Range(1, 12).Select(i => (decimal)i).ToArray();   // 1..12
			Assert.Equal(0m, BudgetMath.ToDate(months, 0));
			Assert.Equal(6m, BudgetMath.ToDate(months, 3));
			Assert.Equal(78m, BudgetMath.ToDate(months, 12));
			Assert.Equal(78m, BudgetMath.ToDate(months, 99));   // clamped
		}

		// ---------------------------------------------------------------- judging a variance

		[Fact]
		public void Over_budget_is_bad_for_an_expense_and_under_budget_is_bad_for_revenue()
		{
			Assert.True(BudgetMath.Unfavourable("EXP", 10m));
			Assert.False(BudgetMath.Unfavourable("EXP", -10m));
			Assert.True(BudgetMath.Unfavourable("REV", -10m));
			Assert.False(BudgetMath.Unfavourable("REV", 10m));
			Assert.False(BudgetMath.Unfavourable("ASSET", 10m));   // a balance-sheet account is not judged
			Assert.False(BudgetMath.Unfavourable("EXP", 0m));
		}

		[Fact]
		public void The_variance_percentage_is_on_the_budget_and_absent_without_one()
		{
			Assert.Equal(25.0m, BudgetMath.Percent(25m, 100m));
			Assert.Equal(-12.5m, BudgetMath.Percent(-12.5m, 100m));
			Assert.Null(BudgetMath.Percent(5m, 0m));
		}

		[Fact]
		public void A_date_maps_to_its_budget_month_in_a_July_year()
		{
			var fy = FiscalCalendar.NewYear(1, 2026, 7);
			var months = FiscalCalendar.Periods(fy).Where(p => p.PeriodNo <= 12).Select(p => ((int)p.PeriodNo, p.StartDate, p.EndDate)).ToList();
			Assert.Equal(1, BudgetMath.MonthOf(months, new DateTime(2026, 7, 1)));
			Assert.Equal(6, BudgetMath.MonthOf(months, new DateTime(2026, 12, 31)));
			Assert.Equal(12, BudgetMath.MonthOf(months, new DateTime(2027, 6, 30)));   // the year-end day is month 12, not period 13
			Assert.Equal(0, BudgetMath.MonthOf(months, new DateTime(2027, 7, 1)));
		}

		// ---------------------------------------------------------------- the line model

		[Fact]
		public void A_line_carries_twelve_months_in_order()
		{
			var l = new GlBudgetLine();
			var m = Enumerable.Range(1, 12).Select(i => i * 1.5m).ToArray();
			l.SetMonths(m);
			Assert.Equal(m, l.Months());
			Assert.Equal(m.Sum(), l.Total);
			Assert.Throws<ArgumentException>(() => l.SetMonths(new decimal[11]));
		}

		// ---------------------------------------------------------------- the schema and the screens

		[Fact]
		public void The_slice_allows_one_active_budget_per_year_and_only_an_approved_one()
		{
			var sql = Src("deploy", "sql", "accounting_phase1_gl_budgets.sql");
			Assert.Contains("CREATE UNIQUE INDEX UX_GlBudgets_Active ON dbo.GlBudgets ([CompanyID], [FiscalYearId]) WHERE [IsActive] = 1 AND [DeletedAt] IS NULL", sql);
			Assert.Contains("CHECK ([IsActive] = 0 OR [Status] = N'Approved')", sql);
			Assert.Contains("CREATE UNIQUE INDEX UX_GlBudgetLines_Key", sql);
			Assert.DoesNotContain("CREATE TRIGGER", sql);   // a trigger would need HasTrigger in the model (Phase 0 lesson)
		}

		[Fact]
		public void Approval_steps_the_old_active_version_down_before_the_new_one_goes_active()
		{
			var s = Src("BL", "GlBudgetService.cs");
			var a = s.IndexOf("public async Task<GlBudgetRefusal?> ApproveAsync", StringComparison.Ordinal);
			var body = s.Substring(a, s.IndexOf("public async Task<GlBudgetRefusal?> DeleteAsync", a, StringComparison.Ordinal) - a);
			Assert.True(body.IndexOf("o.IsActive = false", StringComparison.Ordinal) < body.IndexOf("b.IsActive = true", StringComparison.Ordinal));
			Assert.Contains("ScopedTx.BeginOrJoinAsync", body);
		}

		[Fact]
		public void No_date_bound_in_the_budget_service_is_named_from_or_to()
		{
			// `from` is a LINQ keyword: a parameter named `from` broke the shared build (2026-12-13).
			var s = Src("BL", "GlBudgetService.cs");
			Assert.DoesNotMatch(new Regex(@"DateTime\s+(from|to)\b"), s);
		}

		[Theory]
		[InlineData(nameof(AccountingController.CreateBudget))]
		[InlineData(nameof(AccountingController.SaveBudgetLine))]
		[InlineData(nameof(AccountingController.DeleteBudgetLine))]
		[InlineData(nameof(AccountingController.ApproveBudget))]
		[InlineData(nameof(AccountingController.NewBudgetVersion))]
		[InlineData(nameof(AccountingController.DeleteBudget))]
		public void Every_budget_change_needs_the_post_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			var perm = m.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "AccPermAttribute");
			Assert.NotNull(perm);
			Assert.Equal("post", perm!.ConstructorArguments[0].Value);
		}

		[Theory]
		[InlineData("Budgets.cshtml")]
		[InlineData("Budget.cshtml")]
		public void Every_budget_save_asks_first(string view)
		{
			var s = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Accounting", view));
			var forms = Regex.Matches(s, @"<form asp-action=""[^""]+"" method=""post""[^>]*>");
			Assert.NotEmpty(forms);
			Assert.All(forms, f => Assert.Contains("data-cb-confirm", f.Value));
			Assert.DoesNotContain("confirm(", s);
		}

		[Fact]
		public void A_posted_entry_shows_the_over_budget_notice()
		{
			var s = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Accounting", "JournalEntry.cshtml"));
			Assert.Contains("OverBudgetForEntryAsync(", s);
		}

		// A refused "new budget" form reopens with what was typed: the over-budget switch must come back as
		// the user left it, not forced on by a bare `checked`. And dates are culture-invariant and isolated,
		// or the Arabic date separator (it carries a right-to-left mark) scrambles "2026/12/31".
		[Fact]
		public void Refused_form_keeps_the_switch_and_dates_are_isolated()
		{
			var list = Src("Views", "Accounting", "Budgets.cshtml");
			Assert.DoesNotContain("name=\"warnOnPosting\" value=\"true\" checked />", list);
			Assert.Contains("checked=\"@typedWarn\"", list);
			foreach (var v in new[] { "BudgetVsActual.cshtml", "JournalEntry.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				Assert.DoesNotMatch(@"ToString\(""yyyy/MM/dd""\)", s);
			}
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
