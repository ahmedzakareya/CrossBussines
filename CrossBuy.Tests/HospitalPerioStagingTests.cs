using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// DENTAL PHASE 1 — specialty records: the periodontitis stage a perio exam suggests (2017 AAP/EFP). What must never
	// happen: a mid-buccal or mid-lingual recession read as interdental loss; a deep pocket alone (no loss) staged; a
	// complexity factor lifting stage I; mobility lifting anything below stage III; a molar–incisor pattern from one tooth.
	// ==========================================================================================
	public class HospitalPerioStagingTests
	{
		// sites in the stored order DB·B·MB·DL·L·ML
		private static HospitalPerioTooth T(int tooth, string depths, string recession = "0,0,0,0,0,0", int? mobility = null, int? furcation = null) =>
			new() { Tooth = tooth, Depths = depths, Recession = recession, Bleeding = "000000", Mobility = mobility, Furcation = furcation };

		private static readonly string Healthy = "2,1,2,2,1,2";

		[Fact]
		public void No_interdental_loss_suggests_no_stage_even_with_buccal_recession_or_a_deep_pocket()
		{
			// 3 mm of recession at mid-buccal (site 1) is not interdental: no periodontitis on that alone
			var s = HospitalPerioStaging.Suggest(new[] { T(16, "0,2,0,0,1,0", "0,3,0,0,0,0"), T(11, "0,1,0,0,1,0") });
			Assert.Null(s.Stage); Assert.Null(s.Extent); Assert.Equal(2, s.TeethProbed); Assert.Equal(0, s.TeethInvolved);
			Assert.Empty(HospitalPerioStaging.Suggest(Array.Empty<HospitalPerioTooth>()).Reasons);
		}

		[Theory]
		[InlineData("1,1,0,0,1,0", 1)]   // DB 1 mm
		[InlineData("0,1,2,0,1,0", 1)]   // MB 2 mm
		[InlineData("0,1,0,3,1,0", 2)]   // DL 3 mm
		[InlineData("0,1,0,0,1,4", 2)]   // ML 4 mm
		[InlineData("5,1,0,0,1,0", 3)]   // 5 mm
		[InlineData("0,1,0,9,1,0", 3)]
		public void Severity_follows_the_worst_interdental_attachment_loss(string depths, int stage)
		{
			// depth + recession = loss: here the recession is 0, so the depth is the loss
			var s = HospitalPerioStaging.Suggest(new[] { T(36, depths) });
			Assert.Equal(stage, s.Stage);
			Assert.StartsWith("loss:", s.Reasons[0]);
		}

		[Fact]
		public void Recession_adds_to_the_pocket_for_the_loss()
		{
			var s = HospitalPerioStaging.Suggest(new[] { T(46, "3,2,2,2,2,2", "2,0,0,0,0,0") });   // DB 3 + 2 = 5 mm
			Assert.Equal(3, s.Stage); Assert.Equal(5, s.MaxInterdentalLoss);
		}

		[Fact]
		public void A_deep_pocket_or_furcation_lifts_stage_two_to_three_but_never_stage_one()
		{
			Assert.Equal(3, HospitalPerioStaging.Suggest(new[] { T(26, "3,6,3,3,2,3") }).Stage);                        // CAL 3 (II) + PD 6 → III
			Assert.Contains("depth:6", HospitalPerioStaging.Suggest(new[] { T(26, "3,6,3,3,2,3") }).Reasons);
			Assert.Equal(3, HospitalPerioStaging.Suggest(new[] { T(36, "4,3,3,3,2,3", furcation: 2) }).Stage);          // furcation II → III
			Assert.Equal(2, HospitalPerioStaging.Suggest(new[] { T(36, "4,3,3,3,2,3", furcation: 1) }).Stage);          // class I does not
			// stage I with a 6 mm mid-buccal pocket: the loss is 1–2 mm, complexity does not apply
			Assert.Equal(1, HospitalPerioStaging.Suggest(new[] { T(14, "2,6,1,1,1,1") }).Stage);
		}

		[Fact]
		public void Mobility_lifts_only_stage_three_to_four()
		{
			Assert.Equal(4, HospitalPerioStaging.Suggest(new[] { T(31, "5,3,5,4,3,4", mobility: 2) }).Stage);
			Assert.Contains("mobility:2", HospitalPerioStaging.Suggest(new[] { T(31, "5,3,5,4,3,4", mobility: 2) }).Reasons);
			Assert.Equal(3, HospitalPerioStaging.Suggest(new[] { T(31, "5,3,5,4,3,4", mobility: 1) }).Stage);
			Assert.Equal(2, HospitalPerioStaging.Suggest(new[] { T(31, "3,2,3,3,2,3", mobility: 3) }).Stage);
			// II → III by a deep pocket, then III → IV by mobility
			Assert.Equal(4, HospitalPerioStaging.Suggest(new[] { T(31, "4,6,4,3,2,3", mobility: 2) }).Stage);
		}

		[Fact]
		public void Extent_is_localized_under_thirty_percent_else_generalized_and_molar_incisor_needs_two_teeth()
		{
			// 2 involved of 10 probed = 20% → localized (a premolar among them, so not the molar–incisor pattern)
			var teeth = new List<HospitalPerioTooth> { T(14, "4,2,2,2,2,2"), T(16, "4,2,2,2,2,2") };
			teeth.AddRange(new[] { 11, 12, 13, 21, 22, 23, 24, 26 }.Select(n => T(n, Healthy.Replace("2", "0").Replace("1", "0"))));
			var s = HospitalPerioStaging.Suggest(teeth);
			Assert.Equal("L", s.Extent); Assert.Equal(2, s.TeethInvolved); Assert.Equal(10, s.TeethProbed);
			// 3 of 10 = 30% → generalized (the threshold is "under 30%")
			teeth[2] = T(11, "3,1,1,1,1,1");
			Assert.Equal(3, HospitalPerioStaging.Suggest(teeth).TeethInvolved);
			Assert.Equal("G", HospitalPerioStaging.Suggest(teeth).Extent);
			// only first molars and incisors, two or more → molar–incisor pattern; one tooth alone is localized
			Assert.Equal("MI", HospitalPerioStaging.Suggest(new[] { T(16, "5,2,2,2,2,2"), T(41, "4,2,2,2,2,2"), T(14, "0,0,0,0,0,0"), T(24, "0,0,0,0,0,0") }).Extent);
			Assert.Equal("L", HospitalPerioStaging.Suggest(new[] { T(16, "5,2,2,2,2,2"), T(14, "0,0,0,0,0,0"), T(24, "0,0,0,0,0,0"), T(15, "0,0,0,0,0,0") }).Extent);
			Assert.False(HospitalPerioStaging.MolarIncisor(55));   // a primary molar is not
			Assert.True(HospitalPerioStaging.MolarIncisor(46) && HospitalPerioStaging.MolarIncisor(32) && !HospitalPerioStaging.MolarIncisor(17));
		}

		[Fact]
		public void An_unreadable_tooth_is_skipped_and_a_tooth_listed_twice_counts_once()
		{
			var s = HospitalPerioStaging.Suggest(new[] { T(36, "bad"), T(46, "3,2,2,2,2,2"), T(46, "9,9,9,9,9,9") });
			Assert.Equal(1, s.TeethProbed); Assert.Equal(2, s.Stage);
			Assert.Equal("IV", HospitalPerioStaging.Roman(4)); Assert.Equal("", HospitalPerioStaging.Roman(0));
		}
	}
}
