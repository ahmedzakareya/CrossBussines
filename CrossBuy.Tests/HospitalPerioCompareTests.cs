using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1: perio compare's rules. DB-free (no test database: owner's rule).
	public class HospitalPerioCompareTests
	{
		private static HospitalPerioTooth T(int tooth, string depths, string recession = "0,0,0,0,0,0", string bleeding = "000000", int? mobility = null) =>
			new() { Tooth = tooth, Depths = depths, Recession = recession, Bleeding = bleeding, Mobility = mobility };

		[Fact]
		public void A_site_counts_as_changed_only_at_two_millimetres_or_more()
		{
			var before = new[] { T(16, "3,3,3,3,3,3") };
			var after = new[] { T(16, "4,5,3,1,3,3") };   // +1 (noise), +2 (worse), 0, −2 (better)
			var r = HospitalPerioCompareRules.Compare(before, after);
			Assert.Equal(6, r.SitesCompared);
			var w = Assert.Single(r.Worse); Assert.Equal((16, 1, 3, 5), (w.Tooth, w.Site, w.DepthBefore, w.DepthAfter));
			var b = Assert.Single(r.Better); Assert.Equal((16, 3, -2), (b.Tooth, b.Site, b.DepthChange));
		}

		[Fact]
		public void Attachment_loss_is_depth_plus_recession_so_recession_alone_can_worsen_a_site()
		{
			// the pocket stayed 3 mm but the gum receded 2 mm: attachment was lost
			var r = HospitalPerioCompareRules.Compare(new[] { T(36, "3,3,3,3,3,3") }, new[] { T(36, "3,3,3,3,3,3", "0,2,0,0,0,0") });
			var w = Assert.Single(r.Worse);
			Assert.Equal((1, 0, 3, 5), (w.Site, w.DepthChange, w.LossBefore, w.LossAfter));
			Assert.Empty(r.Better);
		}

		[Fact]
		public void Worse_wins_when_one_measure_rose_and_the_other_fell()
		{
			// pocket −2 (shrinkage) but recession +4: loss +2 — the site is worse, not better
			var r = HospitalPerioCompareRules.Compare(new[] { T(11, "5,3,3,3,3,3") }, new[] { T(11, "3,3,3,3,3,3", "4,0,0,0,0,0") });
			Assert.Single(r.Worse); Assert.Empty(r.Better);
		}

		[Fact]
		public void Teeth_probed_in_only_one_exam_are_listed_not_compared()
		{
			var r = HospitalPerioCompareRules.Compare(new[] { T(16, "3,3,3,3,3,3"), T(17, "3,3,3,3,3,3") }, new[] { T(16, "3,3,3,3,3,3"), T(26, "3,3,3,3,3,3") });
			Assert.Equal(6, r.SitesCompared);
			Assert.Equal(new[] { 17 }, r.OnlyBefore); Assert.Equal(new[] { 26 }, r.OnlyAfter);
		}

		[Fact]
		public void Each_exam_keeps_its_own_figures_and_means()
		{
			var before = new[] { T(16, "6,5,4,3,3,3", "1,1,0,0,0,0", "110000", 2), T(17, "4,3,3,3,3,3") };
			var after = new[] { T(16, "3,3,3,3,3,3", bleeding: "000000") };
			var r = HospitalPerioCompareRules.Compare(before, after);
			Assert.Equal((12, 2, 2, 1), (r.Before.Sites, r.Before.Bleeding, r.Before.Deep, r.Before.Mobile));
			Assert.Equal((6, 0, 0, 0), (r.After.Sites, r.After.Bleeding, r.After.Deep, r.After.Mobile));
			Assert.Equal(3.6m, r.MeanDepthBefore);   // 43 / 12 = 3.58 → one place
			Assert.Equal(3.0m, r.MeanDepthAfter);
		}

		[Fact]
		public void An_unreadable_tooth_row_is_left_out_rather_than_guessed()
		{
			var r = HospitalPerioCompareRules.Compare(new[] { T(16, "3,3,3") }, new[] { T(16, "3,3,3,3,3,3") });
			Assert.Equal(0, r.SitesCompared); Assert.Equal(new[] { 16 }, r.OnlyAfter);
		}

		[Fact]
		public void Two_exams_must_be_two_different_exams_the_earlier_first()
		{
			var d1 = new DateTime(2026, 1, 1); var d2 = new DateTime(2026, 6, 1);
			Assert.Null(HospitalPerioCompareRules.Refusal(d1, d2, false));
			Assert.Null(HospitalPerioCompareRules.Refusal(d1, d1, false));   // two exams on one day are still two exams
			Assert.Equal("Choose two different perio exams", HospitalPerioCompareRules.Refusal(d1, d1, true));
			Assert.Equal("The earlier exam must come before the later one", HospitalPerioCompareRules.Refusal(d2, d1, false));
			Assert.Equal("Choose two perio exams of this patient", HospitalPerioCompareRules.Refusal(null, d1, false));
		}

		[Fact]
		public void Every_site_name_has_its_words_in_all_four_resource_files()
		{
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
			{
				var text = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Resources", f));
				foreach (var s in HospitalPerioCompareRules.SiteNames) Assert.Contains($"<data name=\"pcs:{s}\"", text);
				foreach (var k in new[] { "Choose two perio exams of this patient", "Choose two different perio exams", "The earlier exam must come before the later one" })
					Assert.Contains($"<data name=\"{k}\"", text);
			}
		}

		private static string RepoRoot()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Resources"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
		}
	}
}
