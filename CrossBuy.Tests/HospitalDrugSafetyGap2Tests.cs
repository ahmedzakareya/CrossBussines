using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL GAP-2. Drug safety reads the ACTIVE INGREDIENT, Arabic doses and age bands, with no database:
	//   · a dose written in Arabic digits and Arabic units is read;
	//   · an order resolves to its drug-master record by item, generic or brand, and the rules then meet it;
	//   · the same ingredient under two names is one ingredient;
	//   · a limit with an age band applies inside it only, and an unknown age is said;
	//   · a dose under the smallest usual dose is found;
	//   · every refusal of the knowledge-base forms names the field it is shown under.
	// ==========================================================================================
	public class HospitalDrugSafetyGap2Tests
	{
		[Theory]
		[InlineData("٥٠٠ مجم", 500, "mg")] [InlineData("٥٠٠مجم", 500, "mg")] [InlineData("500 ملغ", 500, "mg")] [InlineData("٥ ملجم", 5, "mg")]
		[InlineData("١٫٥ جم", 1.5, "g")] [InlineData("1 غرام", 1, "g")] [InlineData("٢ مل", 2, "ml")] [InlineData("5 ملل", 5, "ml")]
		[InlineData("١٠ وحدات", 10, "units")] [InlineData("8 وحدة دولية", 8, "units")] [InlineData("٢٥٠ ميكروجرام", 250, "mcg")] [InlineData("۲۰ mg", 20, "mg")]
		[InlineData("20 MG", 20, "mg")] [InlineData("1 gram", 1, "g")]
		public void An_arabic_dose_is_read(string text, double amount, string unit)
		{
			var d = HospitalDrugSafetyRules.ParseDose(text);
			Assert.NotNull(d);
			Assert.Equal((decimal)amount, d!.Value.Amount);
			Assert.Equal(unit, d.Value.Unit);
		}

		[Fact]
		public void A_unit_is_a_whole_word_in_both_scripts()
		{
			Assert.Null(HospitalDrugSafetyRules.ParseDose("٥ ملعقة"));   // a spoon is not ml
			Assert.Null(HospitalDrugSafetyRules.ParseDose("2 gtt"));
			Assert.Null(HospitalDrugSafetyRules.ParseDose("قرص واحد"));
			Assert.Equal("123.5", HospitalDrugSafetyRules.NormalizeDigits("١٢٣٫٥"));
		}

		private static readonly HospitalDrug Omeprazole = new() { ItemId = 11194, GenericName = "اوميبرازول", GenericNameEn = "omeprazole", Atc = "A02BC01", BrandNames = "Losec, لوسك" };
		private static readonly HospitalDrug Paracetamol = new() { ItemId = 11192, GenericName = "باراسيتامول", GenericNameEn = "paracetamol", Atc = "N02BE01", BrandNames = "Panadol, Adol, بنادول" };
		private static readonly HospitalDrug Paracetamol2 = new() { ItemId = 11299, GenericName = "باراسيتامول", GenericNameEn = "paracetamol", Atc = "N02BE01" };
		private static readonly HospitalDrug AmoxClav = new() { ItemId = 11196, GenericName = "اموكسيسيلين/كلافولانات", GenericNameEn = "amoxicillin/clavulanate" };
		private static readonly HospitalDrug Amox = new() { ItemId = 11193, GenericName = "اموكسيسيلين", GenericNameEn = "amoxicillin" };
		private static readonly HospitalDrug[] Drugs = { Omeprazole, Paracetamol, Paracetamol2, AmoxClav, Amox };

		[Fact]
		public void An_order_resolves_to_its_ingredient_by_item_generic_or_brand()
		{
			Assert.Same(Omeprazole, HospitalDrugIdentity.Resolve("أوميبرازول ٢٠ مجم - ١٤ كبسولة", 11194, Drugs));   // the item it was picked from
			Assert.Same(Paracetamol, HospitalDrugIdentity.Resolve("Panadol Extra", null, Drugs));                       // a brand
			Assert.Same(Paracetamol, HospitalDrugIdentity.Resolve("بنادول ٥٠٠", null, Drugs));                         // an Arabic brand
			Assert.Same(AmoxClav, HospitalDrugIdentity.Resolve("Amoxicillin/clavulanate 1 g", null, Drugs));           // the longest name wins
			Assert.Null(HospitalDrugIdentity.Resolve("Adolescent vitamins", null, Drugs));                             // a whole word only
			Assert.Null(HospitalDrugIdentity.Resolve("", null, Drugs));
			Assert.Equal(new[] { "Panadol", "Adol", "بنادول" }, HospitalDrugIdentity.Brands("Panadol, Adol ، بنادول, ab"));
		}

		[Fact]
		public void An_arabic_item_name_now_meets_the_english_rule()
		{
			var kb = new[] { new HospitalDrugInteraction { DrugA = "clopidogrel", DrugB = "omeprazole", Severity = HospitalInteractionSeverity.Moderate, IsActive = true } };
			const string arabicItem = "أوميبرازول ٢٠ مجم - ١٤ كبسولة";
			// before GAP-2 the order was read by its own text, and the English rule never met it
			Assert.Empty(HospitalDrugSafetyRules.Interactions(arabicItem, new[] { "Clopidogrel 75 mg" }, kb));
			var me = HospitalDrugIdentity.Of(arabicItem, 11194, Drugs);
			Assert.Equal(arabicItem, me.Display);
			Assert.Single(HospitalDrugSafetyRules.Interactions(me.Text, new[] { "Clopidogrel 75 mg" }, kb));
			Assert.True(HospitalDrugSafetyRules.KnownToPairs(me.Text, kb));
		}

		[Fact]
		public void The_same_ingredient_under_two_names_is_one_ingredient()
		{
			Assert.True(HospitalDrugIdentity.SameIngredient(Paracetamol, Paracetamol2));
			Assert.False(HospitalDrugIdentity.SameIngredient(Amox, AmoxClav));
			Assert.False(HospitalDrugIdentity.SameIngredient(Paracetamol, null));
		}

		private static HospitalDoseLimit L(decimal? lo, decimal? hi, decimal? max = 1000, decimal? min = null) =>
			new() { Drug = "paracetamol", Unit = "mg", MaxSingle = max, MinSingle = min, MinAgeYears = lo, MaxAgeYears = hi, IsActive = true };

		[Fact]
		public void A_limit_with_an_age_band_applies_inside_it_only()
		{
			var now = new DateTime(2026, 12, 13);
			Assert.Equal(10m, HospitalDrugSafetyRules.AgeYears(new DateTime(2016, 12, 13), now)!.Value, 1);
			Assert.Null(HospitalDrugSafetyRules.AgeYears(null, now));
			Assert.Null(HospitalDrugSafetyRules.AgeYears(now.AddDays(1), now));

			var child = L(0, 12, 500); var adult = L(12, null, 1000); var any = L(null, null, 4000);
			var all = new[] { child, adult, any };
			Assert.Equal(new[] { child, any }, HospitalDrugSafetyRules.ForAge(all, 6m));
			Assert.Equal(new[] { adult, any }, HospitalDrugSafetyRules.ForAge(all, 12m));   // the upper bound is not included
			Assert.Equal(new[] { any }, HospitalDrugSafetyRules.ForAge(all, null));         // an unknown age meets only the any-age limit
			Assert.True(HospitalDrugSafetyRules.AgeNeeded("Paracetamol 500 mg", "PO", all, null));
			Assert.False(HospitalDrugSafetyRules.AgeNeeded("Paracetamol 500 mg", "PO", all, 30m));
			Assert.False(HospitalDrugSafetyRules.AgeNeeded("Paracetamol 500 mg", "PO", new[] { any }, null));
			// a child's 750 mg goes over the child's limit, not the adult's
			Assert.Single(HospitalDrugSafetyRules.DoseHits("Paracetamol", "٧٥٠ مجم", "PO", null, HospitalDrugSafetyRules.ForAge(all, 6m)));
			Assert.Empty(HospitalDrugSafetyRules.DoseHits("Paracetamol", "٧٥٠ مجم", "PO", null, HospitalDrugSafetyRules.ForAge(all, 30m)));
		}

		[Fact]
		public void A_dose_under_the_smallest_usual_dose_is_found()
		{
			var lim = new[] { L(null, null, 1000, 325) };
			Assert.Single(HospitalDrugSafetyRules.UnderDoses("Paracetamol", "100 mg", "PO", lim));
			Assert.Single(HospitalDrugSafetyRules.UnderDoses("Paracetamol", "0.1 g", "PO", lim));
			Assert.Empty(HospitalDrugSafetyRules.UnderDoses("Paracetamol", "٥٠٠ مجم", "PO", lim));
			Assert.Empty(HospitalDrugSafetyRules.UnderDoses("Paracetamol", "one tablet", "PO", lim));
		}

		[Fact]
		public void The_range_and_the_age_band_are_refused_when_wrong()
		{
			HospitalDoseLimitInput I() => new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1000 };
			Assert.Null(HospitalDrugSafetyRules.LimitRefusal(I()));
			var x = I(); x.MaxSingle = null; x.MinSingle = 325; Assert.Null(HospitalDrugSafetyRules.LimitRefusal(x));   // a floor alone is a limit
			x = I(); x.MinSingle = 0; Assert.Equal("The smallest dose is above zero", HospitalDrugSafetyRules.LimitRefusal(x));
			x = I(); x.MinSingle = 2000; Assert.Equal("The smallest dose cannot be above the single limit", HospitalDrugSafetyRules.LimitRefusal(x));
			x = I(); x.MinAgeYears = -1; Assert.Equal("An age is between 0 and 130 years", HospitalDrugSafetyRules.LimitRefusal(x));
			x = I(); x.MinAgeYears = 12; x.MaxAgeYears = 12; Assert.Equal("The age band ends after it starts", HospitalDrugSafetyRules.LimitRefusal(x));
			x = I(); x.MinAgeYears = 0; x.MaxAgeYears = 12; Assert.Null(HospitalDrugSafetyRules.LimitRefusal(x));
		}

		[Fact]
		public void Every_refusal_names_the_field_it_is_shown_under()
		{
			// the refusals of the two forms, gathered by asking with bad input — a new refusal without a field fails here
			var limits = new List<HospitalDoseLimitInput>
			{
				new() { Drug = "pa", Unit = "mg", MaxSingle = 1 }, new() { Drug = "paracetamol", Unit = "kg", MaxSingle = 1 },
				new() { Drug = "paracetamol", Unit = "mg", Route = "XX", MaxSingle = 1 }, new() { Drug = "paracetamol", Unit = "mg", RenalReviewBelow = 2 },
				new() { Drug = "paracetamol", Unit = "mg", RenalReviewBelow = 30, RenalStopBelow = 40 }, new() { Drug = "paracetamol", Unit = "mg" },
				new() { Drug = "paracetamol", Unit = "mg", MaxSingle = -1 }, new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 10, MaxDaily = 5 },
				new() { Drug = "paracetamol", Unit = "g", MaxSingle = 1, PerKgMg = 15, EveryHours = 6 }, new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, PerKgMg = 15 },
				new() { Drug = "paracetamol", Unit = "mg", MaxDaily = 1, PerKgMg = 15, EveryHours = 6 }, new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, StrengthMgPerMl = 0 },
				new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, MinSingle = 0 }, new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, MinSingle = 2 },
				new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, MinAgeYears = 200 }, new() { Drug = "paracetamol", Unit = "mg", MaxSingle = 1, MinAgeYears = 5, MaxAgeYears = 2 },
			};
			foreach (var i in limits)
			{
				var why = HospitalDrugSafetyRules.LimitRefusal(i);
				Assert.NotNull(why);
				Assert.True(HospitalDrugSafetyRules.RefusalField.ContainsKey(why!), why);
			}
			var pairs = new List<HospitalInteractionInput>
			{
				new() { DrugA = "wa", DrugB = "aspirin" }, new() { DrugA = "aspirin", DrugB = "Aspirin" }, new() { DrugA = new string('a', 81), DrugB = "aspirin" },
				new() { DrugA = "warfarin", DrugB = "aspirin", Severity = "x" }, new() { DrugA = "warfarin", DrugB = "aspirin", Severity = "Major" },
			};
			foreach (var i in pairs)
			{
				var why = HospitalDrugSafetyRules.InteractionRefusal(i);
				Assert.NotNull(why);
				Assert.True(HospitalDrugSafetyRules.RefusalField.ContainsKey(why!), why);
			}
		}

		[Fact]
		public void Brand_names_are_cleaned_to_one_spelling_each()
		{
			var i = new HospitalDrugInput { ItemId = 1, GenericNameEn = "paracetamol", BrandNames = " Panadol ,adol، Panadol ,  بنادول ", FormularyStatus = HospitalFormularyStatus.Formulary };
			Assert.Null(HospitalDrugRules.Validate(i));
			Assert.Equal("Panadol, adol, بنادول", i.BrandNames);
		}

		[Fact]
		public async Task The_order_check_reads_the_ingredient_the_age_and_a_licensed_source()
		{
			using var host = new PlatformTestHost();
			var access = new HospitalAccessService(new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var ctx = new BusinessContext { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };
			var now = DateTime.UtcNow;
			var pid = (await new HospitalPatientService(host.Db, access).SaveAsync(ctx, new HospitalPatientInput { Name = "م ح", NameEn = "P P", Sex = "M", BirthDate = now.Date.AddYears(-6) }, 7, now)).Id!.Value;
			host.Seed.HospitalAdmissions.Add(new HospitalAdmission { CompanyId = 1, PatientId = pid, AdmittedAt = now.AddDays(-1), CreatedAt = now.AddDays(-1) });
			host.Seed.Set<HospitalDrug>().AddRange(
				new HospitalDrug { CompanyId = 1, ItemId = 11194, GenericName = "اوميبرازول", GenericNameEn = "omeprazole", Atc = "A02BC01", UpdatedAt = now },
				new HospitalDrug { CompanyId = 1, ItemId = 11192, GenericName = "باراسيتامول", GenericNameEn = "paracetamol", Atc = "N02BE01", BrandNames = "Panadol, Adol", UpdatedAt = now });
			host.Seed.Set<HospitalDrugInteraction>().Add(new HospitalDrugInteraction { CompanyId = 1, DrugA = "clopidogrel", DrugB = "omeprazole", Severity = HospitalInteractionSeverity.Moderate, EffectAr = "x", EffectEn = "x", IsActive = true, UpdatedAt = now });
			host.Seed.Set<HospitalDoseLimit>().Add(new HospitalDoseLimit { CompanyId = 1, Drug = "paracetamol", Unit = HospitalDoseUnit.Mg, MaxSingle = 500m, MinAgeYears = 0, MaxAgeYears = 12, IsActive = true, UpdatedAt = now });
			await host.Seed.SaveChangesAsync();
			var adm = (await host.Db.HospitalAdmissions.AsNoTracking().SingleAsync()).ID;
			host.Seed.Set<HospitalMedOrder>().Add(new HospitalMedOrder { CompanyId = 1, AdmissionId = adm, PatientId = pid, Drug = "Panadol 500", ItemId = null, Dose = "500 mg", StartAt = now, CreatedAt = now });
			await host.Seed.SaveChangesAsync();
			var svc = new HospitalDrugSafetyService(host.Db, access);
			Assert.Equal(HospitalLocalDrugKnowledge.LocalName, svc.SourceName);

			// the Arabic item name, picked from the list, meets the English rule through its ingredient
			var ome = await svc.CheckOrderAsync(ctx, adm, "أوميبرازول ٢٠ مجم", "٢٠ مجم", "PO", "08", false, alsoRunning: new[] { "Clopidogrel 75 mg" }, itemId: 11194);
			Assert.Single(ome, a => a.Kind == HospitalAlertKind.Interaction);
			Assert.DoesNotContain(ome, a => a.Detail == "pairs-unknown-drug" || a.Detail == "dose-unreadable");

			// Adol ordered while Panadol runs: the same ingredient, stopped; and a 6-year-old's 750 mg is over the child's limit
			var adol = await svc.CheckOrderAsync(ctx, adm, "Adol ٧٥٠ مجم", "٧٥٠ مجم", "PO", "08,20", false, itemId: 11192);
			var dup = Assert.Single(adol, a => a.Kind == HospitalAlertKind.Duplicate);
			Assert.Equal(("{0} has the same active ingredient as {1}, which is still running", "Panadol 500"), (dup.Key, dup.Args[1]));
			Assert.True(dup.Blocks);
			Assert.Contains(adol, a => a.Kind == HospitalAlertKind.Dose && a.Blocks);

			// a licensed source plugs in: the checks read what it says, not the hospital table
			var licensed = new HospitalDrugSafetyService(host.Db, access, new FakeSource());
			Assert.Equal("Licensed", licensed.SourceName);
			var lic = await licensed.CheckOrderAsync(ctx, adm, "Warfarin 5 mg", "5 mg", "PO", "20", false, alsoRunning: new[] { "Aspirin 81 mg" });
			Assert.Single(lic, a => a.Kind == HospitalAlertKind.Interaction && a.Blocks);
		}

		private sealed class FakeSource : IHospitalDrugKnowledgeSource
		{
			public string Name => "Licensed";
			public Task<HospitalDrugKnowledge> LoadAsync(int companyId, CancellationToken ct) => Task.FromResult(new HospitalDrugKnowledge(Name,
				new[] { new HospitalDrugInteraction { DrugA = "aspirin", DrugB = "warfarin", Severity = HospitalInteractionSeverity.Major, IsActive = true, EffectAr = "نزف", EffectEn = "bleeding" } },
				Array.Empty<HospitalDoseLimit>(), Array.Empty<HospitalDrug>()));
		}

		[Fact]
		public void The_new_columns_match_their_slice()
		{
			var s = HospitalSliceParity.Slice("hospital_gap02_drug_safety.sql");
			foreach (var c in new[] { "BrandNames nvarchar(300) NULL", "DoseAmount decimal(12,3) NULL", "DoseUnit nvarchar(10) NULL", "MinSingle decimal(12,3) NULL", "MinAgeYears decimal(5,2) NULL", "MaxAgeYears decimal(5,2) NULL" })
				Assert.Contains(c, s);
			Assert.DoesNotContain("THROW", s);   // each table is guarded on its own; a missing one is skipped, never half-done
		}
	}
}
