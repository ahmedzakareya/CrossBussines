using CrossBuy.BL.Hr;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 item 5b (2026-12-18): income tax after overtime, penalties reduce taxable income, and the withholding METHOD is
	// rule-pack data ("annualisedMonthly" default, "cumulative" opt-in). Pure + source pins: no database.
	//
	// Golden figures computed by hand (and checked by Primary): brackets 0-30,000 @0%, 30,000-45,000 @10%, above @20%,
	// no exemption; gross 5,000 a month; overtime 6,000 in January only.
	//   January : ytd 11,000 -> annualised 132,000 -> annual tax 18,900 -> x1/12 = 1,575
	//   February: ytd 16,000 -> 96,000 -> 11,700 -> x2/12 = 1,950, less 1,575 = 375
	//   Year    : tax on 66,000 = 1,500 + 21,000 x 20% = 5,700. The old code withheld 375 x 12 = 4,500 (overtime untaxed).
	// ============================================================================================
	public class HrPayrollTaxTests
	{
		private static readonly HrMoney Money2 = new(2);
		private static readonly IReadOnlyList<PayrollTaxBracket> Brackets = new List<PayrollTaxBracket>
		{
			new() { Ordinal = 1, FromAmount = 0m,      ToAmount = 30_000m, Rate = 0m },
			new() { Ordinal = 2, FromAmount = 30_000m, ToAmount = 45_000m, Rate = 10m },
			new() { Ordinal = 3, FromAmount = 45_000m, ToAmount = null,    Rate = 20m },
		};

		/// Runs a year month by month under the cumulative method, each month seeing the earlier months as posted payslips would.
		private static List<HrTaxResult> CumulativeYear(decimal[] taxable, decimal exemption = 0m, HrMoney? money = null, int firstMonth = 1)
		{
			var m2 = money ?? Money2;
			var results = new List<HrTaxResult>();
			decimal priorTaxable = 0m, priorWithheld = 0m;
			for (var i = 0; i < taxable.Length; i++)
			{
				var r = HrPayrollTax.CumulativeMonth(Brackets, exemption, firstMonth + i, taxable[i], priorTaxable, priorWithheld, m2);
				results.Add(r);
				priorTaxable += taxable[i]; priorWithheld += r.Tax;
			}
			return results;
		}

		private static decimal[] Year(decimal monthly, decimal januaryExtra = 0m)
		{
			var a = Enumerable.Repeat(monthly, 12).ToArray(); a[0] += januaryExtra; return a;
		}

		// ---- the golden year ----

		[Fact]
		public void Cumulative_golden_year_matches_the_hand_figures()
		{
			var y = CumulativeYear(Year(5_000m, januaryExtra: 6_000m));
			Assert.Equal(1_575m, y[0].Tax);
			Assert.Equal(375m, y[1].Tax);
			Assert.Equal(5_700m, y.Sum(r => r.Tax));            // exactly the tax on the actual annual income
			Assert.Equal(66_000m, y[11].YtdTaxable);
			Assert.All(y, r => Assert.True(r.Cumulative));
			Assert.All(y, r => Assert.Equal(0m, r.OverWithheld));
		}

		[Fact]
		public void Annualised_method_now_taxes_the_overtime_month_too()
		{
			// January is taxed on 11,000 (gross + overtime) - before 5b it was taxed on 5,000 and the overtime escaped.
			var jan = HrPayrollTax.Annualised(Brackets, 0m, 11_000m, Money2);
			var feb = HrPayrollTax.Annualised(Brackets, 0m, 5_000m, Money2);
			Assert.Equal(1_575m, jan.Tax);
			Assert.Equal(375m, feb.Tax);
			Assert.False(jan.Cumulative);
			var old = HrPayrollTax.Annualised(Brackets, 0m, 5_000m, Money2).Tax * 12m;
			Assert.Equal(4_500m, old);                           // what the old code withheld all year
		}

		[Fact]
		public void A_july_joiner_is_not_taxed_as_if_paid_all_year_under_cumulative()
		{
			// Six months of 5,000 = 30,000 for the year: inside the 0% band, so the year's tax is 0.
			var joiner = CumulativeYear(Enumerable.Repeat(5_000m, 6).ToArray(), firstMonth: 7);
			Assert.Equal(0m, joiner.Sum(r => r.Tax));
			Assert.Equal(12, joiner[^1].Months);                 // the CALENDAR month, never months employed
			// The annualised method withholds 375 a month on the same pay - 2,250 for a year whose tax is 0.
			Assert.Equal(2_250m, Enumerable.Range(0, 6).Sum(_ => HrPayrollTax.Annualised(Brackets, 0m, 5_000m, Money2).Tax));
		}

		[Fact]
		public void A_spike_then_a_pay_cut_floors_at_zero_and_reports_the_over_withholding()
		{
			// January 20,000 -> 240,000 annualised -> 40,500 -> 3,375. February 1,000: ytd 21,000 -> 126,000 -> 17,700 x2/12
			// = 2,950, less 3,375 = -425: this month 0, over-withheld 425. The refund is a separate decision (not 5b).
			var y = CumulativeYear(new[] { 20_000m, 1_000m });
			Assert.Equal(3_375m, y[0].Tax);
			Assert.Equal(0m, y[1].Tax);
			Assert.Equal(425m, y[1].OverWithheld);
			Assert.Equal(2_950m, y[1].DueYtd);
		}

		[Fact]
		public void The_annual_exemption_comes_off_the_annualised_income_in_both_methods()
		{
			// 5,000 x 12 = 60,000 - 20,000 = 40,000 -> (40,000 - 30,000) x 10% = 1,000 a year -> 83.33 a month.
			Assert.Equal(83.33m, HrPayrollTax.Annualised(Brackets, 20_000m, 5_000m, Money2).Tax);
			Assert.Equal(83.33m, HrPayrollTax.CumulativeMonth(Brackets, 20_000m, 1, 5_000m, 0m, 0m, Money2).Tax);
			Assert.Equal(1_000m, CumulativeYear(Year(5_000m), exemption: 20_000m).Sum(r => r.Tax));
		}

		[Fact]
		public void Rounding_never_accumulates_the_year_settles_to_the_rounded_annual_tax()
		{
			// An awkward wage at three decimals (KWD-style): each month rounds once against the unrounded due, so December
			// lands on the rounded annual tax exactly.
			var money3 = new HrMoney(3);
			var y = CumulativeYear(Year(3_777.777m), money: money3);
			var annual = CrossBuy.BL.AccountingPostingService.ProgressiveAnnualTax(3_777.777m * 12m, Brackets);
			Assert.Equal(money3.R(annual), y.Sum(r => r.Tax));
		}

		[Fact]
		public void A_month_outside_one_to_twelve_is_refused()
			=> Assert.Throws<ArgumentOutOfRangeException>(() => HrPayrollTax.CumulativeMonth(Brackets, 0m, 13, 1m, 0m, 0m, Money2));

		[Fact]
		public void The_flat_rate_path_taxes_what_the_month_pays()
			=> Assert.Equal(560m, HrPayrollTax.Flat(10m, 5_600m, Money2).Tax);

		// ---- taxable income ----

		[Fact]
		public void Taxable_income_includes_overtime_and_drops_penalties_sick_cut_and_optionally_si()
		{
			Assert.Equal(4_700m, HrPayrollTax.TaxableMonth(5_000m, 600m, 50m, 100m, 200m, 550m, excludesEmployeeSi: true));
			Assert.Equal(5_250m, HrPayrollTax.TaxableMonth(5_000m, 600m, 50m, 100m, 200m, 550m, excludesEmployeeSi: false));
			Assert.Equal(0m, HrPayrollTax.TaxableMonth(100m, 0m, 500m, 0m, 0m, 0m, false));   // never negative
		}

		[Fact]
		public void A_posted_payslip_is_read_back_under_the_same_rule()
		{
			var s = new CrossBuy.Models.Context.Admin.Payslip
			{
				GrossEarnings = 5_600m, LatePenalty = 50m, AbsencePenalty = 100m, SickLeaveDeduction = 200m, SiEmployee = 550m,
			};
			Assert.Equal(HrPayrollTax.TaxableMonth(5_000m, 600m, 50m, 100m, 200m, 550m, true), HrPayrollTax.TaxableOfPayslip(s, true));
			Assert.Equal(HrPayrollTax.TaxableMonth(5_000m, 600m, 50m, 100m, 200m, 550m, false), HrPayrollTax.TaxableOfPayslip(s, false));
		}

		// ---- which earlier payslips count (Primary's question on b5b4136c) ----

		[Fact]
		public void Only_a_payslip_whose_payroll_entry_is_still_posted_counts_toward_the_year()
		{
			var posted = new HashSet<int> { 101 };
			var stillPosted = new CrossBuy.Models.Context.Admin.Payslip { Month = 1, JournalEntryId = 101, Tax = 375m };
			var reversed = new CrossBuy.Models.Context.Admin.Payslip { Month = 2, JournalEntryId = 102, Tax = 375m };   // 102 was reversed
			var noEntry = new CrossBuy.Models.Context.Admin.Payslip { Month = 3, JournalEntryId = null, Tax = 375m };
			Assert.True(HrPayrollTax.StillPosted(stillPosted, posted));
			Assert.False(HrPayrollTax.StillPosted(reversed, posted));
			Assert.False(HrPayrollTax.StillPosted(noEntry, posted));
		}

		[Fact]
		public void The_year_to_date_reads_only_payslips_of_entries_still_posted()
		{
			var src = Src("CrossBuy/BL/AccountingPostingService.cs");
			Assert.Contains("j.Status == \"Posted\"", src);
			Assert.Contains("HrPayrollTax.StillPosted(s, postedEntries)", src);
			// the filter runs BEFORE the sums and the gap months are taken from the filtered list
			var filter = src.IndexOf("HrPayrollTax.StillPosted(s, postedEntries)", StringComparison.Ordinal);
			var sums = src.IndexOf("HrPayrollTax.TaxableOfPayslip(s, excludesSi)", StringComparison.Ordinal);
			var gaps = src.IndexOf("var postedMonths = earlier.Select(s => s.Month)", StringComparison.Ordinal);
			Assert.True(filter > 0 && sums > filter && gaps > filter, "reversed payslips must be dropped before the year to date is summed");
		}

		// ---- §8 item 15: the gap notice only when someone is taxed cumulatively ----

		[Fact]
		public void Gap_months_are_reported_only_when_someone_in_the_run_is_taxed_cumulatively()
		{
			var gaps = new List<int> { 2, 3, 4 };
			Assert.Empty(HrPayrollTax.GapMonthsToReport(gaps, new[] { false, false, false }));   // nobody taxed (Kuwait)
			Assert.Empty(HrPayrollTax.GapMonthsToReport(gaps, Array.Empty<bool>()));             // nobody in the run
			Assert.Equal(gaps, HrPayrollTax.GapMonthsToReport(gaps, new[] { false, true, false }));
			Assert.Empty(HrPayrollTax.GapMonthsToReport(new List<int>(), new[] { true }));      // no gap, nothing to say
		}

		[Fact]
		public void The_preview_filters_the_gap_months_after_every_line_is_taxed()
		{
			var src = Src("CrossBuy/BL/AccountingPostingService.cs");
			var call = src.IndexOf("HrPayrollTax.GapMonthsToReport(p.TaxGapMonths, p.Employees.Select(x => x.TaxCumulative))", StringComparison.Ordinal);
			var lastTotal = src.IndexOf("p.TotalSickLeaveDeduction = R(", StringComparison.Ordinal);
			Assert.True(lastTotal > 0 && call > lastTotal, "the gap months must be filtered after the lines exist");
		}

		// ---- §8 item 14: the accounting payslip prints through Report Studio ----

		[Fact]
		public void The_accounting_payslip_prints_through_report_studio()
		{
			var view = Src("CrossBuy/Views/Accounting/Payslip.cshtml");
			Assert.DoesNotContain("window.print", view);
			Assert.Contains("_ReportPrintMenu", view);
			Assert.Contains("ReportScreenKeys.HrPayslip", view);
			Assert.DoesNotContain("Localizer[\"EGP\"]", view);
			Assert.DoesNotContain("Localizer[\"EGP\"]", Src("CrossBuy/Views/Accounting/PayrollDisbursement.cshtml"));
		}

		// ---- the pack field ----

		[Fact]
		public void The_default_method_is_annualised_monthly_so_no_pack_changes_by_itself()
		{
			Assert.Equal(HrTaxWithholding.AnnualisedMonthly, new HrRules().TaxWithholdingMethod);
			// a pack saved before the field existed
			Assert.Equal(HrTaxWithholding.AnnualisedMonthly, HrRulePackService.Parse("{\"wageDaysPerMonth\":26}").TaxWithholdingMethod);
			Assert.False(HrTaxWithholding.IsCumulative(null));
			Assert.True(HrTaxWithholding.IsCumulative(HrRulePackService.Parse("{\"taxWithholdingMethod\":\"cumulative\"}")));
		}

		[Fact]
		public void An_unknown_method_is_refused_by_validation()
		{
			const string refusal = "The tax withholding method must be annualised monthly or cumulative";
			Assert.Equal(refusal, HrRulePackService.Validate(new HrRules { TaxWithholdingMethod = "weekly" }));
			Assert.Equal(refusal, HrRulePackService.Validate(new HrRules { TaxWithholdingMethod = "" }));
			// A bare HrRules fails other checks (an empty leave table is not law), so the known methods are proven by
			// never drawing THIS refusal - whatever else a bare pack is refused for.
			Assert.NotEqual(refusal, HrRulePackService.Validate(new HrRules { TaxWithholdingMethod = HrTaxWithholding.Cumulative }));
			Assert.NotEqual(refusal, HrRulePackService.Validate(new HrRules { TaxWithholdingMethod = HrTaxWithholding.AnnualisedMonthly }));
		}

		// ---- source pins: the preview computes tax AFTER overtime, by the pack's method ----

		private static string Src(string rel)
		{
			var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
			while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			return System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, rel));
		}

		[Fact]
		public void Payroll_taxes_after_overtime_by_the_packs_method()
		{
			var src = Src("CrossBuy/BL/AccountingPostingService.cs");
			var ot = src.IndexOf("otPay = R(CrossBuy.BL.Hr.HrOvertimePay.Amount(", StringComparison.Ordinal);
			var taxable = src.IndexOf("HrPayrollTax.TaxableMonth(gross, otPay, latePen, absPen, sickDed, siEmp, excludesSi)", StringComparison.Ordinal);
			Assert.True(ot > 0 && taxable > ot, "tax must be computed after overtime is known");
			Assert.DoesNotContain("gross * 12m", src);                                  // the old month-alone annualisation
			Assert.DoesNotContain("R(gross * sp.TaxRate", src);                         // the old flat rate on gross only
			Assert.Contains("HrTaxWithholding.IsCumulative(rulePack)", src);            // the method is the pack's
			Assert.Contains("s.Year == year && s.Month < month", src);                  // year to date = earlier months, posted
		}

		[Fact]
		public void The_rule_pack_screen_offers_both_methods()
		{
			var view = Src("CrossBuy/Views/Admin/HrRules.cshtml");
			Assert.Contains("name=\"TaxWithholdingMethod\"", view);
			Assert.Contains("value=\"annualisedMonthly\"", view);
			Assert.Contains("value=\"cumulative\"", view);
		}
	}
}
