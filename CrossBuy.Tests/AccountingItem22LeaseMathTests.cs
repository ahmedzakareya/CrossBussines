using System;
using System.Linq;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 22: IFRS 16 leases, the pure arithmetic. Database-free. The expected present values are
	// the textbook annuity figures (1,000 a month, 36 months, 6% a year => 32,871.02 in arrears).
	public class AccountingItem22LeaseMathTests
	{
		static readonly DateTime Start = new(2026, 1, 15);

		[Theory]
		[InlineData(1000, 36, 0.06, "Arrears", 2, 32871.02)]
		[InlineData(1000, 36, 0.06, "Advance", 2, 33035.37)]
		[InlineData(1000, 36, 0.06, "Arrears", 3, 32871.016)]
		[InlineData(250, 60, 0.05, "Arrears", 3, 13247.677)]
		[InlineData(77.777, 13, 0, "Arrears", 3, 1011.101)]     // a zero rate: the plain sum
		[InlineData(77.777, 13, 0, "Advance", 3, 1011.101)]
		public void Present_value_matches_the_annuity_figure(double p, int n, double rate, string timing, int dp, double expected)
		{
			Assert.Equal((decimal)expected, LeaseMath.PresentValue((decimal)p, n, (decimal)rate, timing, dp));
		}

		[Theory]
		[InlineData(1000, 36, 0.06, "Arrears", 2, 500)]
		[InlineData(1000, 36, 0.06, "Advance", 2, 0)]
		[InlineData(1000, 36, 0.06, "Arrears", 3, 0)]
		[InlineData(333.333, 47, 0.0725, "Advance", 3, 1234.567)]
		[InlineData(10, 120, 0.11, "Arrears", 0, 7)]             // a whole-unit currency over ten years
		[InlineData(77.777, 13, 0, "Arrears", 3, 0)]
		public void The_liability_closes_at_zero_and_every_figure_adds_up(double p, int n, double rate, string timing, int dp, double idc)
		{
			var pay = (decimal)p;
			var plan = LeaseMath.Plan(Start, n, pay, (decimal)rate, timing, (decimal)idc, dp);
			Assert.Equal(n, plan.Months.Count);
			Assert.Equal(0m, plan.Months[^1].Closing);
			Assert.Equal(plan.Liability + (decimal)idc, plan.RightOfUse);
			Assert.Equal(plan.RightOfUse, plan.TotalDepreciation);
			Assert.Equal(pay * n, plan.Liability + plan.TotalInterest);          // what is paid = the debt + its interest
			for (var i = 0; i < n; i++)
			{
				var m = plan.Months[i];
				Assert.Equal(i + 1, m.No);
				Assert.Equal(m.Payment, m.Interest + m.Principal);
				Assert.Equal(m.Opening - m.Principal, m.Closing);
				if (i > 0) Assert.Equal(plan.Months[i - 1].Closing, m.Opening);
				Assert.True(m.Interest >= 0m, $"month {m.No}: negative interest {m.Interest}");
				Assert.True(m.Depreciation >= 0m, $"month {m.No}: negative depreciation {m.Depreciation}");
				Assert.Equal(m.Interest, Math.Round(m.Interest, dp));                 // never more decimals than the currency
				Assert.Equal(m.Depreciation, Math.Round(m.Depreciation, dp));
			}
			Assert.Equal(plan.Liability, plan.Months[0].Opening);
		}

		[Fact]
		public void Arrears_interest_runs_on_the_opening_balance_without_compounding_the_rounding()
		{
			var m1 = LeaseMath.Plan(Start, 36, 1000m, 0.06m, LeaseTimings.Arrears, 0m, 2).Months[0];
			Assert.Equal(32871.02m, m1.Opening);
			Assert.Equal(164.35m, m1.Interest);       // the exact balances rounded: 32,871.02 -> 32,035.37
			Assert.Equal(835.65m, m1.Principal);
			Assert.Equal(32035.37m, m1.Closing);
		}

		[Fact]
		public void Advance_interest_runs_on_the_balance_after_the_payment_and_the_last_month_has_none()
		{
			var plan = LeaseMath.Plan(Start, 36, 1000m, 0.06m, LeaseTimings.Advance, 0m, 2);
			Assert.Equal(160.18m, plan.Months[0].Interest);      // (33,035.37 - 1,000) x 0.5%
			Assert.Equal(0m, plan.Months[^1].Interest);
			Assert.Equal(1000m, plan.Months[^1].Opening);
		}

		[Fact]
		public void Depreciation_is_straight_line_and_the_last_month_takes_the_remainder()
		{
			var plan = LeaseMath.Plan(Start, 36, 1000m, 0.06m, LeaseTimings.Arrears, 500m, 2);
			Assert.All(plan.Months.Take(35), m => Assert.Equal(926.97m, m.Depreciation));   // 33,371.02 / 36, cut
			Assert.Equal(927.07m, plan.Months[^1].Depreciation);
		}

		[Fact]
		public void Arrears_posts_at_month_end_and_advance_on_the_first()
		{
			Assert.Equal(new DateTime(2026, 1, 31), LeaseMath.PeriodDate(Start, 1, LeaseTimings.Arrears));
			Assert.Equal(new DateTime(2026, 2, 28), LeaseMath.PeriodDate(Start, 2, LeaseTimings.Arrears));
			Assert.Equal(new DateTime(2028, 12, 31), LeaseMath.PeriodDate(Start, 36, LeaseTimings.Arrears));
			Assert.Equal(new DateTime(2026, 1, 1), LeaseMath.PeriodDate(Start, 1, LeaseTimings.Advance));
			Assert.Equal(new DateTime(2026, 3, 1), LeaseMath.PeriodDate(Start, 3, LeaseTimings.Advance));
		}

		[Fact]
		public void Short_term_exemption_and_bad_input_are_refused()
		{
			Assert.Equal(13, LeaseMath.MinTermMonths);
			Assert.Throws<ArgumentOutOfRangeException>(() => LeaseMath.PresentValue(100m, 0, 0.05m, LeaseTimings.Arrears, 2));
			Assert.Throws<ArgumentOutOfRangeException>(() => LeaseMath.PresentValue(100m, 24, 0.05m, "Monthly", 2));
			Assert.False(LeaseTimings.IsKnown(null));
			Assert.True(LeaseTimings.IsKnown(LeaseTimings.Advance));
		}
	}
}
