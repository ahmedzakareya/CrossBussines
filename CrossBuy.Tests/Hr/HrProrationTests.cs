using CrossBuy.BL.Hr;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 item 5a (2026-12-18): joiners and leavers are paid their share of the month, on the pack's ProrationBasis.
	// Pure + source pins: no database. Days by hand: 1 Jul 2026 is a Wednesday; July has 9 Fri/Sat, so 22 working days.
	// ============================================================================================
	public class HrProrationTests
	{
		private static readonly HrRules Cal = new();   // ProrationBasis defaults to calendar
		private static HrRules Wage(decimal days = 26) => new() { ProrationBasis = HrProration.WageDays, WageDaysPerMonth = days, Weekend = new() { "Friday", "Saturday" } };
		private static readonly DateTime LongAgo = new(2020, 1, 1);

		[Fact] public void Default_basis_is_calendar_days() => Assert.Equal(HrProration.Calendar, new HrRules().ProrationBasis);

		[Fact]
		public void Full_month_is_exactly_one()
		{
			var s = HrProration.For(Cal, LongAgo, null, 2026, 7);
			Assert.True(s.Full); Assert.Equal(1m, s.Fraction); Assert.Equal(31m, s.PaidDays);
			Assert.True(HrProration.For(Wage(), LongAgo, null, 2026, 7).Full);
		}

		[Fact]
		public void Joiner_on_the_tenth_of_a_thirty_day_month_is_paid_21_of_30()
		{
			var s = HrProration.For(Cal, new DateTime(2026, 9, 10), null, 2026, 9);
			Assert.Equal(21m, s.PaidDays); Assert.Equal(30m, s.PeriodDays); Assert.Equal(21m / 30m, s.Fraction); Assert.False(s.Full);
		}

		[Fact]
		public void Leaver_on_the_23rd_of_july_is_paid_23_of_31()
		{
			var s = HrProration.For(Cal, LongAgo, new DateTime(2026, 7, 23), 2026, 7);
			Assert.Equal(23m, s.PaidDays); Assert.Equal(31m, s.PeriodDays); Assert.Equal(23m / 31m, s.Fraction);
		}

		[Fact]
		public void The_final_month_is_paid_exactly_once()
		{
			// left 23 Jul: June full, July 23/31, August nothing; the settlement adds no salary days (pinned below)
			var left = new DateTime(2026, 7, 23);
			Assert.Equal(1m, HrProration.For(Cal, LongAgo, left, 2026, 6).Fraction);
			Assert.Equal(23m / 31m, HrProration.For(Cal, LongAgo, left, 2026, 7).Fraction);
			Assert.Equal(0m, HrProration.For(Cal, LongAgo, left, 2026, 8).Fraction);
		}

		[Fact] public void Future_joiner_earns_nothing_this_month() => Assert.Equal(0m, HrProration.For(Cal, new DateTime(2026, 8, 3), null, 2026, 7).Fraction);

		[Fact]
		public void Joined_and_left_in_the_same_month()
		{
			var s = HrProration.For(Cal, new DateTime(2026, 7, 10), new DateTime(2026, 7, 20), 2026, 7);
			Assert.Equal(11m, s.PaidDays); Assert.Equal(11m / 31m, s.Fraction);
		}

		[Fact]
		public void Wage_days_count_working_days_over_the_packs_wage_days()
		{
			// 15..31 Jul 2026 without Fri/Sat = 15,16,19,20,21,22,23,26,27,28,29,30 = 12 days; 12 / 26
			var s = HrProration.For(Wage(), new DateTime(2026, 7, 15), null, 2026, 7);
			Assert.Equal(12m, s.PaidDays); Assert.Equal(26m, s.PeriodDays); Assert.Equal(12m / 26m, s.Fraction);
		}

		[Fact] public void Wage_days_never_pay_more_than_a_month() => Assert.Equal(1m, HrProration.For(Wage(20), new DateTime(2026, 7, 2), null, 2026, 7).Fraction);   // 21 worked / 20

		[Fact]
		public void An_unknown_basis_is_refused_and_the_two_known_ones_accepted()
		{
			Assert.NotNull(HrRulePackService.Validate(new HrRules { ProrationBasis = "weekly" }));
			Assert.True(HrProration.IsKnown("calendar")); Assert.True(HrProration.IsKnown("wageDays")); Assert.True(HrProration.IsKnown(null));
		}

		[Fact]
		public void A_leavers_overtime_is_priced_on_the_full_monthly_wage()
		{
			// Kuwait-like: 1,300 total, 26 wage days, 8 h, working-day overtime 125%. Left 23 Jul: gross is 23/31 of the
			// month, but 10 overtime hours are worth 1300 / 26 / 8 = 6.25 an hour x 125% x 10 = 78.125, the same as in a full month.
			var r = new HrRules { WageDaysPerMonth = 26, HoursPerDay = 8 }; r.Overtime.WorkingDayPct = 125;
			var share = HrProration.For(Cal, LongAgo, new DateTime(2026, 7, 23), 2026, 7);
			var proratedGross = new HrMoney(3).R(1300m * share.Fraction);
			Assert.Equal(78.125m, new HrMoney(3).R(HrOvertimePay.Amount(r, 1300m, 600, 0, 0)));   // payroll rounds it once, at KWD 3
			Assert.NotEqual(HrOvertimePay.Amount(r, 1300m, 600, 0, 0), HrOvertimePay.Amount(r, proratedGross, 600, 0, 0));
			Assert.True(share.Fraction < 1m);
		}

		// ---- source pins ----
		private static string Src(string rel)
		{
			var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
			while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			return System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, rel));
		}

		[Fact]
		public void Payroll_prorates_and_includes_the_months_leavers()
		{
			var s = Src("CrossBuy/BL/AccountingPostingService.cs");
			Assert.Contains("HrProration.For(rulePack, e.DateOfJoining, leftDay, year, month)", s);
			Assert.Contains("_context.FinalSettlements", s);
			Assert.Contains("p.NotStarted.Add(", s);
			Assert.Contains("IsBasic(rp) ? R(pay.Basic) : fullGross", s);   // overtime's hourly rate stays on the full month
			Assert.Contains("HrOvertimePay.Amount(rp, wageBase, otW, otR, otH)", s);
		}

		[Fact]
		public void The_settlement_never_pays_days_of_salary()
		{
			var f = Src("CrossBuy/BL/FinalSettlementService.cs");
			Assert.DoesNotContain("DaysInMonth", f);
			Assert.DoesNotContain("HrProration", f);
			Assert.DoesNotContain("PaidDays", f);
		}
	}
}
