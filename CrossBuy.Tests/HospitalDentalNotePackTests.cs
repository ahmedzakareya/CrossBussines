using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// DENTAL PHASE 1 — note templates per procedure. What must never happen: a concept or a field the designer itself would
	// refuse; a field on a concept the pack does not define; a note with no required field; a procedure category that
	// opens a template the pack does not have; a concept shared with the specialty pack defined two different ways (the
	// first pack laid in would silently win); a template code another pack already uses.
	// ==========================================================================================
	public class HospitalDentalNotePackTests
	{
		private static readonly Dictionary<string, HospitalPackConcept> ByCode = HospitalDentalNotePack.Concepts.ToDictionary(c => c.Code);

		[Fact]
		public void Every_concept_passes_the_designers_own_rules()
		{
			Assert.Equal(HospitalDentalNotePack.Concepts.Count, ByCode.Count);   // no code twice
			foreach (var c in HospitalDentalNotePack.Concepts)
			{
				var why = HospitalConceptRules.Refusal(new HospitalConceptInput { Code = c.Code, CodeSystem = c.System, Name = c.Ar, NameEn = c.En, ValueType = c.Type, Unit = c.Unit, Decimals = c.Decimals,
					NormalLow = c.NormalLow, NormalHigh = c.NormalHigh, Choices = c.Choices, Calculator = c.Calculator, CalcInputs = c.Inputs, LabAnalyteCode = c.Lab });
				Assert.True(why == null, c.Code + ": " + why);
				Assert.True(c.Code.Length <= 60 && (c.Unit ?? "").Length <= 30 && c.Ar.Length <= 150 && c.En.Length <= 150, c.Code);
				Assert.Contains(c.Ar, ch => ch >= '؀' && ch <= 'ۿ');   // the Arabic name is Arabic
				if (c.Type == HospitalConceptType.Choice)
				{
					var choices = HospitalConceptRules.Choices(c.Choices);
					Assert.True(choices.Count >= 2, c.Code);
					Assert.Equal(choices.Count, choices.Select(x => x.Code).Distinct().Count());
				}
			}
		}

		[Fact]
		public void Every_note_reads_pack_concepts_has_a_required_field_and_valid_alerts()
		{
			Assert.Equal(9, HospitalDentalNotePack.Templates.Count);   // seven procedure notes, then the paediatric and the perio diagnosis notes
			Assert.Equal(HospitalDentalNotePack.Templates.Count, HospitalDentalNotePack.Templates.Select(t => t.Code).Distinct().Count());
			foreach (var t in HospitalDentalNotePack.Templates)
			{
				Assert.Equal(HospitalDentalNotePack.Dept, t.Dept);
				Assert.Null(HospitalTemplateRules.CreateRefusal(new HospitalTemplateInput { Code = t.Code, Name = t.Ar, NameEn = t.En }));
				Assert.True(t.Code.Length <= 40, t.Code);
				Assert.Contains(t.Fields, f => f.Required);
				Assert.Equal(t.Fields.Count, t.Fields.Select(f => f.Concept).Distinct().Count());   // a concept once per note
				foreach (var f in t.Fields)
				{
					Assert.True(ByCode.ContainsKey(f.Concept), t.Code + " → " + f.Concept);
					var c = ByCode[f.Concept];
					var concept = new HospitalConcept { Code = c.Code, ValueType = c.Type, IsActive = true, LabAnalyteCode = c.Lab };
					var why = HospitalTemplateRules.FieldRefusal(new HospitalTemplateFieldInput { ConceptId = 1, Section = f.SectionAr, SectionEn = f.SectionEn, Required = f.Required,
						ValueSource = f.Source ?? HospitalValueSource.Manual, LookbackDays = f.Lookback, AlertAbove = f.AlertAbove, AlertBelow = f.AlertBelow, AlertText = f.AlertAr, AlertTextEn = f.AlertEn },
						concept, Array.Empty<HospitalClinicalTemplateField>(), null);
					Assert.True(why == null, t.Code + "/" + f.Concept + ": " + why);
				}
			}
		}

		[Fact]
		public void Every_procedure_category_opens_a_note_the_pack_has()
		{
			var codes = HospitalDentalNotePack.Templates.Select(t => t.Code).ToHashSet();
			foreach (var cat in HospitalDentalCategory.All)
			{
				var t = HospitalDentalNotePack.ForCategory(cat);
				if (cat == HospitalDentalCategory.Diagnostic) Assert.Null(t);   // an examination is the consultation itself
				else Assert.True(t != null && codes.Contains(t), cat + " → " + t);
			}
			Assert.Null(HospitalDentalNotePack.ForCategory(null));
			// a CDT periodontal code (D4xxx) takes the perio note whatever its fee-schedule category
			Assert.Equal("DENT-PERIO", HospitalDentalNotePack.ForProcedure(HospitalDentalCategory.Preventive, "D4341"));
			Assert.Equal("DENT-PERIO", HospitalDentalNotePack.ForProcedure(HospitalDentalCategory.Surgery, "D4342"));
			Assert.Equal("DENT-PREV", HospitalDentalNotePack.ForProcedure(HospitalDentalCategory.Preventive, "D1110"));
			Assert.Equal("DENT-ENDO", HospitalDentalNotePack.ForProcedure(HospitalDentalCategory.Endodontic, null));
			Assert.Contains("DENT-PERIO", codes);
		}

		[Fact]
		public void A_concept_shared_with_the_specialty_pack_is_defined_the_same_way_and_no_template_code_is_shared()
		{
			var specialty = HospitalSpecialtyPack.Concepts.ToDictionary(c => c.Code);
			foreach (var c in HospitalDentalNotePack.Concepts.Where(c => specialty.ContainsKey(c.Code)))
				Assert.Equal(specialty[c.Code], c);
			Assert.Empty(HospitalDentalNotePack.Templates.Select(t => t.Code).Intersect(HospitalSpecialtyPack.Templates.Select(t => t.Code)));
			// the two packs go through the same seeding path, each with its own publish note
			Assert.Same(HospitalDentalNotePack.Templates, HospitalDentalNotePack.Pack.Templates);
			Assert.Same(HospitalSpecialtyPack.Templates, HospitalSpecialtyPack.Pack.Templates);
			Assert.NotEqual(HospitalSpecialtyPack.Pack.PublishNoteEn, HospitalDentalNotePack.Pack.PublishNoteEn);
		}

		[Fact]
		public void A_child_visit_adds_the_paediatric_note_and_an_adult_perio_visit_adds_the_diagnosis()
		{
			var codes = HospitalDentalNotePack.Templates.Select(t => t.Code).ToHashSet();
			// adult: the procedure's note alone
			Assert.Equal(new[] { "DENT-REST" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Restorative, "D2391", 40m));
			Assert.Equal(new[] { "DENT-PREV" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Preventive, "D1110", null));   // age unknown: an adult
			Assert.Empty(HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Diagnostic, "D0120", 40m));
			Assert.Empty(HospitalDentalNotePack.ForVisit(null, null, 30m));
			// adult perio: the diagnosis first (the stage is confirmed there), then the treatment note
			Assert.Equal(new[] { "DENT-PDX", "DENT-PERIO" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Preventive, "D4341", 52m));
			// child (under 14): the paediatric note on every visit; it replaces the preventive note it already covers
			Assert.Equal(new[] { "DENT-REST", "DENT-PEDO" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Restorative, "D2391", 7.5m));
			Assert.Equal(new[] { "DENT-PEDO" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Preventive, "D1206", 6m));
			Assert.Equal(new[] { "DENT-PEDO" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Diagnostic, "D0150", 4m));
			Assert.Equal(new[] { "DENT-SURG", "DENT-PEDO" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Surgery, "D7140", 13.99m));
			Assert.Equal(new[] { "DENT-REST" }, HospitalDentalNotePack.ForVisit(HospitalDentalCategory.Restorative, "D2391", HospitalDentalNotePack.ChildUnderYears));   // 14: no longer a child
			foreach (var cat in HospitalDentalCategory.All.Cast<string?>().Append(null))
				foreach (var age in new decimal?[] { null, 5m, 40m })
					Assert.All(HospitalDentalNotePack.ForVisit(cat, cat == HospitalDentalCategory.Surgery ? "D4260" : null, age), c => Assert.Contains(c, codes));
		}

		[Fact]
		public void The_paediatric_note_records_behaviour_and_the_diagnosis_note_the_stage_and_grade()
		{
			var pedo = HospitalDentalNotePack.Templates.Single(t => t.Code == "DENT-PEDO");
			Assert.All(new[] { "LOCAL-DENT-FRANKL", "LOCAL-DENT-BM", "LOCAL-DENT-CAMBRA" }, c => Assert.True(pedo.Fields.Single(f => f.Concept == c).Required, c));
			Assert.Equal(4, HospitalConceptRules.Choices(HospitalDentalNotePack.Concepts.Single(c => c.Code == "LOCAL-DENT-FRANKL").Choices).Count);   // Frankl 1–4
			var pdx = HospitalDentalNotePack.Templates.Single(t => t.Code == "DENT-PDX");
			Assert.All(new[] { "LOCAL-DENT-PSTAGE", "LOCAL-DENT-PEXT", "LOCAL-DENT-PGRADE" }, c => Assert.True(pdx.Fields.Single(f => f.Concept == c).Required, c));
			// the stage note's choices are the staging rule's own values: 1–4, and the extents it suggests
			Assert.Equal(new[] { "1", "2", "3", "4" }, HospitalConceptRules.Choices(HospitalDentalNotePack.Concepts.Single(c => c.Code == "LOCAL-DENT-PSTAGE").Choices).Select(x => x.Code));
			Assert.Equal(new[] { "L", "G", "MI" }, HospitalConceptRules.Choices(HospitalDentalNotePack.Concepts.Single(c => c.Code == "LOCAL-DENT-PEXT").Choices).Select(x => x.Code));
			// grade C's evidence alerts: ten cigarettes a day, HbA1c 7% (read from the lab)
			Assert.Equal(9, pdx.Fields.Single(f => f.Concept == "LOCAL-DENT-CIGS").AlertAbove);
			var a1c = pdx.Fields.Single(f => f.Concept == "4548-4");
			Assert.Equal(HospitalValueSource.LastLab, a1c.Source);
			Assert.Equal(6.9m, a1c.AlertAbove);
		}
	}
}
