using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-143 (owner's second hospital review, 2026-12-24): the starter list of interacting pairs, each awaiting a
	// pharmacist's approval, and the approval itself. Pure: no database.
	public class HospitalInteractionStarterTests
	{
		[Fact]
		public void Every_starter_pair_is_serious_well_formed_and_saved_as_the_screen_would_save_it()
		{
			Assert.True(HospitalInteractionStarter.Pairs.Count >= 20);
			foreach (var p in HospitalInteractionStarter.Pairs)
			{
				Assert.True(HospitalInteractionSeverity.Blocks(p.Severity), p.A + " + " + p.B);   // the most serious only: each one stops an order
				Assert.Null(HospitalDrugSafetyRules.InteractionRefusal(new HospitalInteractionInput { DrugA = p.A, DrugB = p.B, Severity = p.Severity, EffectAr = p.Ar, EffectEn = p.En }));
				Assert.Equal(p.A, p.A.ToLowerInvariant());
				Assert.Equal(p.B, p.B.ToLowerInvariant());
				Assert.True(p.Ar.Length <= 400 && p.En.Length <= 400);
			}
			var pairs = HospitalInteractionStarter.Pairs.Select(p => HospitalDrugSafetyRules.Pair(p.A, p.B)).ToList();
			Assert.Equal(pairs.Count, pairs.Distinct().Count());   // no pair twice, in either order
		}

		[Fact]
		public void Only_the_pairs_a_company_does_not_have_are_added_whatever_their_order()
		{
			int all = HospitalInteractionStarter.All.Count();
			Assert.Equal(all, HospitalInteractionStarter.Missing(Array.Empty<(string, string)>()).Count);
			var some = HospitalInteractionStarter.Missing(new[] { ("aspirin", "warfarin"), ("simvastatin", "clarithromycin"), ("paracetamol", "ibuprofen") });
			Assert.Equal(all - 2, some.Count);
			Assert.DoesNotContain(some, p => (p.A, p.B) == HospitalDrugSafetyRules.Pair("warfarin", "aspirin"));
			Assert.All(some, p => Assert.Equal((p.A, p.B), HospitalDrugSafetyRules.Pair(p.A, p.B)));   // stored A before B, as the table keeps them
			Assert.Empty(HospitalInteractionStarter.Missing(HospitalInteractionStarter.All.Select(p => (p.B, p.A))));
		}

		[Fact]
		public void An_unapproved_pair_still_matches_and_its_alert_says_so()
		{
			var pending = new HospitalDrugInteraction { DrugA = "aspirin", DrugB = "warfarin", Severity = HospitalInteractionSeverity.Major, EffectAr = "نزف", EffectEn = "bleeding", IsActive = true };
			Assert.Null(pending.ApprovedAt);
			Assert.Single(HospitalDrugSafetyRules.Interactions("warfarin 5 mg", new[] { "aspirin 81 mg" }, new[] { pending }));
			Assert.False(new HospitalDrugAlert(HospitalAlertKind.Dose, HospitalInteractionSeverity.Major, true, "{0}", new[] { "x" }, null, null, "dose").Unapproved);

			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			Assert.Contains("hit.ApprovedAt == null));", Src("CrossBuy/BL/Hospital/HospitalDrugSafetyService.cs"));
			Assert.Contains("a.Unapproved ? \" (\" + _t[\"Awaiting pharmacist approval\"].Value", Src("CrossBuy/Controllers/HospitalController.DrugSafety.cs"));
			Assert.Contains("HospitalPerm(HospitalActions.Pharmacy)]\n\t\t[NotAPatientRecord(\"a drug interaction of the catalogue\")]\n\t\tpublic async Task<IActionResult> ApproveInteraction", Src("CrossBuy/Controllers/HospitalController.DrugSafety.cs").Replace("\r\n", "\n"));
			var sql = Src("CrossBuy/deploy/sql/hospital_cash_ban_and_interaction_approval.sql");
			Assert.Contains("ADD ApprovedAt datetime2 NULL", sql);
			Assert.Contains("ADD ApprovedByEmployeeId int NULL", sql);
			var e = HospitalSliceParity.Model(HospitalDrugSafetyModel.Configure).FindEntityType(typeof(HospitalDrugInteraction))!;
			Assert.True(e.FindProperty(nameof(HospitalDrugInteraction.ApprovedAt))!.IsNullable);
			foreach (var r in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("CrossBuy/Resources/HospitalResources" + r + ".resx");
				foreach (var k in new[] { "Awaiting pharmacist approval", HospitalDrugSafetyService.StarterAllThere, HospitalDrugSafetyService.AlreadyApproved })
					Assert.Contains("name=\"" + k + "\"", resx);
			}
		}

		[Fact]
		public void The_review_list_of_2026_12_27_is_all_there_well_formed_and_never_repeats_a_starter_pair()
		{
			// owner 2026-12-30: the 78 reviewed pairs, loaded awaiting a pharmacist (10 contraindicated, 41 major, 27 moderate)
			var r = HospitalInteractionStarter.Review;
			Assert.Equal(78, r.Count);
			Assert.Equal(10, r.Count(p => p.Severity == HospitalInteractionSeverity.Contraindicated));
			Assert.Equal(41, r.Count(p => p.Severity == HospitalInteractionSeverity.Major));
			Assert.Equal(27, r.Count(p => p.Severity == HospitalInteractionSeverity.Moderate));
			foreach (var p in r)
			{
				Assert.Null(HospitalDrugSafetyRules.InteractionRefusal(new HospitalInteractionInput { DrugA = p.A, DrugB = p.B, Severity = p.Severity, EffectAr = p.Ar, EffectEn = p.En }));
				Assert.Equal(p.A, p.A.ToLowerInvariant());
				Assert.True(p.Ar.Length is > 0 and <= 400 && p.En.Length is > 0 and <= 400);
			}
			var all = HospitalInteractionStarter.All.Select(p => HospitalDrugSafetyRules.Pair(p.A, p.B)).ToList();
			Assert.Equal(25 + 78, all.Count);
			Assert.Equal(all.Count, all.Distinct().Count());
		}
	}
}
