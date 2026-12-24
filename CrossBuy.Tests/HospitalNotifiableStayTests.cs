using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL SQL-153 — a notifiable disease first diagnosed at discharge (no database). The Ministry's sweep read only
	// the clinics' signed visits; a stay whose signed discharge summary carries a notifiable code (SQL-152) now opens its
	// case too, once per stay and disease, unless a visit during the stay already opened it.
	// ==========================================================================================
	public class HospitalNotifiableStayTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}
		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));
		private const string Slice = "CrossBuy/deploy/sql/hospital_disease_report_stays.sql";
		private static readonly DateTime In = new(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc), Out = new(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Now = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void A_visit_during_the_stay_that_reported_the_disease_covers_it()
		{
			var visits = new List<(int, int, DateTime)> { (23, 4, In.AddDays(1)) };
			Assert.True(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, visits));
			// at the very edges of the stay
			Assert.True(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (23, 4, In) }));
			Assert.True(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (23, 4, Out) }));
		}

		[Fact]
		public void A_visit_outside_the_stay_another_disease_or_another_patient_does_not()
		{
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (23, 4, In.AddMinutes(-1)) }));
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (23, 4, Out.AddMinutes(1)) }));
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (23, 5, In.AddDays(1)) }));
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)> { (25, 4, In.AddDays(1)) }));
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, Out, Now, new List<(int, int, DateTime)>()));
		}

		[Fact]
		public void An_open_stay_runs_to_now()
		{
			Assert.True(HospitalNotifiableRules.CoveredByVisit(23, 4, In, null, Now, new List<(int, int, DateTime)> { (23, 4, Now.AddHours(-1)) }));
			Assert.False(HospitalNotifiableRules.CoveredByVisit(23, 4, In, null, Now, new List<(int, int, DateTime)> { (23, 4, Now.AddHours(1)) }));
		}

		[Fact]
		public void A_case_has_exactly_one_source_in_the_model()
		{
			var r = new HospitalDiseaseReport { AdmissionId = 14 };
			Assert.Null(r.EncounterId);
			Assert.Equal(14, r.AdmissionId);
			Assert.Equal(typeof(int?), typeof(HospitalDiseaseReport).GetProperty(nameof(HospitalDiseaseReport.EncounterId))!.PropertyType);
			Assert.Equal(typeof(int?), typeof(HospitalDiseaseReport).GetProperty(nameof(HospitalDiseaseReport.AdmissionId))!.PropertyType);
			var model = Src("CrossBuy/Models/Context/Hospital/HospitalNotifiable.cs");
			Assert.Contains("e.HasIndex(x => new { x.CompanyId, x.EncounterId, x.DiseaseId }).IsUnique().HasFilter(\"[EncounterId] IS NOT NULL\");", model);
			Assert.Contains("e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.DiseaseId }).IsUnique().HasFilter(\"[AdmissionId] IS NOT NULL\");", model);
		}

		[Fact]
		public void The_slice_refuses_loudly_and_reads_back_what_the_model_maps()
		{
			var sql = Src(Slice);
			Assert.DoesNotContain("CREATE TRIGGER", sql, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotMatch(@"(?im)^\s*(UPDATE|DELETE|INSERT)\s", sql);   // no data written
			// the guards before anything changes: a row with no visit, a duplicate case
			Assert.Contains("THROW 53531", sql);
			Assert.Contains("THROW 53532", sql);
			Assert.True(sql.IndexOf("THROW 53532", StringComparison.Ordinal) < sql.IndexOf("ALTER COLUMN EncounterId int NULL", StringComparison.Ordinal));
			// keys and the check are added WITH CHECK, the indexes filtered and unique, and read back trusted
			Assert.Contains("WITH CHECK ADD CONSTRAINT FK_HospitalDiseaseReports_Encounter FOREIGN KEY (EncounterId) REFERENCES dbo.HospitalEncounters (ID)", sql);
			Assert.Contains("WITH CHECK ADD CONSTRAINT FK_HospitalDiseaseReports_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.HospitalAdmissions (ID)", sql);
			Assert.Contains("CHECK ((EncounterId IS NOT NULL AND AdmissionId IS NULL) OR (EncounterId IS NULL AND AdmissionId IS NOT NULL))", sql);
			Assert.Contains("(CompanyId, EncounterId, DiseaseId) WHERE EncounterId IS NOT NULL", sql);
			Assert.Contains("(CompanyId, AdmissionId, DiseaseId) WHERE AdmissionId IS NOT NULL", sql);
			Assert.Contains("is_not_trusted = 0", sql);
			Assert.Contains("THROW 53533", sql);
			var reg = Src("governance/registry/sql-slices.json");
			Assert.Matches("\"sliceId\": \"SQL-\\d+\",\\s*\"slice\": \"hospital_disease_report_stays.sql\"", reg);
		}

		[Fact]
		public void The_sweep_reads_only_signed_summaries_and_keys_a_stay_case_by_its_stay()
		{
			var svc = Src("CrossBuy/BL/Hospital/HospitalNotifiableService.cs");
			var sweep = svc[svc.IndexOf("public async Task<int> SweepAsync(", StringComparison.Ordinal)..svc.IndexOf("public async Task<HospitalResult> CloseAsync(", StringComparison.Ordinal)];
			Assert.Contains("s.Status == HospitalDischargeSummaryStatus.Signed && s.SignedAt >= floor", sweep);
			Assert.Contains("_db.Set<HospitalDischargeDiagnosis>()", sweep);
			Assert.Contains("EncounterId = null, AdmissionId = s.ID", sweep);
			Assert.Contains("haveStay.Contains((s.ID, d.ID))", sweep);
			Assert.Contains("HospitalNotifiableRules.CoveredByVisit(s.PatientId, d.ID, s.AdmittedAt, s.DischargedAt, nowUtc, visitCases)", sweep);
			// a visit case opened in the same sweep covers the stay too
			Assert.True(sweep.IndexOf("visitCases.Add((f.PatientId, d.ID, at));", StringComparison.Ordinal) < sweep.IndexOf("foreach (var s in stays)", StringComparison.Ordinal));
			// the register says where a stay's case came from, and links to it
			var view = Src("CrossBuy/Views/Hospital/Notifiable.cshtml");
			Assert.Contains("@if (r.AdmissionId != null)", view);
			Assert.Contains("Url.Action(\"DischargeSummary\", new { id = r.AdmissionId })", view);
			foreach (var f in new[] { "", ".ar", ".en", ".fr" })
				Assert.Single(Regex.Matches(Src($"CrossBuy/Resources/HospitalResources{f}.resx"), "name=\"From the discharge summary\"", RegexOptions.IgnoreCase));
		}
	}
}
