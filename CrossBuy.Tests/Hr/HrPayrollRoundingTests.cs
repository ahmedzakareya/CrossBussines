using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.Models.Context.Admin;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 PHASE 0 item 1 (2026-12-16): HR money rounds at the company currency's precision, not a fixed 2 (or 3).
	// KWD has 3 decimals, EGP 2. Payroll used 2 while gratuity, the provision and tiered leave used 3, so the payroll
	// entry, provision and settlement disagreed by fils. Every figure now goes through HrMoney, built from
	// ICurrencyRounding. Pure functions only: no database, no context.
	// Figures computed by hand: a Kuwaiti wage of 1,000 over 26 wage days is 38.461538... a day.
	// ============================================================================================
	public class HrPayrollRoundingTests
	{
		private static readonly HrMoney Kwd = new(3), Egp = new(2);

		[Fact] public void Kwd_keeps_three_decimals_away_from_zero() => Assert.Equal(1.235m, Kwd.R(1.2345m));
		[Fact] public void Egp_keeps_two_decimals_away_from_zero() => Assert.Equal(1.01m, Egp.R(1.005m));
		[Fact] public void Negative_rounds_away_from_zero_too() => Assert.Equal(-1.235m, Kwd.R(-1.2345m));
		[Fact] public void Down_never_rounds_up() { Assert.Equal(33.333m, Kwd.Down(33.3339m)); Assert.Equal(33.33m, Egp.Down(33.3399m)); }

		private static HrRules KuwaitLike() => new()
		{
			WageDaysPerMonth = 26,
			Gratuity = new HrGratuityRule { FirstYears = 5, FirstDaysPerYear = 15, LaterDaysPerYear = 30, CapMonths = 18 },
		};

		[Fact]
		public void Gratuity_in_kwd_is_exact_to_the_fils()
		{
			// 1000 / 26 = 38.4615384...; 3 years x 15 days = 45 days = 1730.769230...
			var g = HrGratuity.Compute(KuwaitLike(), 3m, 1000m, Kwd);
			Assert.Equal(38.462m, g.DailyWage);
			Assert.Equal(1730.769m, g.FirstPart);
			Assert.Equal(1730.769m, g.OnTermination);
		}

		[Fact]
		public void Gratuity_in_egp_rounds_to_the_piastre()
		{
			var g = HrGratuity.Compute(KuwaitLike(), 3m, 1000m, Egp);
			Assert.Equal(38.46m, g.DailyWage);
			Assert.Equal(1730.77m, g.OnTermination);
		}

		[Fact]
		public void Gratuity_later_years_and_cap_use_the_same_precision()
		{
			// 7 years: 5 x 15 = 75 days + 2 x 30 = 60 days = 135 days x 38.4615384... = 5192.307692...
			var g = HrGratuity.Compute(KuwaitLike(), 7m, 1000m, Kwd);
			Assert.Equal(2884.615m, g.FirstPart);   // 75 x 38.4615384... = 2884.6153846...
			Assert.Equal(2307.692m, g.LaterPart);   // 60 x 38.4615384... = 2307.6923076...
			Assert.Equal(5192.308m, g.OnTermination);
			Assert.Equal(18000m, g.CapAmount);
		}

		private static LoanRow Loan(int id, decimal installment, decimal principal = 1000m) =>
			new(new EmployeeLoan { ID = id, Installment = installment, Principal = principal }, 0m);

		[Fact]
		public void Loan_instalment_truncates_at_the_kwd_fils_not_the_cent()
		{
			var parts = HrLoanService.Allocate(new[] { Loan(1, 33.3339m) }, decimal.MaxValue, 500m, Kwd);
			Assert.Equal(33.333m, Assert.Single(parts).Amount);
		}

		[Fact]
		public void Loan_instalment_truncates_at_the_egp_piastre()
		{
			var parts = HrLoanService.Allocate(new[] { Loan(1, 33.3399m) }, decimal.MaxValue, 500m, Egp);
			Assert.Equal(33.33m, Assert.Single(parts).Amount);
		}

		[Fact]
		public void Loan_cap_clips_and_truncates_without_rounding_up()
		{
			// cap 20.0006: the instalment is clipped to the room left and never rounded past it
			var parts = HrLoanService.Allocate(new[] { Loan(1, 50m), Loan(2, 50m) }, 20.0006m, 500m, Kwd);
			Assert.Equal(20.000m, Assert.Single(parts).Amount);
		}

		[Fact]
		public void Earning_expense_is_the_exact_sum_of_parts_already_at_precision()
		{
			var line = new PayrollEmployeeLine { Gross = 1000.125m, OvertimePay = 12.345m, LatePenalty = 1.001m, AbsencePenalty = 0.002m, SickLeaveDeduction = 3.333m };
			Assert.Equal(1008.134m, line.EarningExpense);   // used to round to 1008.13 and drop a fils against the payslip
		}

		[Fact]
		public void Encashable_amount_follows_the_currency()
		{
			var rate = 1000m / 30m;   // 33.3333...: the rate stays unrounded, the amount rounds once
			Assert.Equal(333.333m, new EncashableBalance { RemainingDays = 10, DailyRate = rate, Decimals = 3 }.Amount);
			Assert.Equal(333.33m, new EncashableBalance { RemainingDays = 10, DailyRate = rate, Decimals = 2 }.Amount);
		}

		[Fact]
		public void Provision_adjustment_follows_the_currency()
		{
			Assert.Equal(0.005m, new ProvisionPreview { TargetAmount = 100.0054m, CurrentBalance = 100m, Decimals = 3 }.Adjustment);
			Assert.Equal(0.01m, new ProvisionPreview { TargetAmount = 100.0054m, CurrentBalance = 100m, Decimals = 2 }.Adjustment);
		}
	}
}
