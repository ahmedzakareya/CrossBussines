using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3b: payment terms on any treatment plan — the deposit, the instalments and their states.
	public class HospitalDentalPlanTermsTests
	{
		private static readonly DateTime First = new(2027, 1, 15);

		[Fact]
		public void The_rest_after_the_deposit_splits_into_equal_parts_and_the_last_takes_the_rounding()
		{
			var s = HospitalDentalPlanTermsRules.Schedule(1000m, 100m, 7, First, 3);
			Assert.Equal(7, s.Count);
			Assert.Equal(128.571m, s[0].Amount);
			Assert.Equal(900m, s.Sum(x => x.Amount));
			Assert.Equal(900m - 128.571m * 6, s[6].Amount);
			Assert.Equal(new DateTime(2027, 7, 15), s[6].DueOn);
		}

		[Fact]
		public void Month_ends_stay_in_their_month()
		{
			var s = HospitalDentalPlanTermsRules.Schedule(300m, null, 3, new DateTime(2027, 1, 31), 3);
			Assert.Equal(new DateTime(2027, 2, 28), s[1].DueOn);
			Assert.Equal(new DateTime(2027, 3, 31), s[2].DueOn);
		}

		[Fact]
		public void No_instalments_no_schedule()
		{
			Assert.Empty(HospitalDentalPlanTermsRules.Schedule(500m, 100m, null, First, 3));
			Assert.Empty(HospitalDentalPlanTermsRules.Schedule(500m, 500m, 3, First, 3));
		}

		[Theory]
		[InlineData(-1, null, false, 100, "A deposit cannot be negative")]
		[InlineData(150, null, false, 100, "The deposit is more than the patient's share of the plan")]
		[InlineData(null, 0, true, 100, "Instalments are 1 to 60")]
		[InlineData(null, 61, true, 100, "Instalments are 1 to 60")]
		[InlineData(null, 3, false, 100, "Choose when the first instalment falls due")]
		[InlineData(100, 3, true, 100, "Nothing is left to split after the deposit")]
		[InlineData(20, 4, true, 100, null)]
		[InlineData(null, null, false, 100, null)]
		public void Terms_are_refused_for_a_reason(int? deposit, int? n, bool withDate, int share, string? why)
			=> Assert.Equal(why, HospitalDentalPlanTermsRules.Refusal(deposit, n, withDate ? First : null, share));

		[Fact]
		public void Payments_cover_the_deposit_first_then_the_instalments_in_order()
		{
			var s = HospitalDentalPlanTermsRules.Schedule(400m, 100m, 3, First, 3);   // 3 × 100
			var today = new DateTime(2027, 2, 20);   // the first two have fallen due
			var st = HospitalDentalPlanTermsRules.States(s, 100m, 250m, today);   // deposit 100, then 150
			Assert.Equal(HospitalInstalmentState.Paid, st[0].State);
			Assert.Equal(HospitalInstalmentState.Overdue, st[1].State);   // half paid and past due: still overdue
			Assert.Equal(50m, st[1].Covered);
			Assert.Equal(HospitalInstalmentState.Upcoming, st[2].State);
			Assert.Equal(300m, HospitalDentalPlanTermsRules.Expected(s, 100m, today));
		}

		[Fact]
		public void A_part_paid_future_instalment_is_partly_paid_and_one_due_today_says_so()
		{
			var s = HospitalDentalPlanTermsRules.Schedule(300m, null, 3, First, 3);
			var st = HospitalDentalPlanTermsRules.States(s, null, 150m, First);
			Assert.Equal(HospitalInstalmentState.Paid, st[0].State);
			Assert.Equal(HospitalInstalmentState.Partly, st[1].State);
			var none = HospitalDentalPlanTermsRules.States(s, null, 0m, First);
			Assert.Equal(HospitalInstalmentState.DueToday, none[0].State);
		}

		[Theory]
		[InlineData(null, 0.0, true)]
		[InlineData(0.0, 0.0, true)]
		[InlineData(50.0, 49.999, false)]
		[InlineData(50.0, 50.0, true)]
		public void The_work_waits_for_the_deposit(double? deposit, double paid, bool met)
			=> Assert.Equal(met, HospitalDentalPlanTermsRules.DepositMet(deposit is double d ? (decimal)d : null, Math.Round((decimal)paid, 3)));
	}
}
