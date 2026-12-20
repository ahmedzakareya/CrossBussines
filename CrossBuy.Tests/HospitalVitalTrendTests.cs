using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// Device linking: the vital-signs trend the doctor and the consultant read. Points run oldest to newest in ward time,
	// each carries the monitor it came from (accepted by the nurse) or none when entered by hand. Pure: no database.
	public class HospitalVitalTrendTests
	{
		private static HospitalObservation O(int id, DateTime utc, int? hr = 80) => new() { ID = id, TakenAt = utc, HeartRate = hr, SpO2 = 97, SystolicBp = 120, DiastolicBp = 80 };

		[Fact]
		public void Points_run_oldest_first_with_the_monitor_of_each()
		{
			var t0 = new DateTime(2026, 12, 20, 6, 0, 0, DateTimeKind.Utc);
			var obs = new[] { O(3, t0.AddHours(2)), O(1, t0), O(2, t0.AddHours(1), null) };   // newest first, as the table reads, but shuffled
			var trend = new HospitalVitalTrend(obs, new Dictionary<int, string> { [2] = "MINDRAY-BED7" });
			var pts = HospitalVitalTrendRules.Points(trend);
			Assert.Equal(new[] { 1, 2, 3 }, pts.Select(p => p.Id));
			Assert.Equal(new string?[] { null, "MINDRAY-BED7", null }, pts.Select(p => p.Device));
			Assert.Null(pts[1].HeartRate);
			Assert.Equal(HospitalNursingService.UtcToWard(t0), pts[0].WardAt);
			Assert.Equal(1, trend.FromDevices);
		}

		[Fact]
		public void Two_sets_at_the_same_minute_keep_their_entry_order()
		{
			var t = new DateTime(2026, 12, 20, 6, 0, 0, DateTimeKind.Utc);
			var pts = HospitalVitalTrendRules.Points(new HospitalVitalTrend(new[] { O(9, t), O(4, t) }, new Dictionary<int, string>()));
			Assert.Equal(new[] { 4, 9 }, pts.Select(p => p.Id));
		}

		[Fact]
		public void An_empty_trend_has_no_points() =>
			Assert.Empty(HospitalVitalTrendRules.Points(HospitalVitalTrend.Empty));

		[Fact]
		public void Both_screens_use_the_one_trend_and_load_it_with_the_monitors()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, "CrossBuy", p));
			Assert.Contains("<partial name=\"_HospitalVitalTrend\"", Src("Views/ConsultPortal/Patient.cshtml"));
			Assert.Contains("<partial name=\"_HospitalVitalTrend\"", Src("Views/Hospital/Patient.cshtml"));
			Assert.Contains("HospitalVitalTrendRules.LoadAsync(_db, co, pid, ct)", Src("BL/Hospital/HospitalExternalConsultService.cs"));
			var ctl = Src("Controllers/HospitalController.Patients.cs");
			Assert.Contains("if (ViewBag.CanClinical == true) ViewBag.Vitals = await HospitalVitalTrendRules.LoadAsync(", ctl);   // reception never gets the vitals
			Assert.Contains("HospitalDeviceVitalStatus.Accepted", Src("BL/Hospital/HospitalVitalTrend.cs"));                        // only what a nurse accepted
			foreach (var lang in new[] { "", ".en", ".ar", ".fr" })
				foreach (var k in new[] { "Monitor: {0}", "Entered by hand", "From a monitor ({0})" })
					Assert.Contains("<data name=\"" + k + "\"", Src("Resources/HospitalResources" + lang + ".resx"));
		}
	}
}
