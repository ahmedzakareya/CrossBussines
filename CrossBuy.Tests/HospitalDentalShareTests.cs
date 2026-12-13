using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// DENTAL PHASE 3a — the dentist's share of dental work, with no database: which bill lines are his on a patient's
	// general bill, and how a lab cost is taken out before the percent.
	// ==========================================================================================
	public class HospitalDentalShareTests
	{
		[Fact]
		public void A_dentists_lines_on_a_general_bill_are_his_alone_and_his_visit_bills_stay_whole()
		{
			var map = HospitalFeeRules.DentistBills(new[] { 10 }, new[] { (20, 201), (20, 202), (10, 101), (30, 301) });
			Assert.Null(map[10]);                                    // a bill of his own visits counts whole
			Assert.Equal(new[] { 201, 202 }, map[20]!.OrderBy(x => x));   // on a general bill, only his lines
			Assert.Equal(new[] { 301 }, map[30]!);
			Assert.Equal(3, map.Count);
		}

		[Fact]
		public void The_lab_cost_is_split_by_what_each_part_billed_and_never_makes_a_share_negative()
		{
			// a crown billed 100: 60 to the patient, 40 to the payer; the lab charged 30
			Assert.Equal(18m, HospitalFeeRules.LabPart(30m, 60m, 100m, 60m, 3));
			Assert.Equal(12m, HospitalFeeRules.LabPart(30m, 40m, 100m, 40m, 3));
			// collected less than the lab part: the deduction stops at what was collected
			Assert.Equal(5m, HospitalFeeRules.LabPart(30m, 60m, 100m, 5m, 3));
			Assert.Equal(0m, HospitalFeeRules.LabPart(0m, 60m, 100m, 60m, 3));
			Assert.Equal(0m, HospitalFeeRules.LabPart(30m, 0m, 100m, 0m, 3));

			var rule = new HospitalFeeRule { Basis = HospitalFeeBasis.Percent, Value = 40, DeductLabCost = true };
			// 40% of (60 − 18) = 16.8
			Assert.Equal(16.8m, HospitalFeeRules.Share(rule, HospitalFeePart.Patient, 60m - HospitalFeeRules.LabPart(30m, 60m, 100m, 60m, 3), 1, true, 3));
		}
	}
}
