using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1, item 22: the lease service's pure rules. Database-free.
	//  - six different accounts (mirrors CK_Leases_Accounts): two equal accounts would net a posting to nothing;
	//  - the stored schedule must BE the plan, chain included (a row CHECK cannot see a broken chain);
	//  - each month's entry balances and leaves out zero lines.
	public class AccountingItem22LeaseServiceTests
	{
		static Dictionary<string, int> Six() => new()
		{
			["rouAssetAccountId"] = 1, ["rouAccumDepAccountId"] = 2, ["liabilityAccountId"] = 3,
			["interestAccountId"] = 4, ["depreciationAccountId"] = 5, ["paymentAccountId"] = 6,
		};

		[Fact]
		public void Six_different_accounts_pass()
			=> Assert.Null(LeaseService.RepeatedAccountField(Six()));

		[Theory]
		[InlineData("interestAccountId", "liabilityAccountId")]      // no interest expense, no accretion
		[InlineData("depreciationAccountId", "rouAccumDepAccountId")] // no depreciation, no write-down
		[InlineData("paymentAccountId", "rouAssetAccountId")]
		[InlineData("paymentAccountId", "rouAccumDepAccountId")]
		[InlineData("paymentAccountId", "liabilityAccountId")]
		[InlineData("depreciationAccountId", "interestAccountId")]
		[InlineData("rouAccumDepAccountId", "rouAssetAccountId")]
		public void Any_two_equal_accounts_are_refused_on_the_later_field(string later, string earlier)
		{
			var picked = Six();
			picked[later] = picked[earlier];
			Assert.Equal(later, LeaseService.RepeatedAccountField(picked));
		}

		[Theory]
		[InlineData("rouAssetAccountId")]
		[InlineData("rouAccumDepAccountId")]
		public void A_cash_or_bank_account_is_refused_for_the_right_of_use_asset_and_its_depreciation(string field)
		{
			Assert.Equal(CashAccounts.Refusal, LeaseService.CashRefusal(field, isCash: true));
			Assert.Null(LeaseService.CashRefusal(field, isCash: false));
		}

		[Theory]
		[InlineData("paymentAccountId")]      // the payment side IS cash or bank (or a payable)
		[InlineData("liabilityAccountId")]
		[InlineData("interestAccountId")]
		[InlineData("depreciationAccountId")]
		public void The_other_sides_are_not_held_to_the_cash_rule(string field)
			=> Assert.Null(LeaseService.CashRefusal(field, isCash: true));

		[Fact]
		public void The_five_lease_roles_have_no_default_code_and_the_two_asset_sides_refuse_cash()
		{
			var lease = new[] { AccountRole.RightOfUseAsset, AccountRole.LeaseAccumDepreciation, AccountRole.LeaseLiability, AccountRole.LeaseInterestExpense, AccountRole.LeaseDepreciationExpense };
			Assert.All(lease, r => Assert.False(AccountRoles.Info(r).HasDefault));   // unmapped => the field starts empty, never a guess
			Assert.Equal(new[] { "ASSET", "ASSET", "LIAB", "EXP", "EXP" }, lease.Select(r => AccountRoles.Info(r).TypeCode).ToArray());
			Assert.Equal(new[] { true, true, false, false, false }, lease.Select(r => AccountRoles.Info(r).NoCash).ToArray());
			// the roles that existed before keep their default codes
			Assert.All(new[] { AccountRole.ArControl, AccountRole.ApControl, AccountRole.RetainedEarnings }, r => Assert.True(AccountRoles.Info(r).HasDefault));
		}

		static LeasePlan Plan() => LeaseMath.Plan(new DateTime(2026, 1, 15), 24, 1000m, 0.06m, LeaseTimings.Arrears, 500m, 2);

		static List<LeaseScheduleLine> Stored(LeasePlan p) => p.Months.Select(m => new LeaseScheduleLine
		{
			No = m.No, PeriodDate = m.PeriodDate, OpeningLiability = m.Opening, Interest = m.Interest, Payment = m.Payment,
			Principal = m.Principal, ClosingLiability = m.Closing, Depreciation = m.Depreciation,
		}).ToList();

		[Fact]
		public void The_plan_stored_as_it_is_has_no_break()
		{
			var p = Plan();
			Assert.Null(LeaseService.ScheduleBreak(p, Stored(p)));
		}

		[Fact]
		public void A_broken_chain_is_found_even_when_every_row_is_internally_consistent()
		{
			var p = Plan();
			var s = Stored(p);
			// month 7 opens one unit higher; principal and interest move with it, so the row still passes
			// CK_LeaseScheduleLines_Arithmetic (payment = interest + principal; closing = opening - principal)
			s[6].OpeningLiability += 1m; s[6].Principal += 1m; s[6].Interest -= 1m;
			Assert.Equal(s[6].Payment, s[6].Interest + s[6].Principal);
			Assert.Equal(s[6].ClosingLiability, s[6].OpeningLiability - s[6].Principal);
			Assert.Equal(7, LeaseService.ScheduleBreak(p, s));
		}

		[Fact]
		public void A_first_month_that_does_not_open_at_the_liability_is_a_break()
		{
			var p = Plan();
			var s = Stored(p);
			s[0].OpeningLiability += 0.01m; s[0].Principal += 0.01m; s[0].Interest -= 0.01m;
			Assert.Equal(1, LeaseService.ScheduleBreak(p, s));
		}

		[Fact]
		public void A_missing_month_or_a_moved_date_is_a_break()
		{
			var p = Plan();
			var s = Stored(p);
			s.RemoveAt(s.Count - 1);
			Assert.Equal(0, LeaseService.ScheduleBreak(p, s));
			s = Stored(p);
			s[3].PeriodDate = s[3].PeriodDate.AddDays(-1);
			Assert.Equal(4, LeaseService.ScheduleBreak(p, s));
			s = Stored(p);
			s[10].Depreciation += 0.01m;
			Assert.Equal(11, LeaseService.ScheduleBreak(p, s));
		}

		static Lease Terms(int? costCenter = 9) => new()
		{
			RouAssetAccountId = 1, RouAccumDepAccountId = 2, LiabilityAccountId = 3,
			InterestAccountId = 4, DepreciationAccountId = 5, PaymentAccountId = 6, CostCenterId = costCenter,
		};

		[Fact]
		public void Every_month_entry_balances_and_puts_each_amount_on_its_account()
		{
			var p = Plan();
			foreach (var line in Stored(p))
			{
				var j = LeaseService.MonthLines(Terms(), line);
				Assert.Equal(j.Sum(x => x.Debit), j.Sum(x => x.Credit));
				Assert.Equal(line.Interest, j.Where(x => x.AccountId == 4).Sum(x => x.Debit));
				Assert.Equal(line.Principal, j.Where(x => x.AccountId == 3).Sum(x => x.Debit));
				Assert.Equal(line.Payment, j.Where(x => x.AccountId == 6).Sum(x => x.Credit));
				Assert.Equal(line.Depreciation, j.Where(x => x.AccountId == 5).Sum(x => x.Debit));
				Assert.Equal(line.Depreciation, j.Where(x => x.AccountId == 2).Sum(x => x.Credit));
				Assert.All(j, x => Assert.True(x.Debit == 0 || x.Credit == 0));
				// the cost centre rides the two expense lines only
				Assert.All(j, x => Assert.Equal(x.AccountId is 4 or 5 ? 9 : (int?)null, x.CostCenterId));
			}
		}

		[Fact]
		public void Zero_amounts_leave_no_line()
		{
			// a zero rate: no interest; the whole payment is principal
			var line = new LeaseScheduleLine { No = 1, OpeningLiability = 1300m, Interest = 0m, Payment = 100m, Principal = 100m, ClosingLiability = 1200m, Depreciation = 0m };
			var j = LeaseService.MonthLines(Terms(null), line);
			Assert.Equal(new[] { 3, 6 }, j.Select(x => x.AccountId).OrderBy(x => x).ToArray());
			Assert.DoesNotContain(j, x => x.Debit == 0 && x.Credit == 0);
		}
	}
}
