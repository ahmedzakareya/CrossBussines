using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-207: the ICD-10-CM list that ships, the DDInter files, and the PEWS points a hospital sets. Pure: no database.
	public class HospitalReferenceListTests
	{
		private const string Head = "DDInterID_A,Drug_A,DDInterID_B,Drug_B,Level\n";

		[Fact]
		public void The_shipped_icd_list_is_whole_and_fits_its_columns()
		{
			var all = HospitalIcd10List.Shipped().Select(c => (Code: HospitalIcd10List.Dotted(c.Code), c.Name)).ToList();
			Assert.Equal(74879, all.Count);
			Assert.Equal(all.Count, all.Select(c => c.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
			Assert.All(all, c => Assert.True(c.Code.Length is >= 3 and <= 8 && c.Name.Length is > 0 and <= 300, c.Code));
			Assert.Contains(all, c => c.Code == "E11.9" && c.Name.StartsWith("Type 2 diabetes mellitus"));
			Assert.Contains(all, c => c.Code == "I10");
		}

		[Theory]
		[InlineData("e119", "E11.9")]
		[InlineData(" E11.9 ", "E11.9")]
		[InlineData("I10", "I10")]
		[InlineData("s72001a", "S72.001A")]
		public void A_code_is_written_with_its_point(string typed, string code) => Assert.Equal(code, HospitalIcd10List.Dotted(typed));

		[Theory]
		[InlineData("E11", true)]
		[InlineData("e11.9", true)]
		[InlineData("diabetes", false)]
		[InlineData("سكري", false)]
		public void Words_are_told_from_codes(string term, bool code) => Assert.Equal(code, HospitalIcd10List.IsCodeLike(term));

		[Fact]
		public void The_files_give_major_and_moderate_pairs_once_and_leave_the_rest_out()
		{
			var read = HospitalPairReferenceRules.Parse(new[]
			{
				Head + "DDInter1,Warfarin,DDInter2,Naltrexone,Moderate\nDDInter3,Abacavir,DDInter4,Orlistat,Minor\nDDInter5,Lidocaine (topical),DDInter1,Warfarin,Major\n\"broken,row\n",
				Head + "DDInter2,Naltrexone,DDInter1,Warfarin,Major\r\nDDInter6,\"Insulin, human\",DDInter1,Warfarin,Moderate\r\nDDInter7,Abc,DDInter8,Def,Unknown\r\n",
			});
			Assert.NotNull(read);
			Assert.Equal(2, read!.Pairs.Count);
			Assert.Equal(HospitalInteractionSeverity.Major, read.Pairs[("naltrexone", "warfarin")]);   // met twice: the higher level
			Assert.Equal(HospitalInteractionSeverity.Moderate, read.Pairs[("insulin, human", "warfarin")]);
			Assert.Equal(3, read.LeftOut);
			Assert.Equal(1, read.Unread);
		}

		[Fact]
		public void Another_file_is_refused()
		{
			Assert.Null(HospitalPairReferenceRules.Parse(new[] { "Code,Name\nI10,Hypertension\n" }));
			Assert.Null(HospitalPairReferenceRules.Parse(new[] { "" }));
			Assert.Null(HospitalPairReferenceRules.Parse(new[] { Head }));
			Assert.Null(HospitalPairReferenceRules.Parse(Array.Empty<string>()));
		}

		private static HospitalDrugPairReference Ref(string a, string b, string sev) => new() { CompanyId = 1, DrugA = a, DrugB = b, Severity = sev, Source = HospitalPairReferenceRules.Source };

		[Fact]
		public void The_hospitals_own_pair_wins_even_switched_off_and_the_most_serious_outside_pair_is_shown()
		{
			var names = new[] { "acetaminophen", "ibuprofen", "warfarin" };
			var pairs = new[] { Ref("acetaminophen", "warfarin", "Moderate"), Ref("ibuprofen", "warfarin", "Major") };
			var free = new HospitalPairLookup(names, pairs, Array.Empty<HospitalDrugInteraction>());
			Assert.Equal("Moderate", free.Between("paracetamol 500 mg", "warfarin 5 mg")!.Severity);   // by its other name
			Assert.Equal("Major", free.Between("warfarin 5 mg", "paracetamol + ibuprofen")!.Severity);
			Assert.Null(free.Between("warfarin 5 mg", "insulin"));
			Assert.True(free.Knows("Paracetamol"));
			Assert.False(free.Knows("insulin"));
			var own = new HospitalPairLookup(names, pairs, new[] { new HospitalDrugInteraction { CompanyId = 1, DrugA = "ibuprofen", DrugB = "warfarin", Severity = "Major", IsActive = false } });
			Assert.Null(own.Between("ibuprofen 400", "warfarin"));
			Assert.NotNull(own.Between("paracetamol", "warfarin"));
			Assert.Null(HospitalPairLookup.None.Between("ibuprofen", "warfarin"));
		}

		[Fact]
		public void Pews_points_are_whole_and_between_zero_and_four()
		{
			var def = HospitalClinicalRuleCatalog.All.Single(r => r.Code == HospitalClinicalRuleCatalog.Pews);
			Assert.Equal(new[] { 4m, 1m, 2m, 2m, 4m }, def.Params.Select(p => p.Default));
			Assert.All(def.Params, p => Assert.Equal((0m, 4m, HospitalClinicalRuleCatalog.Points), (p.Min, p.Max, p.Unit)));
		}

		[Fact]
		public void A_pews_point_that_is_not_whole_or_is_above_four_is_refused()
		{
			var def = HospitalClinicalRuleCatalog.Of(HospitalClinicalRuleCatalog.Pews)!;
			var v = def.Params.ToDictionary(p => p.Key, p => (decimal?)p.Default);
			Assert.Null(HospitalClinicalRuleCatalog.Refusal(def, def.Version, v));
			foreach (var bad in new[] { 1.5m, 5m, -1m }) { v["pewsSatMid"] = bad; Assert.NotNull(HospitalClinicalRuleCatalog.Refusal(def, def.Version, v)); }
		}

		[Fact]
		public void The_slice_and_the_model_agree()
		{
			var model = HospitalSliceParity.Model(b => { HospitalDrugSafetyModel.Configure(b); });
			var sql = HospitalSliceParity.Slice("hospital_reference_lists.sql");
			foreach (var (t, table) in new[] { (typeof(HospitalIcd10Reference), "HospitalIcd10References"), (typeof(HospitalDrugPairReference), "HospitalDrugPairReferences") })
			{
				HospitalSliceParity.NamesItsTable(model, sql, t, table);
				HospitalSliceParity.ColumnsMatch(model, sql, t, table);
			}
		}
	}
}
