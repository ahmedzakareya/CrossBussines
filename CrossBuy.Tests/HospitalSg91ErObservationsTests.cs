using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg91 — an emergency visit keeps a series of observation sets, scored as on the ward. Before, the visit held ONE set
	// on its own row and a re-triage overwrote it; the early-warning scores were the ward's only. A set now belongs to an
	// admission OR an emergency visit (CK_HospitalObservations_Owner). Every reader of the table was listed and either
	// filters the admission explicitly or reads by patient on purpose. Tenancy here is proven by source pins (the visit is
	// reached only through the company-pinned query); no two-tenant run backs it. DB-free: files through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg91ErObservationsTests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));
		static string Svc => Read("CrossBuy", "BL", "Hospital", "HospitalObservationService.cs");
		static string Er => Read("CrossBuy", "BL", "Hospital", "HospitalEmergencyService.cs");
		static string Body(string src, string signature)
		{
			int a = src.IndexOf(signature, StringComparison.Ordinal); Assert.True(a >= 0, "missing: " + signature);
			int b = src.IndexOf("\n\t\t}", a, StringComparison.Ordinal); return src[a..b];
		}

		[Theory]
		[InlineData(false, null, null, "not_found")]
		[InlineData(true, HospitalErStage.Closed, 41, "This visit is already closed")]
		[InlineData(true, HospitalErStage.Treatment, null, "Identify the patient first")]
		[InlineData(true, HospitalErStage.Treatment, 41, null)]
		public void An_emergency_visit_takes_a_set_only_open_and_identified(bool found, string? stage, int? patient, string? refusal)
			=> Assert.Equal(refusal, HospitalObservationService.ErRefusal(found, stage, patient));

		[Fact]
		public async Task An_emergency_set_never_reaches_the_ward_escalation()
		{
			// AdmissionId null == null would read as IS NULL in EF: every emergency set of every patient. The guard returns
			// before the first query — the null context proves no query runs at all.
			var set = new HospitalObservation { CompanyId = 1, AdmissionId = null, ErVisitId = 1009, PatientId = 41, News2 = 9, News2Risk = HospitalNews2Risk.High, Scale = HospitalEwsScale.News2 };
			Assert.Null(await HospitalEwsResponseService.AfterSetAsync(null!, 1, set, null, DateTime.UtcNow, default));
			var body = Body(Read("CrossBuy", "BL", "Hospital", "HospitalEwsResponse.cs"), "public static async Task<HospitalNursingTask?> AfterSetAsync(");
			Assert.Contains("if (set.AdmissionId is not int adm) return null;", body, StringComparison.Ordinal);
			Assert.DoesNotContain("set.AdmissionId ==", body, StringComparison.Ordinal);
			Assert.True(body.IndexOf("is not int adm", StringComparison.Ordinal) < body.IndexOf("SettingsRowAsync", StringComparison.Ordinal), "the guard comes first");
		}

		[Fact]
		public void The_triage_set_is_the_visits_vitals_and_stays_unscored_without_consciousness()
		{
			var v = new HospitalErVisit { BpSystolic = 138, BpDiastolic = 86, HeartRate = 98, RespRate = 18, SpO2 = 97, TemperatureC = 37.0m, PainScore = 5, TriageNote = "fall" };
			var i = HospitalEmergencyService.TriageSet(v);
			Assert.Equal((138, 86, 98, 18, 97, 37.0m, 5, "fall"), (i.SystolicBp!.Value, i.DiastolicBp!.Value, i.HeartRate!.Value, i.RespRate!.Value, i.SpO2!.Value, i.TempC!.Value, i.PainScore!.Value, i.Note!));
			Assert.Null(i.Consciousness);
			Assert.Null(HospitalNews2Rules.Score(i));   // an incomplete set is not scored
		}

		[Fact]
		public void Triage_and_identify_write_the_set_in_their_own_save()
		{
			var triage = Body(Er, "public async Task<HospitalResult> TriageAsync(");
			int add = triage.IndexOf("Obs.AddTriageSetAsync(", StringComparison.Ordinal), save = triage.IndexOf("await _db.SaveChangesAsync(ct)", StringComparison.Ordinal);
			Assert.True(add > 0 && add < save, "the triage adds its set before its one SaveChanges");
			Assert.Equal(1, Regex.Matches(triage, @"SaveChangesAsync").Count);
			var identify = Body(Er, "public async Task<HospitalResult> IdentifyAsync(");
			Assert.True(identify.IndexOf("Obs.AddTriageSetAsync(", StringComparison.Ordinal) < identify.IndexOf("await _db.SaveChangesAsync(ct)", StringComparison.Ordinal));
			Assert.Contains("private HospitalObservationService Obs => _obs ??= new HospitalObservationService(_db, _access);", Er, StringComparison.Ordinal);   // the same context
			var addSet = Body(Svc, "public async Task AddTriageSetAsync(");
			Assert.DoesNotContain("SaveChanges", addSet, StringComparison.Ordinal);
		}

		[Fact]
		public void The_emergency_path_is_pinned_to_the_company()
		{
			var s = Svc;
			Assert.Contains("private IQueryable<HospitalErVisit> ErVisits(BusinessContext ctx) => _db.Set<HospitalErVisit>().Where(v => v.CompanyId == ctx.CompanyId);", s, StringComparison.Ordinal);
			foreach (var m in new[] { "public async Task<(HospitalResult Result, int? News2, string? Risk)> RecordForErAsync(", "public async Task<HospitalObsChart?> ErChartAsync(" })
			{
				var body = Body(s, m);
				Assert.Contains("ErVisits(ctx)", body, StringComparison.Ordinal);
				Assert.DoesNotContain("Set<HospitalErVisit>()", body, StringComparison.Ordinal);
			}
			Assert.Contains("if (input.AdmissionId != 0) return (HospitalResult.Fail(\"not_found\"), null, null);", Body(s, "public async Task<(HospitalResult Result, int? News2, string? Risk)> RecordForErAsync("), StringComparison.Ordinal);
			Assert.Contains("CompanyId = ctx.CompanyId, PatientId = patientId", Body(s, "private static HospitalObservation NewRow("), StringComparison.Ordinal);
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.ErVisitId != null && o.ErVisitId == visitId", Body(s, "public async Task<HospitalObsChart?> ErChartAsync("), StringComparison.Ordinal);
		}

		[Fact]
		public void Every_admission_reader_filters_the_admission_explicitly()
		{
			var s = Svc;
			Assert.Contains("o.AdmissionId != null && ids.Contains(o.AdmissionId.Value)", Body(s, "public async Task<(IReadOnlyList<HospitalObsPatient> Patients, bool Ready)> WardAsync("), StringComparison.Ordinal);
			Assert.Contains("o.AdmissionId != null && o.AdmissionId == admissionId", Body(s, "public async Task<HospitalObsChart?> ChartAsync("), StringComparison.Ordinal);
			// sepsis surveillance compares with an int parameter: NULL never equals it
			Assert.Contains("x.AdmissionId == admissionId", Read("CrossBuy", "BL", "Hospital", "HospitalSurveillanceService.cs"), StringComparison.Ordinal);
			Assert.Matches(@"Task\S* EvaluateAsync\([^)]*int admissionId", Read("CrossBuy", "BL", "Hospital", "HospitalSurveillanceService.cs"));
		}

		[Fact]
		public void One_scoring_function_serves_the_ward_and_the_department()
		{
			var all = string.Join("\n", Directory.GetFiles(Path.Combine(Root, "CrossBuy", "BL"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
			Assert.Equal(1, Regex.Matches(all, @"HospitalNews2Rules\.Score\(").Count);   // ScoreAsync, the one place a set is scored
			Assert.Equal(1, Regex.Matches(all, @"new HospitalObservation\b").Count);       // NewRow, the one place a set is built
			Assert.Equal(3, Regex.Matches(Svc, @"await ScoreAsync\(").Count);              // ward, emergency, triage
		}

		[Fact]
		public void The_slice_makes_a_set_belong_to_exactly_one_owner()
		{
			var sql = Read("CrossBuy", "deploy", "sql", "hospital_er_observations.sql");
			Assert.Contains("CHECK ((AdmissionId IS NULL AND ErVisitId IS NOT NULL) OR (AdmissionId IS NOT NULL AND ErVisitId IS NULL))", sql, StringComparison.Ordinal);
			Assert.Contains("FOREIGN KEY (ErVisitId) REFERENCES dbo.HospitalErVisits(ID)", sql, StringComparison.Ordinal);
			Assert.Contains("FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions(ID)", sql, StringComparison.Ordinal);   // back, unchanged
			Assert.Contains("ALTER COLUMN AdmissionId int NULL", sql, StringComparison.Ordinal);
			Assert.DoesNotContain("CREATE TRIGGER", sql.ToUpperInvariant(), StringComparison.Ordinal);
			Assert.Contains("OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.HospitalObservations'))", sql, StringComparison.Ordinal);   // no trigger: EF needs no HasTrigger
			Assert.Contains("THROW 53692, 'hospital_er_observations.sql did not read back as written.'", sql, StringComparison.Ordinal);
			Assert.Matches(@"-- Hospital SQL-\d{3} - sg91", sql);
			HospitalSliceParity.CheckedPrerequisites(sql);
			var model = Read("CrossBuy", "Models", "Context", "Hospital", "HospitalObservations.cs");
			Assert.Contains("public int? AdmissionId { get; set; }", model, StringComparison.Ordinal);
			Assert.Contains("public int? ErVisitId { get; set; }", model, StringComparison.Ordinal);
		}

		[Fact]
		public void The_department_and_the_ward_share_one_entry_form()
		{
			var partial = Read("CrossBuy", "Views", "Hospital", "_ObsEntryModal.cshtml");
			Assert.Contains("id=\"obsModal\"", partial, StringComparison.Ordinal);
			foreach (var v in new[] { "Nursing.cshtml", "Emergency.cshtml" })
			{
				var view = Read("CrossBuy", "Views", "Hospital", v);
				Assert.Contains("<partial name=\"_ObsEntryModal\"", view, StringComparison.Ordinal);
				Assert.Contains("hospital-obs-entry.js", view, StringComparison.Ordinal);
				Assert.DoesNotContain("data-ob=\"respRate\"", view, StringComparison.Ordinal);   // no second copy of the form
				Assert.Contains("HospObsEntry.body(oEl)", view, StringComparison.Ordinal);
			}
			Assert.Contains("\"ObsFor\", \"er\"", Read("CrossBuy", "Views", "Hospital", "Emergency.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_score_badge_wears_theme_colours()
		{
			Assert.Equal("badge-danger", HospitalNews2Rules.Badge(HospitalNews2Risk.High));
			Assert.Equal("badge-light-danger", HospitalNews2Rules.Badge(HospitalNews2Risk.Medium));
			Assert.Equal("badge-light-danger", HospitalNews2Rules.Badge(HospitalNews2Risk.LowSingle));
			Assert.Equal("badge-light", HospitalNews2Rules.Badge(HospitalNews2Risk.Low));
			var body = Body(Svc, "public static string Badge(string? risk)");
			Assert.DoesNotContain("success", body, StringComparison.Ordinal);
			Assert.DoesNotContain("warning", body, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("HospitalResources.resx")]
		[InlineData("HospitalResources.ar.resx")]
		[InlineData("HospitalResources.en.resx")]
		[InlineData("HospitalResources.fr.resx")]
		public void The_new_sentences_exist_in_every_language(string file)
		{
			var x = Read("CrossBuy", "Resources", file);
			foreach (var k in new[] { "Identify the patient first", "NEWS2 is worked out when all seven readings are entered. A set taken in the emergency department opens no ward task: tell the doctor of a rising score.",
				"This child is under 16, so the set is scored on PEWS (by age), not NEWS2. All seven PEWS readings are needed.",
				"This patient is pregnant or within 42 days of a birth, so the set is read on the obstetric chart (MEOWS)." })
				Assert.Contains("<data name=\"" + k + "\"", x, StringComparison.Ordinal);
		}
	}
}
