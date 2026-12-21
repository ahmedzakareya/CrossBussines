using System.Runtime.CompilerServices;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-123: who READ a patient's results. Lab, radiology, pharmacy and FHIR reads leave a line in the access log with
	// their area; the same person in the same area within 10 minutes is one line; the line never decides the read.
	// Pure: no database (the "never throws" case hands the writer a context that cannot be used at all).
	public class HospitalAccessTrailTests
	{
		[Fact]
		public void Each_patient_is_logged_once_and_not_again_within_the_quiet_time()
		{
			Assert.Equal(new[] { 4, 9 }, HospitalAccessTrailRules.ToLog(new[] { 4, 9, 4, 0, -1 }, Array.Empty<int>()));
			Assert.Equal(new[] { 9 }, HospitalAccessTrailRules.ToLog(new[] { 4, 9 }, new[] { 4 }));     // 4 was read here lately
			Assert.Empty(HospitalAccessTrailRules.ToLog(new[] { 4 }, new[] { 4, 7 }));
			Assert.Equal(TimeSpan.FromMinutes(10), HospitalAccessTrailRules.Quiet);
		}

		[Fact]
		public async Task A_log_that_cannot_be_written_never_breaks_the_read()
		{
			var db = (CrossDbContext)RuntimeHelpers.GetUninitializedObject(typeof(CrossDbContext));
			await HospitalAccessTrail.ReadAsync(db, 1, 5, HospitalAccessArea.Lab, 25, DateTime.UtcNow);
			await HospitalAccessTrail.ReadAsync(db, 1, 5, HospitalAccessArea.Fhir, new[] { 25, 27 }, DateTime.UtcNow);
			await HospitalAccessTrail.ReadAsync(db, 1, 5, "nowhere", 25, DateTime.UtcNow);     // an unknown area: nothing at all
		}

		[Fact]
		public void The_areas_fit_the_column_and_the_check()
		{
			Assert.Equal(new[] { "lab", "radiology", "pharmacy", "fhir" }, HospitalAccessArea.All);
			Assert.All(HospitalAccessArea.All, a => Assert.True(a.Length <= 12));
			var p = HospitalSliceParity.Model(HospitalPatientsModel.Configure).FindEntityType(typeof(HospitalPatientAccessLog))!.FindProperty(nameof(HospitalPatientAccessLog.Area))!;
			Assert.Equal((12, false, true), (p.GetMaxLength(), p.IsUnicode(), p.IsNullable));
		}

		[Fact]
		public void Every_read_door_logs_and_the_privacy_monitor_counts_file_openings_only()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			Assert.Contains("HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Lab, v.Patient.ID", Src("CrossBuy/Controllers/HospitalController.Lab.cs"));
			Assert.Contains("HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Radiology, v.Patient.ID", Src("CrossBuy/Controllers/HospitalController.Radiology.cs"));
			Assert.Contains("HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Pharmacy, sel.Patient.ID", Src("CrossBuy/Controllers/HospitalController.Pharmacy.cs"));
			// FHIR: the patient read, the identifier search and the everything-search
			Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(Src("CrossBuy/Controllers/HospitalFhirApiController.cs"), @"HospitalAccessTrail\.ReadAsync\(Db, ctx\.CompanyId, ctx\.EmployeeId, HospitalAccessArea\.Fhir,").Count);
			Assert.Contains("l.Action == HospitalPatientAccessActions.Open && l.Area == null", Src("CrossBuy/BL/Hospital/HospitalPrivacyService.cs"));
			var sql = Src("CrossBuy/deploy/sql/hospital_access_areas.sql");
			Assert.Contains("ADD Area varchar(12) NULL", sql);
			Assert.Contains("CHECK (Area IS NULL OR Area IN (''lab'',''radiology'',''pharmacy'',''fhir''))", sql);
			Assert.Contains("\"sliceId\": \"SQL-123\"", Src("governance/registry/sql-slices.json"));
		}
	}
}
