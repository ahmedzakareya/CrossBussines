using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL SQL-152 — coded discharge diagnoses (no database). A stay's final diagnosis was free text only: the inpatient
	// claim sent {"text": ...}, the DRG coder typed the principal code by hand, the registers counted only the clinics'
	// visits. The summary now carries its codes from the hospital's catalogue (the principal first), frozen when it is
	// signed; the claim, the claim check, the DRG worklist, the registers, FHIR, the chart summary and the paper read them.
	// ==========================================================================================
	public class HospitalDischargeCodesTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}
		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));
		private static HospitalDiagnosisInput Dx(string code, bool primary = false) => new() { Code = code, Primary = primary };
		private static HospitalDischargeDiagnosis Row(int id, string code, bool principal, int order) =>
			new() { ID = id, CompanyId = 1, SummaryId = 7, AdmissionId = 14, Code = code, Name = "اسم " + code, NameEn = "Name " + code, IsPrincipal = principal, SortOrder = order };

		[Fact]
		public void The_principal_comes_first_the_marked_one_else_the_first_listed()
		{
			var (marked, why) = HospitalDischargeRules.Codes(new[] { Dx("E11.9"), Dx(" "), Dx("J18.9", true), Dx("I10") });
			Assert.Null(why);
			Assert.Equal(new[] { ("J18.9", true), ("E11.9", false), ("I10", false) }, marked);
			var (first, _) = HospitalDischargeRules.Codes(new[] { Dx("E11.9"), Dx("I10") });
			Assert.Equal(new[] { ("E11.9", true), ("I10", false) }, first);
			Assert.Empty(HospitalDischargeRules.Codes(null).Codes);
			Assert.Null(HospitalDischargeRules.Codes(null).Refusal);
		}

		[Fact]
		public void Two_principals_a_repeated_code_or_too_many_codes_are_refused()
		{
			Assert.Equal("Mark exactly one diagnosis as principal", HospitalDischargeRules.Codes(new[] { Dx("E11.9", true), Dx("I10", true) }).Refusal);
			Assert.Equal("A diagnosis is listed twice", HospitalDischargeRules.Codes(new[] { Dx("e11.9"), Dx("E11.9") }).Refusal);
			Assert.Equal("A summary takes at most 25 diagnosis codes", HospitalDischargeRules.Codes(Enumerable.Range(0, 26).Select(i => Dx("A" + i))).Refusal);
			Assert.Null(HospitalDischargeRules.Codes(Enumerable.Range(0, 25).Select(i => Dx("A" + i))).Refusal);
		}

		[Fact]
		public void The_setting_asks_for_a_principal_code_before_signing_and_is_off_by_default()
		{
			var s = new HospitalDischargeInput { FinalDiagnosis = "Pneumonia", Condition = HospitalDischargeCondition.Improved };
			var today = new DateTime(2026, 12, 25);
			Assert.Null(HospitalDischargeRules.SignRefusal(s, today));                     // off: the written diagnosis is enough
			Assert.Equal("Choose the principal diagnosis code before signing", HospitalDischargeRules.SignRefusal(s, today, needsCode: true));
			s.Diagnoses.Add(Dx("J18.9", true));
			Assert.Null(HospitalDischargeRules.SignRefusal(s, today, needsCode: true));
			Assert.False(new HospitalBillingSettings().DischargeNeedsCode);
			Assert.Contains("ADD DischargeNeedsCode bit NOT NULL", Src("CrossBuy/deploy/sql/hospital_discharge_codes.sql"));
			Assert.Contains("DEFAULT (0)", Src("CrossBuy/deploy/sql/hospital_discharge_codes.sql"));
		}

		[Fact]
		public void A_stays_codes_go_out_in_a_visits_shape_principal_first()
		{
			var rows = new[] { Row(3, "I10", false, 2), Row(1, "J18.9", true, 0), Row(2, "E11.9", false, 1) };
			var v = HospitalDischargeCodes.AsVisitDiagnoses(rows);
			Assert.Equal(new[] { "J18.9", "E11.9", "I10" }, v.Select(x => x.Code));
			Assert.True(v[0].IsPrimary); Assert.False(v[1].IsPrimary);
			Assert.Equal("J18.9 Name J18.9", HospitalDischargeCodes.PrincipalText(rows, arabic: false));
			Assert.Equal("J18.9 اسم J18.9", HospitalDischargeCodes.PrincipalText(rows, arabic: true));
			Assert.Null(HospitalDischargeCodes.PrincipalText(Array.Empty<HospitalDischargeDiagnosis>(), false));
			var paper = HospitalDischargePaper.CodesText(rows, arabic: false)!.Split(Environment.NewLine);
			Assert.Equal("J18.9 — Name J18.9 (principal)", paper[0]);
			Assert.Equal(3, paper.Length);
			Assert.Null(HospitalDischargePaper.CodesText(Array.Empty<HospitalDischargeDiagnosis>(), true));
		}

		[Fact]
		public void Fhir_reads_a_discharge_code_as_an_encounter_diagnosis_of_the_stay()
		{
			var o = HospitalFhirResources.DischargeCondition(Row(5, "J18.9", true, 0), 23, new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc));
			Assert.Equal("Condition", (string?)o["resourceType"]);
			Assert.Equal("dx-5", (string?)o["id"]);
			Assert.Equal("encounter-diagnosis", (string?)o["category"]![0]!["coding"]![0]!["code"]);
			Assert.Equal(HospitalFhirResources.Icd10, (string?)o["code"]!["coding"]![0]!["system"]);
			Assert.Equal("J18.9", (string?)o["code"]!["coding"]![0]!["code"]);
			Assert.Equal("Encounter/14", (string?)o["encounter"]!["reference"]);
			Assert.Equal("Patient/23", (string?)o["subject"]!["reference"]);
			Assert.Equal("principal", (string?)o["extension"]![0]!["valueString"]);
		}

		/// The slice creates exactly the columns the model maps (no navigation, so no EF key convention can add one), with
		/// both keys, a trusted read-back that THROWs, and no trigger.
		[Fact]
		public void The_slice_creates_exactly_the_columns_the_model_maps()
		{
			var sql = Src("CrossBuy/deploy/sql/hospital_discharge_codes.sql");
			var create = sql[sql.IndexOf("CREATE TABLE dbo.HospitalDischargeDiagnoses", StringComparison.Ordinal)..sql.IndexOf("CONSTRAINT PK_HospitalDischargeDiagnoses", StringComparison.Ordinal)];
			var cols = Regex.Matches(create, @"\[(\w+)\]").Select(m => m.Groups[1].Value)
				// SQL-163 adds the SNOMED CT concept to the same table
				.Concat(Regex.Matches(Src("CrossBuy/deploy/sql/hospital_snomed_diagnoses.sql"), @"ALTER TABLE dbo\.HospitalDischargeDiagnoses ADD (\w+) ").Select(m => m.Groups[1].Value))
				.OrderBy(x => x).ToList();
			var props = typeof(HospitalDischargeDiagnosis).GetProperties().Select(p => p.Name).OrderBy(x => x).ToList();
			Assert.Equal(props, cols);
			Assert.Contains("FOREIGN KEY (SummaryId) REFERENCES dbo.HospitalDischargeSummaries (ID)", sql);
			Assert.Contains("FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions (ID)", sql);
			Assert.Contains("is_not_trusted = 0", sql);
			Assert.Contains("THROW 53481", sql);
			Assert.Contains("WHERE IsPrincipal = 1", sql);
			Assert.DoesNotContain("CREATE TRIGGER", sql, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain(typeof(HospitalDischargeDiagnosis).GetProperties(), p => !p.PropertyType.IsValueType && p.PropertyType != typeof(string));   // no navigation
			var model = Src("CrossBuy/Models/Context/Hospital/HospitalDischargeSummary.cs");
			Assert.Contains("e.ToTable(\"HospitalDischargeDiagnoses\")", model);
			Assert.Contains("e.Property(x => x.SummaryId).HasColumnName(\"SummaryId\")", model);
			var reg = Src("governance/registry/sql-slices.json");
			Assert.Contains("\"sliceId\": \"SQL-152\"", reg);
			Assert.Contains("\"slice\": \"hospital_discharge_codes.sql\"", reg);
		}

		/// A signed summary is final with its codes: the save refuses before it touches them, and nothing else writes them.
		[Fact]
		public void A_signed_summarys_codes_never_change()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalDischargeService.cs");
			int signed = svc.IndexOf("if (s?.Status == HospitalDischargeSummaryStatus.Signed) return HospitalResult.Fail(\"This summary is signed and cannot change\");", StringComparison.Ordinal),
				remove = svc.IndexOf("_db.RemoveRange(await _db.Set<HospitalDischargeDiagnosis>()", StringComparison.Ordinal),
				add = svc.IndexOf("_db.Add(new HospitalDischargeDiagnosis", StringComparison.Ordinal);
			Assert.True(signed > 0 && remove > signed && add > remove, "the signed check, then the old codes out, then the new ones in");
			Assert.Single(Regex.Matches(svc, @"new HospitalDischargeDiagnosis\b"));
			var writers = Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
				.Where(f => Regex.IsMatch(File.ReadAllText(f), @"new HospitalDischargeDiagnosis\b|Remove\w*\([^)]*HospitalDischargeDiagnosis|Update<HospitalDischargeDiagnosis>|Set<HospitalDischargeDiagnosis>\(\)[^;]*Execute(Update|Delete)"))
				.Select(Path.GetFileName).ToList();
			Assert.Equal(new[] { "HospitalDischargeService.cs" }, writers);
		}

		/// Only a signed summary's codes leave the screen, and each reader that read the text reads them first.
		[Fact]
		public void The_claim_the_check_the_drg_worklist_and_the_registers_read_the_signed_codes()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalDischargeService.cs");
			Assert.Contains("s.Status == HospitalDischargeSummaryStatus.Signed && ids.Contains(d.AdmissionId)", svc);
			foreach (var f in new[] { "CrossBuy/BL/Hospital/HospitalEClaimService.cs", "CrossBuy/BL/Hospital/HospitalClaimScrub.cs", "CrossBuy/BL/Hospital/HospitalDrgService.cs",
				"CrossBuy/BL/Reporting/HospitalManagementSources.cs", "CrossBuy/BL/Hospital/HospitalChartSummary.cs" })
				Assert.Contains("HospitalDischargeCodes.SignedByAdmissionAsync(", Src(f));
			var claim = Src("CrossBuy/BL/Hospital/HospitalEClaimService.cs");
			Assert.Contains("stayCodes.TryGetValue(sa, out var sc) ? HospitalDischargeCodes.AsVisitDiagnoses(sc)", claim);
			Assert.Contains("if (dx.Count == 0 && !string.IsNullOrWhiteSpace(d.FinalDiagnosis))", claim);   // the text only without codes
			Assert.Contains("HospitalScrubDiagnosis.StayUncoded", Src("CrossBuy/BL/Hospital/HospitalClaimScrub.cs"));
			Assert.Contains("public string? StartDx => Assignment?.PrincipalDx ?? Codes.FirstOrDefault(c => c.IsPrincipal)?.Code;", Src("CrossBuy/BL/Hospital/HospitalDrgService.cs"));
			Assert.Contains("data-dx=\"@s.StartDx\"", Src("CrossBuy/Views/Hospital/Drg.cshtml"));
			var reg = Src("CrossBuy/BL/Reporting/HospitalManagementSources.cs");
			Assert.Contains("r[\"Stays\"] = x.Stays;", reg);
			Assert.Contains("HospitalDischargeCodes.PrincipalText(coded.GetValueOrDefault(a.ID), ar) ?? a.Diagnosis", reg);
			Assert.Contains("HospitalDischargeDiagnosis", Src("CrossBuy/BL/Hospital/HospitalFhirApi.cs"));
		}

		/// The paper prints the codes, and its shipped design gains them through the template refresh: one new version of an
		/// untouched shipped template, and the same design built twice compares equal (no second version on the next start).
		[Fact]
		public void The_paper_prints_the_codes_and_its_shipped_design_compares_equal_when_built_twice()
		{
			var def = new HospitalReportDefinitionProvider().GetDefinitions().Single(d => d.Code == HospitalDocumentDatasetCodes.DischargeSummary);
			Assert.Contains(def.Columns, c => c.Key == "Diagnoses");
			string a = ReportLibraryService.ShippedLayoutJson(def), b = ReportLibraryService.ShippedLayoutJson(def);
			Assert.Contains("Diagnoses", a);
			Assert.True(ReportLibraryService.SameShippedLayout(a, b));
			Assert.False(ReportLibraryService.SameShippedLayout(a.Replace("Diagnoses", "DiagnosesX"), b));   // a design without them is a changed one
			Assert.Contains("header[\"Diagnoses\"] = HospitalDischargePaper.CodesText(v.Codes, arabic);", Src("CrossBuy/BL/Reporting/HospitalDocumentSources.cs"));
		}

		/// The screen: the visit's picker, every refusal in red under its field (never only a toast), the gaps said before the
		/// confirm; and the switch on the billing settings saved with the rest.
		[Fact]
		public void The_screen_picks_codes_and_says_each_refusal_under_its_field()
		{
			var v = Src("CrossBuy/Views/Hospital/DischargeSummary.cshtml");
			Assert.Contains("data-dx-picker", v);
			Assert.Contains("<div data-fe-at=\"dx\"></div>", v);
			Assert.Contains("o.diagnoses = dx.map(", v);
			Assert.Contains("if (!fieldError(res.key, res.error || W.failed)) refuse(t, res); return;", v);   // a refusal no field owns still goes in red, never a toast
			Assert.Contains("cbFieldError.refusal(", v);
			Assert.Contains("if (sign ? signGaps() : (clearFieldErrors(), false)) return;", v);
			foreach (var key in new[] { "Choose the principal diagnosis code before signing", "A diagnosis is listed twice", "Mark exactly one diagnosis as principal",
				"Unknown diagnosis code: {0}", "A summary takes at most 25 diagnosis codes", "Write the final diagnosis before signing", "The follow-up date is in the past" })
				Assert.Contains("'" + key + "'", v);
			var bs = Src("CrossBuy/Views/Hospital/BillingSettings.cshtml");
			Assert.Contains("name=\"dischargeNeedsCode\"", bs);
			Assert.Contains("dischargeNeedsCode: form.elements.dischargeNeedsCode.checked", bs);
			Assert.Contains("row.DischargeNeedsCode = input.DischargeNeedsCode;", Src("CrossBuy/BL/Hospital/HospitalBillingService.cs"));
			foreach (var f in new[] { "", ".ar", ".en", ".fr" })
				Assert.Contains("name=\"Choose the principal diagnosis code before signing\"", Src("CrossBuy/Resources/HospitalResources" + f + ".resx"));
		}
	}
}
