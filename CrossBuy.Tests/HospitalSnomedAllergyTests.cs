using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// SQL-159 — SNOMED CT for allergies (Primary 2026-12-25, §4). The codes below are MADE UP for the test, with a valid
	// check digit: item 9999999x, namespace 9999999 — not real concept ids (the product ships no SNOMED code).
	// A code only ADDS an allergy match; a words match fires whatever the codes say.
	// ==========================================================================================
	public class HospitalSnomedAllergyTests
	{
		private const string TestPenicillin = "999999919999999104";   // test only: "penicillin" in this file
		private const string TestAmoxicillin = "999999929999999106";  // test only: "amoxicillin"
		private const string TestOther = "999999939999999108";        // test only: an unrelated substance

		[Theory]
		[InlineData(TestPenicillin)]
		[InlineData(TestAmoxicillin)]
		[InlineData(TestOther)]
		[InlineData(" 9999999199 99999104 ")]   // spaces as copied are taken out
		public void A_well_formed_concept_id_passes(string code) => Assert.True(HospitalSnomed.IsConceptId(code));

		[Theory]
		[InlineData("999999919999999105", HospitalSnomed.BadCheck)]    // the last digit changed
		[InlineData("999999919999999014", HospitalSnomed.NotConcept)]  // the partition is 01 (a description id)
		[InlineData("999999919999999115", HospitalSnomed.NotConcept)]  // a long description id (11), its own check digit valid
		[InlineData("999999992999999106", HospitalSnomed.BadCheck)]    // two neighbouring digits swapped (…29… -> …92…)
		[InlineData("12345", HospitalSnomed.BadShape)]                 // too short
		[InlineData("0999999199999991041", HospitalSnomed.BadShape)]  // too long, and a leading 0
		[InlineData("09999991999999910", HospitalSnomed.BadShape)]     // a leading 0
		[InlineData("99999a919999999104", HospitalSnomed.BadShape)]    // a letter
		public void A_bad_code_is_refused_with_its_reason(string code, string reason) => Assert.Equal(reason, HospitalSnomed.Refusal(HospitalSnomed.Clean(code)!));

		[Fact]
		public void An_empty_code_is_allowed_where_the_code_is_optional()
		{
			Assert.Null(HospitalSnomed.Clean(null)); Assert.Null(HospitalSnomed.Clean("  ")); Assert.False(HospitalSnomed.IsConceptId(""));
		}

		private static readonly (string, string)[] Members = { (TestPenicillin, TestAmoxicillin) };

		[Fact]
		public void A_code_adds_a_match_the_words_cannot_see()
		{
			// the allergy is written in words the drug's name shares nothing with; only the codes meet
			var allergies = new[] { ("حساسية دواء البنسلين", (string?)TestPenicillin) };
			Assert.Empty(HospitalAllergyMatch.Hits("Brand X 500 mg", "حساسية دواء البنسلين"));
			Assert.Equal(new[] { "حساسية دواء البنسلين" }, HospitalAllergyMatch.CodedHits(TestAmoxicillin, allergies, Members));   // falls under it
			Assert.Equal(new[] { "حساسية دواء البنسلين" }, HospitalAllergyMatch.CodedHits(TestPenicillin, allergies, Members));    // the same substance
			Assert.Empty(HospitalAllergyMatch.CodedHits(TestOther, allergies, Members));
			Assert.Empty(HospitalAllergyMatch.CodedHits(TestPenicillin, new[] { ("Amoxicillin", (string?)TestAmoxicillin) }, Members));   // membership has a direction
		}

		[Fact]
		public void A_words_match_still_fires_when_the_codes_differ_or_are_missing()
		{
			// the words meet (penicillin -> amoxicillin); the codes say nothing, or say something else: the warning stays
			Assert.Equal(new[] { "Penicillin" }, HospitalAllergyMatch.Hits("Amoxicillin 500 mg", "Penicillin"));
			var differ = HospitalAllergyMatch.CodedHits(TestOther, new[] { ("Penicillin", (string?)TestPenicillin) }, Members);
			var missing = HospitalAllergyMatch.CodedHits(null, new[] { ("Penicillin", (string?)null) }, Members);
			Assert.Empty(differ); Assert.Empty(missing);
			var words = HospitalAllergyMatch.Hits("Amoxicillin 500 mg", "Penicillin");
			Assert.Equal(new[] { "Penicillin" }, words.Concat(HospitalAllergyMatch.ByCodeOnly(words, differ)).ToArray());   // never fewer than the words
		}

		[Fact]
		public void A_hit_found_by_both_is_shown_once_and_only_a_code_only_hit_says_by_code()
		{
			var words = HospitalAllergyMatch.Hits("Amoxicillin 500 mg", "Penicillin\nحساسية دواء ق");
			var coded = HospitalAllergyMatch.CodedHits(TestAmoxicillin, new[] { ("Penicillin", (string?)TestPenicillin), ("حساسية دواء ق", (string?)TestPenicillin) }, Members);
			Assert.Equal(new[] { "Penicillin" }, words);
			Assert.Equal(new[] { "حساسية دواء ق" }, HospitalAllergyMatch.ByCodeOnly(words, coded));
		}

		[Fact]
		public void The_map_tables_carry_no_patient_and_the_coded_allergy_follows_a_merge()
		{
			Assert.Null(typeof(HospitalSnomedAllergenCode).GetProperty("PatientId"));
			Assert.Null(typeof(HospitalSnomedAllergenMember).GetProperty("PatientId"));
			Assert.Contains(HospitalPatientMergeRules.PatientTables, t => t.Entity == typeof(HospitalPatientAllergy) && t.Table == "HospitalPatientAllergies");
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}
		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));

		[Fact]
		public void Every_allergy_check_adds_the_coded_match_and_says_so()
		{
			// the inpatient order: the same stop, its own text
			var safety = Src("BL", "Hospital", "HospitalDrugSafetyService.cs");
			Assert.Contains("HospitalSnomedAllergyReader.CodeOnlyHitsAsync(_db, ctx.CompanyId, patient?.ID, me.Master?.SnomedSubstance, wordHits, ct)", safety);
			Assert.Contains("HospitalInteractionSeverity.Major, true, AllergyByCode", safety);
			Assert.Equal("{0}: the patient is recorded as allergic to {1} (matched by SNOMED CT code)", HospitalDrugSafetyService.AllergyByCode);
			// the consultation and the visit's signature: a code-only hit reads "(matched by SNOMED CT code)"
			var consult = Src("Controllers", "HospitalController.AllergyCheck.cs");
			Assert.Contains("HospitalSnomedAllergyReader.CodeOnlyHitsAsync(_db, ctx.CompanyId, patientId, substance, hits, ct)", consult);
			Assert.Contains("hits.Add(_t.GetString(MatchedByCode, byCode).Value);", consult);   // GetString(key, args), never the indexer's .Value: that drops the arguments
			Assert.DoesNotContain("_t[MatchedByCode]", consult);
			// the pharmacy: the line's own warning and the queue's flag
			var pharmacy = Src("BL", "Hospital", "HospitalPharmacyService.cs");
			Assert.Contains("if (byCode.Count > 0) w.Add(WarnAllergyCode);", pharmacy);
			Assert.Contains("|| CodedWarn(x.p.ID, l)) ||", pharmacy);
			Assert.Contains("HospitalPharmacyService.WarnAllergyCode => T.GetString(\"{0} — matched by SNOMED CT code to a recorded allergy: {1}\", l.Drug,", Src("Views", "Hospital", "Pharmacy.cshtml"));
			// a missing slice falls back to words only, and says so in the log
			var reader = Src("BL", "Hospital", "HospitalSnomed.cs");
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(reader, @"when \(Missing\(ex\)\) \{ WarnMissing\(db, ex\);").Count);
			Assert.Contains("LogWarning(ex, MissingSliceWarning, ex.Number)", reader);
			// the words match is untouched everywhere: a code only adds
			Assert.Contains("foreach (var allergy in wordHits)", safety);
			Assert.Contains("if (wordAllergies.Count > 0) w.Add(WarnAllergy);", pharmacy);
			foreach (var lang in new[] { "", ".ar", ".en", ".fr" })
			{
				var resx = Src("Resources", "HospitalResources" + lang + ".resx");
				foreach (var key in new[] { HospitalDrugSafetyService.AllergyByCode, CrossBuy.Controllers.HospitalController.MatchedByCode, "{0} — matched by SNOMED CT code to a recorded allergy: {1}" })
					Assert.Contains("<data name=\"" + key + "\"", resx);
			}
		}

		[Theory]
		[InlineData(typeof(HospitalSnomedAllergenCode), "HospitalSnomedAllergenCodes")]
		[InlineData(typeof(HospitalSnomedAllergenMember), "HospitalSnomedAllergenMembers")]
		public void The_map_tables_match_their_slice(Type entity, string table)
		{
			var m = HospitalSliceParity.Model(HospitalSnomedAllergyModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_snomed_allergy.sql");
			HospitalSliceParity.NamesItsTable(m, s, entity, table);
			HospitalSliceParity.ColumnsMatch(m, s, entity, table);
		}

		[Fact]
		public void The_drug_record_takes_a_substance_code_and_refuses_a_bad_one_under_its_field()
		{
			HospitalDrugInput Drug(string? code) => new() { GenericName = "أموكسيسيلين", GenericNameEn = "amoxicillin", SnomedSubstance = code };
			var ok = Drug(" " + TestAmoxicillin + " ");
			Assert.Null(HospitalDrugRules.Validate(ok)); Assert.Equal(TestAmoxicillin, ok.SnomedSubstance);   // cleaned, then kept
			Assert.Null(HospitalDrugRules.Validate(Drug(null)));   // optional
			foreach (var (code, reason) in new[] { ("999999919999999105", HospitalSnomed.BadCheck), ("999999919999999115", HospitalSnomed.NotConcept), ("12345", HospitalSnomed.BadShape) })
			{
				var r = HospitalDrugRules.Validate(Drug(code))!;
				Assert.False(r.Ok); Assert.Equal(reason, r.Error); Assert.Equal("snomedSubstance", r.Field);
				Assert.Equal("snomedSubstance", HospitalDrugRules.RefusalField[reason]);   // the formulary's own map puts it under the field too
			}
			Assert.Contains("data-m=\"snomedSubstance\"", Src("Views", "Hospital", "Formulary.cshtml"));
			Assert.Contains("snomedSubstance = d?.SnomedSubstance", Src("Views", "Hospital", "_FormularyRows.cshtml"));
			Assert.Contains("d.SnomedSubstance = input.SnomedSubstance;", Src("BL", "Hospital", "HospitalDrugMasterService.cs"));
		}

		[Fact]
		public void The_map_screen_is_guarded_like_its_saves_and_says_what_it_saves()
		{
			// whoever edits the drug record edits the map: the page, its list and its three saves, all on Pharmacy
			var names = new[] { "SnomedMap", "SnomedMembers", "SnomedCodeSave", "SnomedMemberSave", "SnomedMemberRemove" };
			foreach (var n in names)
			{
				var m = typeof(CrossBuy.Controllers.HospitalController).GetMethod(n)!;
				var perm = (CrossBuy.Models.HospitalPermAttribute?)Attribute.GetCustomAttribute(m, typeof(CrossBuy.Models.HospitalPermAttribute));
				Assert.True(perm != null, n + " has no HospitalPerm");
				Assert.Equal(CrossBuy.BL.HospitalActions.Pharmacy, perm!.PermissionAction);
			}
			// sg61: the screen is on the Pharmacy menu, so the assistant can say where it is
			Assert.Contains("LabelEn = \"SNOMED CT allergy codes\", Action = \"SnomedMap\", Controller = \"Hospital\"", Src("Models", "Menu", "MainMenu.cs"));
			var view = Src("Views", "Hospital", "SnomedMap.cshtml");
			// every save asks first, naming the allergen and the code (or the pair) it saves
			Assert.Contains("W.askCode.replace('{0}', label).replace('{1}', code)", view);
			Assert.Contains("W.askMember.replace('{0}', body.allergenCode || '—').replace('{1}', body.memberCode || '—')", view);
			Assert.Contains("W.askRemove.replace('{0}', d.allergenCode)", view);
			// a refusal in red under its field, never a toast; the licence is said on the page
			Assert.Contains("cbFieldError.refusal(root, res, { at: at, failed: W.failed })", view);
			Assert.DoesNotMatch(@"toastr\.(error|warning)|toast\('(error|warning)'", view);
			Assert.Contains("@T[\"Your hospital's own SNOMED CT licence\"]", view);
			foreach (var lang in new[] { "", ".ar", ".en", ".fr" })
			{
				var resx = Src("Resources", "HospitalResources" + lang + ".resx");
				foreach (var key in new[] { HospitalSnomed.BadShape, HospitalSnomed.NotConcept, HospitalSnomed.BadCheck, HospitalSnomedMapService.ChooseItem, HospitalSnomedMapService.SamePair,
					HospitalSnomedMapService.PairExists, HospitalSnomedMapService.TermTooLong, HospitalSnomedMapService.NoSlice, "SNOMED CT allergy codes", "SNOMED CT substance code",
					"Save the SNOMED CT code {1} for the allergen {0}?", "Save the pair: {1} falls under {0}?", "Remove the pair: {1} under {0}?", "Remove the SNOMED CT code of the allergen {0}?" })
					Assert.Contains("<data name=\"" + key.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;") + "\"", resx);
			}
		}

		// ---- sg49: a free-text allergy's own SNOMED CT code -------------------------------------------------------------

		[Fact]
		public void A_free_text_allergy_keeps_its_cleaned_code_and_a_list_item_never_carries_one()
		{
			var items = new List<HospitalAllergyItem>
			{
				new() { Text = "Latex test", Snomed = " 9999999199 99999104 ", Row = 0 },
				new() { Code = "DRUG-PEN", Snomed = TestAmoxicillin, Row = 1 },   // a list item: its code is the map's
			};
			Assert.Null(HospitalAllergenCatalog.Refusal(items));
			Assert.Equal(TestPenicillin, items[0].Snomed);
			Assert.Null(items[1].Snomed);
			Assert.Null(HospitalAllergenCatalog.SnomedRefusal(items));
			// a code with no allergy beside it is refused, never dropped silently
			Assert.Equal("Choose the allergy in every row, or remove the row",
				HospitalAllergenCatalog.Refusal(new List<HospitalAllergyItem> { new() { Snomed = TestPenicillin, Row = 0 } }));
			// "no known allergy" carries no code
			var nka = new List<HospitalAllergyItem> { new() { Code = HospitalAllergenCatalog.NoKnownAllergy, Snomed = TestPenicillin } };
			Assert.Null(HospitalAllergenCatalog.Refusal(nka));
			Assert.Null(nka[0].Snomed);
		}

		[Theory]
		[InlineData("999999919999999105", HospitalSnomed.BadCheck)]
		[InlineData("999999919999999014", HospitalSnomed.NotConcept)]
		[InlineData("0123456", HospitalSnomed.BadShape)]
		public void A_bad_code_is_refused_under_its_own_rows_box(string code, string key)
		{
			var items = new List<HospitalAllergyItem> { new() { Text = "Latex test", Row = 0 }, new() { Text = "Kiwi test", Snomed = code, Row = 2 } };
			Assert.Null(HospitalAllergenCatalog.Refusal(items));
			var bad = HospitalAllergenCatalog.SnomedRefusal(items);
			Assert.NotNull(bad);
			Assert.Equal(2, bad!.Value.Row);
			Assert.Equal(key, bad.Value.Key);
			Assert.Equal("allergySnomed:2", HospitalAllergenCatalog.SnomedField(items, bad.Value.Row));
		}

		[Fact]
		public void A_row_index_only_places_the_red_line_and_a_doubtful_one_falls_back_to_the_picker()
		{
			var items = new List<HospitalAllergyItem> { new() { Text = "Latex test", Row = 1 }, new() { Text = "Kiwi test", Row = 1 } };
			Assert.Equal("allergy", HospitalAllergenCatalog.SnomedField(items, 1));    // two rows claim it
			Assert.Equal("allergy", HospitalAllergenCatalog.SnomedField(items, 5));    // no row sent it
			Assert.Equal("allergy", HospitalAllergenCatalog.SnomedField(items, -1));
			Assert.Equal("allergy", HospitalAllergenCatalog.SnomedField(items, null));
		}

		[Fact]
		public void The_code_is_saved_read_back_and_routed_on_both_patient_forms()
		{
			var svc = Src("BL", "Hospital", "HospitalPatientService.cs");
			Assert.Contains("if (HospitalAllergenCatalog.SnomedRefusal(allergyItems) is { } badCode)", svc);
			Assert.Contains("return HospitalResult.FailAt(HospitalAllergenCatalog.SnomedField(allergyItems, badCode.Row), badCode.Key);", svc);
			Assert.Contains("var code = i.Code == null ? i.Snomed : null;", svc);
			Assert.Contains("have.SnomedCode = code;", svc);
			Assert.Contains("SnomedCode = code, RecordedAt = now", svc);
			Assert.Contains("Snomed = a.AllergenCode == null ? a.SnomedCode : null", Src("BL", "Hospital", "HospitalAllergenCatalog.cs"));

			var picker = Src("wwwroot", "js", "hospital", "hospital-allergy-picker.js");
			Assert.Contains("(!i.code && i.text ? '<div class=\"col-12\">' + label(W.snomed || '') + '<input type=\"text\"", picker);   // free text only
			Assert.Contains("snomed: i.code ? null : ((i.snomed || '').trim() || null), row: x.n", picker);
			Assert.Contains("if (/^c:/.test(v)) { i.code = v.slice(2); i.text = null; i.snomed = null; }", picker);

			var form = Src("wwwroot", "js", "hospital", "hospital-patient-form.js");
			Assert.Contains("root.querySelector('[data-allergy-picker] [data-ap-row=\"' + m[1] + '\"] [data-ap-snomed]')", form);
			Assert.Contains("concat(c ? ['SNOMED\\u00a0CT\\u00a0' + c] : [])", form);   // the edit page's confirm names the code
			Assert.Contains(".map(function (p) { return '\\u2068' + p + '\\u2069'; }).join(' · ');", form);   // sg49b: an Arabic name beside a Latin code keeps its order
			foreach (var key in new[] { HospitalSnomed.BadShape, HospitalSnomed.NotConcept, HospitalSnomed.BadCheck })
				Assert.Contains("\"" + key + "\": 'allergy'", form);   // the fallback map holds the service's exact keys

			Assert.Contains("snomed = T[\"SNOMED CT concept id\"].Value, snomedHint = T[\"Optional, from your SNOMED CT release\"].Value", Src("Views", "Hospital", "_AllergyPicker.cshtml"));
			foreach (var lang in new[] { "", ".ar", ".en", ".fr" })
				Assert.Contains("<data name=\"Optional, from your SNOMED CT release\"", Src("Resources", "HospitalResources" + lang + ".resx"));
		}

		[Fact]
		public void A_test_row_is_badged_as_a_test_row_not_as_a_lab_test()
		{
			// "Test" is the lab's key («التحليل» in Arabic); a test row of the map says «صفّ تجريبي»
			foreach (var view in new[] { "SnomedMap.cshtml", "_SnomedMemberRows.cshtml" })
			{
				var src = Src("Views", "Hospital", view);
				Assert.DoesNotContain("@T[\"Test\"]", src);
				Assert.Contains("@T[\"Test row\"]", src);
			}
		}

		[Fact]
		public void The_screen_joins_the_assistant_and_says_its_figures()
		{
			var program = string.Join("\n", File.ReadAllLines(Path.Combine(Root(), "CrossBuy", "Program.cs")).Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"(^|\s)//.*$", "")));
			Assert.Contains("AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage>()", program);
			Assert.Contains("ViewData[\"PageAiKey\"] = CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage.PageKey", Src("Views", "Hospital", "SnomedMap.cshtml"));
			var said = CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage.Sentence(new HospitalSnomedMapCounts(true, 3, 1, 5, 2, 22));
			Assert.Equal("رموز قائمة مُسبِّبات الحساسية: 3 من 22، التجريبي منها 1. أزواج «يندرج تحت»: 5، التجريبي منها 2.", said.Ar);
			Assert.Equal("Allergen list codes: 3 of 22, 1 of them test. “Falls under” pairs: 5, 2 of them test.", said.En);
			Assert.Contains("SQL-159", CrossBuy.BL.Platform.Ai.Pages.SnomedMapPage.Sentence(new HospitalSnomedMapCounts(false, 0, 0, 0, 0, 0)).En);
			Assert.Contains("public string Action => HospitalActions.Pharmacy;", Src("BL", "Platform", "Ai", "Pages", "SnomedMapPage.cs"));   // the screen's own gate
		}

		[Fact]
		public void The_model_maps_the_slice_as_written()
		{
			var mb = new ModelBuilder();
			HospitalPatientAllergyModel.Configure(mb); HospitalDrugModel.Configure(mb);
			var m = mb.FinalizeModel();
			var allergy = m.FindEntityType(typeof(HospitalPatientAllergy))!.FindProperty(nameof(HospitalPatientAllergy.SnomedCode))!;
			var drug = m.FindEntityType(typeof(HospitalDrug))!.FindProperty(nameof(HospitalDrug.SnomedSubstance))!;
			Assert.Equal(18, allergy.GetMaxLength()); Assert.False(allergy.IsUnicode());
			Assert.Equal(18, drug.GetMaxLength()); Assert.False(drug.IsUnicode());
			Assert.Equal("HospitalSnomedAllergenCodes", m.FindEntityType(typeof(HospitalSnomedAllergenCode))!.GetTableName());
			Assert.Equal("HospitalSnomedAllergenMembers", m.FindEntityType(typeof(HospitalSnomedAllergenMember))!.GetTableName());
			Assert.Contains(m.FindEntityType(typeof(HospitalSnomedAllergenMember))!.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "CompanyId", "AllergenCode", "MemberCode" }));
		}

		// ---- SQL-162 (sg50a): a SNOMED CT map import, whose CSV lives on the document platform ----

		[Fact]
		public void The_import_table_matches_its_slice()
		{
			var m = HospitalSliceParity.Model(HospitalSnomedAllergyModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_snomed_import.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalSnomedImport), "HospitalSnomedImports");
			// sg53: SQL-164 adds Kind ('pairs' or 'dx') to the same table
			var kind = HospitalSliceParity.Slice("hospital_snomed_import_kind.sql");
			HospitalSliceParity.ColumnsMatch(m, s + "\n" + kind, typeof(HospitalSnomedImport), "HospitalSnomedImports");
			Assert.Contains("CHECK (Kind IN ('pairs', 'dx'))", kind);
			Assert.Contains("REFERENCES dbo.PlatformDocuments", s);
			Assert.Contains("CK_HospitalSnomedImports_Counts", s);
		}

		[Fact]
		public void The_import_is_a_files_only_hospital_entity()
		{
			var d = new EntityRegistry(null!).GetDefinitions().Single(x => x.Code == EntityRegistry.HospitalSnomedImport);
			Assert.True(d.SupportsFiles);
			Assert.False(d.SupportsSearch || d.SupportsTimeline || d.SupportsComments || d.SupportsFollowers || d.ListedInRecordPicker);
			Assert.Equal("Hospital", d.Module);
			Assert.Equal("/Hospital/Pharmacy/Snomed", d.RouteTemplate);
		}

		[Fact]
		public void The_import_file_is_the_pharmacys_and_is_never_replaced_or_deleted()
		{
			var r = new HospitalSnomedImportDocumentOwnerResolver(null!);
			Assert.Equal(EntityRegistry.HospitalSnomedImport, r.EntityType);
			foreach (var a in new[] { DocumentAction.Upload, DocumentAction.View, DocumentAction.Download })
				Assert.Equal(CrossBuy.BL.HospitalActions.Pharmacy, r.ModuleActionFor(a));
			foreach (var a in new[] { DocumentAction.Replace, DocumentAction.Delete, DocumentAction.Manage })
				Assert.Equal("hospital-document-unsupported", r.ModuleActionFor(a));
		}

		[Fact]
		public void The_import_owner_is_registered_with_the_document_platform()
		{
			string? text = null;
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && text == null; dir = dir.Parent)
			{
				var f = Path.Combine(dir.FullName, "CrossBuy", "BL", "Documents", "DocumentPlatformRegistration.cs");
				if (File.Exists(f)) text = File.ReadAllText(f);
			}
			Assert.NotNull(text);
			Assert.Contains("IDocumentOwnerResolver, CrossBuy.BL.Hospital.HospitalSnomedImportDocumentOwnerResolver>()", text);
			Assert.Contains("IDocumentOwnerResolver, CrossBuy.BL.Hospital.HospitalSnomedDxImportDocumentOwnerResolver>()", text);
		}

		// ---- sg53 (SQL-164): the diagnosis codes' import is its own owner, so one kind's file never opens through the other ----

		[Fact]
		public void The_diagnosis_import_is_a_files_only_entity_of_the_diagnosis_codes()
		{
			var d = new EntityRegistry(null!).GetDefinitions().Single(x => x.Code == EntityRegistry.HospitalSnomedDxImport);
			Assert.True(d.SupportsFiles);
			Assert.False(d.SupportsSearch || d.SupportsTimeline || d.SupportsComments || d.SupportsFollowers || d.ListedInRecordPicker);
			Assert.Equal("Hospital", d.Module);
			Assert.Equal("/Hospital/Settings/DiagnosisCodes", d.RouteTemplate);
			Assert.NotEqual(EntityRegistry.HospitalSnomedImport, EntityRegistry.HospitalSnomedDxImport);
		}

		[Fact]
		public void The_diagnosis_import_file_is_the_managers_and_is_never_replaced_or_deleted()
		{
			var r = new HospitalSnomedDxImportDocumentOwnerResolver(null!);
			Assert.Equal(EntityRegistry.HospitalSnomedDxImport, r.EntityType);
			foreach (var a in new[] { DocumentAction.Upload, DocumentAction.View, DocumentAction.Download })
				Assert.Equal(CrossBuy.BL.HospitalActions.Manage, r.ModuleActionFor(a));
			foreach (var a in new[] { DocumentAction.Replace, DocumentAction.Delete, DocumentAction.Manage })
				Assert.Equal("hospital-document-unsupported", r.ModuleActionFor(a));
		}

		[Fact]
		public void Each_owner_and_each_registry_case_reads_only_its_own_kind()
		{
			string Src(params string[] parts)
			{
				for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
				{
					var f = Path.Combine(new[] { dir.FullName, "CrossBuy" }.Concat(parts).ToArray());
					if (File.Exists(f)) return File.ReadAllText(f);
				}
				throw new FileNotFoundException(string.Join("/", parts));
			}
			var owners = Src("BL", "Hospital", "HospitalSnomed.cs");
			Assert.Contains("&& x.Kind == HospitalSnomedImportKind.Pairs", owners);
			Assert.Contains("&& x.Kind == HospitalSnomedImportKind.Dx", owners);
			var reg = Src("BL", "Platform", "EntityRegistry.cs");
			Assert.Contains("x.CompanyId == companyId && x.Kind == CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Pairs", reg);
			Assert.Contains("x.CompanyId == companyId && x.Kind == CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Dx", reg);
		}
	}
}
