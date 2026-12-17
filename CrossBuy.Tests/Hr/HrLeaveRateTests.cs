using CrossBuy.BL;
using CrossBuy.BL.Hr;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 item 6 (2026-12-18): the leave daily wage comes from the country rule pack (wage days per month and wage
	// basis), never a fixed 30, and no pack means no figure. Pure functions plus source pins: no database, no context.
	// Figures by hand: Kuwait 1,300 total / 26 = 50; UAE basic 1,000 / 30 = 33.333...; the old rule gave 1,300 / 30.
	// ============================================================================================
	public class HrLeaveRateTests
	{
		private static readonly HrMoney Kwd = new(3);
		private static HrRules Kuwait() => new() { WageDaysPerMonth = 26, WageBasis = "total" };
		private static HrRules Uae() => new() { WageDaysPerMonth = 30, WageBasis = "basic" };

		[Fact] public void Kuwait_divides_the_total_wage_by_26() => Assert.Equal(50m, HrLeaveRate.Daily(Kuwait(), 1000m, 1300m));
		[Fact] public void Not_the_old_fixed_30() => Assert.NotEqual(1300m / 30m, HrLeaveRate.Daily(Kuwait(), 1000m, 1300m));
		[Fact] public void Uae_uses_the_basic_wage() => Assert.Equal(1000m / 30m, HrLeaveRate.Daily(Uae(), 1000m, 1300m));
		[Fact] public void Basis_is_case_insensitive() => Assert.Equal(1000m / 26m, HrLeaveRate.Daily(new HrRules { WageDaysPerMonth = 26, WageBasis = "BASIC" }, 1000m, 1300m));
		[Fact] public void No_pack_is_no_figure() => Assert.Equal(0m, HrLeaveRate.Daily(null, 1000m, 1300m));
		[Fact] public void Zero_wage_days_is_no_figure() => Assert.Equal(0m, HrLeaveRate.Daily(new HrRules { WageDaysPerMonth = 0 }, 1000m, 1300m));
		[Fact] public void No_pay_is_no_figure() => Assert.Equal(0m, HrLeaveRate.Daily(Kuwait(), 0m, 0m));
		[Fact] public void The_rate_is_not_rounded() => Assert.Equal(1000m / 30m, HrLeaveRate.Daily(Uae(), 1000m, 0m));

		[Fact]
		public void Twelve_kuwaiti_days_round_once_to_the_fils()
		{
			// 1,250 / 26 = 48.0769230...; x 12 = 576.923076... -> 576.923 (rounding the rate first would give 576.924)
			var rate = HrLeaveRate.Daily(Kuwait(), 0m, 1250m);
			Assert.Equal(576.923m, Kwd.R(12 * rate));
			Assert.Equal(576.923m, new EncashableBalance { RemainingDays = 12, DailyRate = rate, Decimals = 3 }.Amount);
		}

		// ---- source pins: the service reads the pack and the date, and every valuation refuses without a pack ----
		private static string Src(string rel)
		{
			var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
			while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			return System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, rel));
		}

		[Fact]
		public void Service_has_no_fixed_30_and_no_today_in_the_rate()
		{
			var s = Src("CrossBuy/BL/LeaveAccrualService.cs");
			Assert.DoesNotContain("/ 30m", s);
			Assert.Contains("HrLeaveRate.Daily(rules", s);
			Assert.Contains("ForAsync(employeeId, asOf)", s);
		}

		[Fact]
		public void Every_valuation_refuses_without_a_pack()
		{
			var s = Src("CrossBuy/BL/LeaveAccrualService.cs");
			Assert.Contains("if (rules == null) return (false, NoRulePackError);", s);       // encashment
			Assert.Contains("if (pv.NoRulePack) return (false, NoRulePackError);", s);       // provision post
			var f = Src("CrossBuy/BL/FinalSettlementService.cs");
			Assert.Contains("if (pv.NoRulePack) return (false, LeaveAccrualService.NoRulePackError);", f);   // settlement post
			Assert.Contains("DailyRateAsync(employeeId, terminationDate)", f);
			// preview AND post value the leave at the termination date; the no-date ("today") overload is never used here
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(f, @"GetEncashableBalancesAsync\(employeeId, terminationDate\)").Count);
			Assert.DoesNotContain("GetEncashableBalancesAsync(employeeId)", f);
		}
	}
}
