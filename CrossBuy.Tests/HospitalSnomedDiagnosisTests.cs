using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// SQL-163 (sg51a) — SNOMED CT next to ICD-10 (Primary 2026-12-25, item 3). DATABASE-FREE: the model against its slices,
	// the screen's gates and words in their text. The catalogue's SNOMED column is the hospital's own ICD-10 -> SNOMED CT map.
	// ==========================================================================================
	public class HospitalSnomedDiagnosisTests
	{
		private const string Rule = "SnomedCode IS NULL OR (LEN(SnomedCode) BETWEEN 6 AND 18 AND SnomedCode NOT LIKE '%[^0-9]%' AND SnomedCode NOT LIKE '0%')";

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}
		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));

		[Theory]
		[InlineData(typeof(HospitalDiagnosisCode), "HospitalDiagnosisCodes")]
		[InlineData(typeof(HospitalEncounterDiagnosis), "HospitalEncounterDiagnoses")]
		public void The_consultation_tables_match_their_slices(Type entity, string table)
		{
			var m = HospitalSliceParity.Model(HospitalConsultationModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_h5_consultation.sql") + Environment.NewLine + HospitalSliceParity.Slice("hospital_snomed_diagnoses.sql");
			// the table NAME comes from CrossDbContext's DbSet (HospitalConsultationSqlTests pins it against the database); the columns are pinned here
			HospitalSliceParity.ColumnsMatch(m, s, entity, table);
		}

		[Fact]
		public void Every_snomed_column_is_varchar_18_and_its_check_is_the_allergy_rule_exactly()
		{
			// Primary's decision 2: the same shape as SQL-159, so the hospital's SNOMED CT columns cannot diverge
			Assert.Contains(Rule, HospitalSliceParity.Slice("hospital_snomed_allergy.sql"));
			var s = HospitalSliceParity.Slice("hospital_snomed_diagnoses.sql");
			foreach (var t in new[] { "HospitalDiagnosisCodes", "HospitalEncounterDiagnoses", "HospitalDischargeDiagnoses", "HospitalProblems" })
				Assert.Contains($"ALTER TABLE dbo.{t} ADD SnomedCode varchar(18) NULL\n        CONSTRAINT CK_{t}_Snomed CHECK ({Rule});", s.Replace("\r\n", "\n"));
			foreach (var (configure, type) in new (Action<ModelBuilder>, Type)[]
			{
				(HospitalConsultationModel.Configure, typeof(HospitalDiagnosisCode)), (HospitalConsultationModel.Configure, typeof(HospitalEncounterDiagnosis)),
				(HospitalDischargeSummaryModel.Configure, typeof(HospitalDischargeDiagnosis)), (HospitalCarePlanModel.Configure, typeof(HospitalProblem)),
			})
			{
				var p = HospitalSliceParity.Model(configure).FindEntityType(type)!.FindProperty("SnomedCode")!;
				Assert.Equal(18, p.GetMaxLength());
				Assert.False(p.IsUnicode());
				Assert.True(p.IsNullable);
			}
		}

		[Fact]
		public void The_screen_and_its_save_have_the_manage_gate_and_a_refusal_goes_under_the_rows_box()
		{
			var c = Src("Controllers", "HospitalController.DiagnosisCodes.cs");
			Assert.Contains("[HttpGet(\"Settings/DiagnosisCodes\")]\n\t\t[HospitalPerm(HospitalActions.Manage)]", c.Replace("\r\n", "\n"));
			Assert.Contains("[HttpGet(\"Settings/DiagnosisCodes/Rows\")]\n\t\t[HospitalPerm(HospitalActions.Manage)]", c.Replace("\r\n", "\n"));
			Assert.Contains("[HttpPost(\"Settings/DiagnosisCodes/{id:int}/Snomed\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			var s = Src("BL", "Hospital", "HospitalDiagnosisCatalogService.cs");
			Assert.Contains("HospitalSnomed.Refusal(code) is string bad) return HospitalResult.FailAt(\"snomedCode\", bad)", s);
			Assert.Contains("c.ID == id && c.CompanyId == ctx.CompanyId", s);
			var v = Src("Views", "Hospital", "DiagnosisCodes.cshtml");
			Assert.Contains("W.askSet.replace('{0}', label).replace('{1}', code)", v);   // the confirm names the code and the concept
			Assert.Contains("cbFieldError.refusal(tr, res, { at: b, failed: W.failed })", v);
			Assert.Contains("DiagnosisCodesPage.PageKey", v);
			Assert.Contains("Action = \"DiagnosisCodes\", Controller = \"Hospital\"", Src("Models", "Menu", "MainMenu.cs"));
		}

		[Fact]
		public void The_screen_joins_the_assistant_under_its_own_gate()
		{
			Assert.Contains("AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.DiagnosisCodesPage>()", Src("Program.cs"));
			Assert.Contains("public string Action => HospitalActions.Manage;", Src("BL", "Platform", "Ai", "Pages", "DiagnosisCodesPage.cs"));
			var said = CrossBuy.BL.Platform.Ai.Pages.DiagnosisCodesPage.Sentence(new HospitalDiagnosisCatalogCounts(true, 133, 7));
			Assert.Contains("133", said.Ar); Assert.Contains("7", said.Ar);
			Assert.Contains("133", said.En); Assert.Contains("7", said.En);
			Assert.Contains("SQL-163", CrossBuy.BL.Platform.Ai.Pages.DiagnosisCodesPage.Sentence(new HospitalDiagnosisCatalogCounts(false, 0, 0)).En);
		}

		[Fact]
		public void Every_language_has_the_two_confirms_with_their_values()
		{
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
			{
				var x = System.Xml.Linq.XDocument.Parse(Src("Resources", f));
				string V(string k) => x.Root!.Elements("data").Single(d => (string?)d.Attribute("name") == k).Element("value")!.Value;
				var set = V("Save the SNOMED CT concept {1} for the ICD-10 code {0}?");
				Assert.Contains("{0}", set); Assert.Contains("{1}", set);
				Assert.Contains("{0}", V("Remove the SNOMED CT concept of the ICD-10 code {0}?"));
				Assert.NotEmpty(V(HospitalDiagnosisCatalogService.NoSlice));
			}
		}

		[Fact]
		public void The_import_example_reads_left_to_right_in_arabic_too()
			=> Assert.Contains("dir=\"ltr\" style=\"text-align:start\">allergen,member,term", Src("Views", "Hospital", "_SnomedImport.cshtml"));   // sg53: the shared import

		// ---- 3b (sg52): the concept travels with the picked code, server-side only -----------------------------------

		[Fact]
		public void A_picked_code_copies_the_catalogues_concept_on_every_path()
		{
			Assert.Contains("NameEn = c.NameEn, SnomedCode = c.SnomedCode, IsPrimary = d.Primary", Src("BL", "Hospital", "HospitalConsultationService.cs"));
			var dis = Src("BL", "Hospital", "HospitalDischargeService.cs");
			Assert.Contains("NameEn = c.NameEn, SnomedCode = c.SnomedCode, IsPrincipal = principal", dis);
			Assert.Contains("NameEn = r.NameEn, SnomedCode = r.SnomedCode, IsPrimary = r.IsPrincipal", dis);   // a stay's codes travel like a visit's
			var cp = Src("BL", "Hospital", "HospitalCarePlanService.cs");
			Assert.Contains("var snomed = dx != null ? dx.SnomedCode : HospitalSnomed.Clean(input.SnomedCode);", cp);   // the catalogue wins over the box
			Assert.Contains("if (dx == null && snomed != null && HospitalSnomed.Refusal(snomed) is string badSnomed) return HospitalResult.FailAt(\"snomedCode\", badSnomed);", cp);
			Assert.Contains("NameEn = Short(dx?.NameEn), SnomedCode = snomed,", cp);
		}

		[Fact]
		public void Changing_a_catalogue_concept_never_rewrites_what_was_recorded()
		{
			var s = Src("BL", "Hospital", "HospitalDiagnosisCatalogService.cs");
			foreach (var held in new[] { "HospitalEncounterDiagnos", "HospitalDischargeDiagnos", "HospitalProblem" })
				Assert.DoesNotContain(held, s);
		}

		[Fact]
		public void Fhir_sends_the_concept_after_the_icd10_code()
		{
			var both = HospitalFhirResources.Diagnosis("A00.9", "9999991108", "Cholera").ToJsonString();
			Assert.Equal("{\"coding\":[{\"system\":\"http://hl7.org/fhir/sid/icd-10\",\"code\":\"A00.9\",\"display\":\"Cholera\"},{\"system\":\"http://snomed.info/sct\",\"code\":\"9999991108\"}],\"text\":\"Cholera\"}", both);
			Assert.DoesNotContain("snomed", HospitalFhirResources.Diagnosis("A00.9", null, "Cholera").ToJsonString());
			Assert.Equal("{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"9999991108\"}],\"text\":\"Test\"}", HospitalFhirResources.Diagnosis(null, "9999991108", "Test").ToJsonString());
			Assert.Equal("{\"text\":\"Test\"}", HospitalFhirResources.Diagnosis(" ", null, "Test").ToJsonString());

			var p = new HospitalProblem { ID = 7, PatientId = 23, Name = "اختبار", NameEn = "Test", Kind = HospitalProblemKind.All[0], Status = HospitalProblemStatus.Active, CreatedAt = new DateTime(2026, 12, 25), SnomedCode = "9999991108" };
			Assert.Contains("\"system\":\"http://snomed.info/sct\",\"code\":\"9999991108\"", HospitalFhirResources.Condition(p).ToJsonString());
			var d = new HospitalDischargeDiagnosis { ID = 3, AdmissionId = 5, Code = "A00.9", Name = "الكوليرا", NameEn = "Cholera", IsPrincipal = true, SnomedCode = "9999991108" };
			var dj = HospitalFhirResources.DischargeCondition(d, 23, new DateTime(2026, 12, 25)).ToJsonString();
			Assert.True(dj.IndexOf("icd-10", StringComparison.Ordinal) < dj.IndexOf("snomed.info", StringComparison.Ordinal));
		}

		[Fact]
		public void A_written_problem_takes_a_concept_and_a_refusal_goes_under_its_box()
		{
			var panel = Src("Views", "Hospital", "_CarePlanPanel.cshtml");
			Assert.Contains("data-pb=\"snomedCode\"", panel);
			Assert.Contains("data-pb-snomed>SNOMED CT @p.SnomedCode</bdi>", panel);
			var n = Src("Views", "Hospital", "Nursing.cshtml");
			Assert.Contains("(g.snomedCode && !g.code ? ' · SNOMED CT ' + g.snomedCode : '')", n);   // the confirm names the concept it saves
			Assert.Contains("done(res && !res.ok && res.field === 'snomedCode' ? mEl.querySelector('[data-pb=\"snomedCode\"]') : p)(res)", n);   // a null answer still reaches done()
			Assert.Contains("W.addProblem.replace('{0}', function () { return who(); }).replace('{1}', function () {", n);   // a «$&» in a written name is text, not a pattern
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.ar.resx", "HospitalResources.en.resx", "HospitalResources.fr.resx" })
				Assert.Contains("name=\"For a written problem; a picked code brings its own concept from the diagnosis codes\"", Src("Resources", f));
		}
	}
}
