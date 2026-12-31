using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — the early warning score fits the patient, with no database. A child under 16 is scored on Bedside PEWS
	// by age band, a woman pregnant or within 42 days of a birth is read on MEOWS (red and yellow readings), everyone else
	// on NEWS2. Every age-band edge, every PEWS cut of the oldest band, every MEOWS zone edge, the triggers, the task text
	// and the slice's checks are pinned: a score that slips one band at a boundary is exactly the error that hides.
	// ==========================================================================================
	public class HospitalEarlyWarningTests
	{
		private static readonly DateTime Today = new(2026, 12, 24);

		// ---------------- which scale ----------------

		[Theory]
		[InlineData("2026-09-25", 0)] [InlineData("2026-09-24", 1)]   // three months
		[InlineData("2025-12-25", 1)] [InlineData("2025-12-24", 2)]   // one year
		[InlineData("2021-12-25", 2)] [InlineData("2021-12-24", 3)]   // five years
		[InlineData("2013-12-25", 3)] [InlineData("2013-12-24", 4)]   // thirteen years
		public void Age_bands_change_on_the_birthday(string birth, int band) =>
			Assert.Equal(band, HospitalEarlyWarningRules.Band(DateTime.Parse(birth), Today));

		[Theory]
		[InlineData("2010-12-25", false, HospitalEwsScale.Pews)]    // fifteen: still a child
		[InlineData("2010-12-24", false, HospitalEwsScale.News2)]   // sixteen today: an adult chart
		[InlineData("1990-05-01", false, HospitalEwsScale.News2)]
		[InlineData("1990-05-01", true, HospitalEwsScale.Meows)]
		[InlineData("2011-03-01", true, HospitalEwsScale.Meows)]    // obstetric wins over age
		[InlineData(null, false, HospitalEwsScale.News2)]           // no birth date: NEWS2, as before
		public void The_scale_fits_the_patient(string? birth, bool obstetric, string scale) =>
			Assert.Equal(scale, HospitalEarlyWarningRules.ScaleFor(birth == null ? null : DateTime.Parse(birth), obstetric, Today));

		[Fact]
		public void Obstetric_means_pregnant_or_within_42_days()
		{
			var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
			Assert.True(HospitalEarlyWarningRules.Obstetric(true, null, now));
			Assert.True(HospitalEarlyWarningRules.Obstetric(false, now.AddDays(-42), now));
			Assert.False(HospitalEarlyWarningRules.Obstetric(false, now.AddDays(-42).AddMinutes(-1), now));
			Assert.False(HospitalEarlyWarningRules.Obstetric(false, now.AddHours(1), now));   // an end in the future is a mistyped date, not a birth
			Assert.False(HospitalEarlyWarningRules.Obstetric(false, null, now));
		}

		// ---------------- PEWS ----------------

		[Theory]
		[InlineData(99, 0)] [InlineData(100, 1)] [InlineData(119, 1)] [InlineData(120, 2)] [InlineData(139, 2)] [InlineData(140, 4)]
		[InlineData(61, 0)] [InlineData(60, 1)] [InlineData(51, 1)] [InlineData(50, 2)] [InlineData(41, 2)] [InlineData(40, 4)]
		public void Pews_heart_rate_over_twelve(int hr, int score) => Assert.Equal(score, HospitalEarlyWarningRules.PewsHeart(hr, 4));

		[Theory]
		[InlineData(129, 0)] [InlineData(130, 1)] [InlineData(150, 2)] [InlineData(190, 4)]
		[InlineData(101, 0)] [InlineData(100, 1)] [InlineData(85, 2)] [InlineData(75, 4)]
		public void Pews_systolic_over_twelve(int sbp, int score) => Assert.Equal(score, HospitalEarlyWarningRules.PewsSystolic(sbp, 4));

		[Theory]
		[InlineData(16, 0)] [InlineData(17, 1)] [InlineData(23, 2)] [InlineData(30, 4)]
		[InlineData(12, 0)] [InlineData(11, 1)] [InlineData(10, 2)] [InlineData(9, 4)]
		public void Pews_respiration_over_twelve(int rr, int score) => Assert.Equal(score, HospitalEarlyWarningRules.PewsResp(rr, 4));

		[Fact]
		public void A_heart_rate_normal_for_a_baby_scores_in_a_teenager()
		{
			Assert.Equal(0, HospitalEarlyWarningRules.PewsHeart(140, 0));
			Assert.Equal(4, HospitalEarlyWarningRules.PewsHeart(140, 4));
		}

		[Fact]
		public void Pews_items_and_total()
		{
			Assert.Equal(new[] { 0, 1, 2, 4 }, new[] { "Normal", "Mild", "Moderate", "Severe" }.Select(HospitalEarlyWarningRules.PewsEffort));
			Assert.Equal(new[] { 0, 2, 4 }, new[] { "None", "Low", "High" }.Select(x => HospitalEarlyWarningRules.PewsOxygen(x)));
			Assert.Equal(new[] { 0, 1, 1, 2 }, new[] { 95, 94, 91, 90 }.Select(x => HospitalEarlyWarningRules.PewsSat(x)));
			Assert.Equal(4, HospitalEarlyWarningRules.PewsRefill(true));

			var well = Child();
			Assert.Equal(0, HospitalEarlyWarningRules.Pews(well, 4));
			var ill = Child(); ill.HeartRate = 125; ill.CapRefillSlow = true; ill.RespRate = 18; ill.RespEffort = "Mild"; ill.SpO2 = 92; ill.OxygenFlow = "Low";
			Assert.Equal(2 + 0 + 4 + 1 + 1 + 1 + 2, HospitalEarlyWarningRules.Pews(ill, 4));
			// owner 2026-12-30: the hospital's own points for refill, saturation and oxygen replace the published ones, nothing else
			Assert.Equal(HospitalEarlyWarningRules.Pews(ill, 4), HospitalEarlyWarningRules.Pews(ill, 4, HospitalPewsPoints.Published));
			Assert.Equal(0, HospitalEarlyWarningRules.Pews(well, 4, new HospitalPewsPoints(3, 3, 3, 3, 3)));
		}

		[Fact]
		public void An_incomplete_pews_set_is_not_scored()
		{
			foreach (var clear in new Action<HospitalObservationInput>[] { i => i.HeartRate = null, i => i.SystolicBp = null, i => i.CapRefillSlow = null,
				i => i.RespRate = null, i => i.RespEffort = null, i => i.SpO2 = null, i => i.OxygenFlow = null, i => i.OxygenFlow = "Lots" })
			{
				var c = Child(); clear(c);
				Assert.Null(HospitalEarlyWarningRules.Pews(c, 4));
			}
		}

		[Theory]
		[InlineData(0, "Low")] [InlineData(3, "Low")] [InlineData(4, "Medium")] [InlineData(6, "Medium")] [InlineData(7, "High")] [InlineData(26, "High")]
		public void Pews_risk(int total, string risk) => Assert.Equal(risk, HospitalEarlyWarningRules.PewsRisk(total));

		// ---------------- MEOWS ----------------

		[Theory]
		[InlineData("t", 38.0, 0, 0)] [InlineData("t", 38.1, 1, 0)] [InlineData("t", 36.1, 0, 0)] [InlineData("t", 36.0, 0, 1)] [InlineData("t", 35.0, 0, 1)] [InlineData("t", 34.9, 1, 0)]
		[InlineData("s", 149, 0, 0)] [InlineData("s", 150, 0, 1)] [InlineData("s", 160, 0, 1)] [InlineData("s", 161, 1, 0)] [InlineData("s", 101, 0, 0)] [InlineData("s", 100, 0, 1)] [InlineData("s", 90, 0, 1)] [InlineData("s", 89, 1, 0)]
		[InlineData("d", 89, 0, 0)] [InlineData("d", 90, 0, 1)] [InlineData("d", 100, 0, 1)] [InlineData("d", 101, 1, 0)]
		[InlineData("h", 99, 0, 0)] [InlineData("h", 100, 0, 1)] [InlineData("h", 120, 0, 1)] [InlineData("h", 121, 1, 0)] [InlineData("h", 51, 0, 0)] [InlineData("h", 50, 0, 1)] [InlineData("h", 40, 0, 1)] [InlineData("h", 39, 1, 0)]
		[InlineData("r", 20, 0, 0)] [InlineData("r", 21, 0, 1)] [InlineData("r", 30, 0, 1)] [InlineData("r", 31, 1, 0)] [InlineData("r", 10, 0, 0)] [InlineData("r", 9, 1, 0)]
		[InlineData("o", 95, 0, 0)] [InlineData("o", 94, 1, 0)]
		public void Meows_zone_edges(string what, double v, int red, int yellow)
		{
			var i = Mother();
			switch (what)
			{
				case "t": i.TempC = (decimal)v; break;
				case "s": i.SystolicBp = (int)v; break;
				case "d": i.DiastolicBp = (int)v; break;
				case "h": i.HeartRate = (int)v; break;
				case "r": i.RespRate = (int)v; break;
				case "o": i.SpO2 = (int)v; break;
			}
			Assert.Equal((red, yellow), HospitalEarlyWarningRules.Meows(i));
		}

		[Theory]
		[InlineData("A", 0, 0)] [InlineData("C", 0, 1)] [InlineData("V", 0, 1)] [InlineData("P", 1, 0)] [InlineData("U", 1, 0)]
		public void Meows_consciousness(string avpu, int red, int yellow)
		{
			var i = Mother(); i.Consciousness = avpu;
			Assert.Equal((red, yellow), HospitalEarlyWarningRules.Meows(i));
		}

		[Fact]
		public void Meows_triggers_on_one_red_or_two_yellows_and_needs_all_seven()
		{
			Assert.Equal("Low", HospitalEarlyWarningRules.MeowsRisk(0, 0));
			Assert.Equal("Low", HospitalEarlyWarningRules.MeowsRisk(0, 1));
			Assert.Equal("High", HospitalEarlyWarningRules.MeowsRisk(0, 2));
			Assert.Equal("High", HospitalEarlyWarningRules.MeowsRisk(1, 0));
			var i = Mother(); i.HeartRate = 105; i.RespRate = 22;
			Assert.Equal((0, 2), HospitalEarlyWarningRules.Meows(i));
			var gap = Mother(); gap.DiastolicBp = null;
			Assert.Null(HospitalEarlyWarningRules.Meows(gap));
		}

		// ---------------- what follows ----------------

		[Fact]
		public void A_trigger_calls_the_doctor_and_the_next_set_within_the_hour()
		{
			Assert.False(HospitalEarlyWarningRules.Escalates(HospitalEwsScale.Pews, "Low"));
			Assert.True(HospitalEarlyWarningRules.Escalates(HospitalEwsScale.Pews, "Medium"));
			Assert.True(HospitalEarlyWarningRules.Escalates(HospitalEwsScale.Pews, "High"));
			Assert.False(HospitalEarlyWarningRules.Escalates(HospitalEwsScale.Meows, "Low"));
			Assert.True(HospitalEarlyWarningRules.Escalates(HospitalEwsScale.Meows, "High"));
			Assert.Equal(HospitalNews2Rules.Escalates("Medium"), HospitalEarlyWarningRules.Escalates(HospitalEwsScale.News2, "Medium"));   // NEWS2 keeps its own rule
			Assert.Equal(1, HospitalEarlyWarningRules.HoursToNext(HospitalEwsScale.Pews, "Medium"));
			Assert.Equal(4, HospitalEarlyWarningRules.HoursToNext(HospitalEwsScale.Meows, "Low"));
		}

		[Fact]
		public void The_task_reads_in_the_readers_language()
		{
			string L(string k) => k switch { "pewstask:High" => "PEWS {0} — emergency", "meowstask" => "MEOWS {0} red {1} yellow", _ => k };
			Assert.Equal("PEWS 8 — emergency", HospitalNews2Text.TaskText("PEWS|High|8", L));
			Assert.Equal("MEOWS 1 red 2 yellow", HospitalNews2Text.TaskText("MEOWS|High|1-2", L));
			Assert.Equal("MEOWS|High|x", HospitalNews2Text.TaskText("MEOWS|High|x", L));   // not a code: shown as written
			Assert.Equal("PEWS|Bad|8", HospitalNews2Text.TaskText("PEWS|Bad|8", L));
		}

		[Fact]
		public void The_slice_checks_every_code_and_adds_only_nullable_columns()
		{
			var s = HospitalSliceParity.Slice("hospital_early_warning_scales.sql");
			foreach (var x in new[] { HospitalEwsScale.News2, HospitalEwsScale.Pews, HospitalEwsScale.Meows }.Concat(HospitalRespEffort.All).Concat(HospitalOxygenFlow.All))
				Assert.Contains("''" + x + "''", s);
			var adds = System.Text.RegularExpressions.Regex.Matches(s, @"ALTER TABLE dbo\.HospitalObservations ADD (\w+) [^;]+;").Select(m => m.Value).ToList();
			Assert.Equal(6, adds.Count);
			Assert.All(adds, a => Assert.EndsWith(" NULL;", a));
			Assert.All(adds, a => Assert.DoesNotContain("NOT NULL", a));
			Assert.Contains("OBJECT_ID('dbo.HospitalObservations','U') IS NULL", s);
		}

		private static HospitalObservationInput Child() => new()
		{ HeartRate = 80, SystolicBp = 115, CapRefillSlow = false, RespRate = 14, RespEffort = "Normal", SpO2 = 98, OxygenFlow = "None" };

		private static HospitalObservationInput Mother() => new()
		{ TempC = 37.0m, SystolicBp = 120, DiastolicBp = 80, HeartRate = 75, RespRate = 16, SpO2 = 97, Consciousness = "A" };
	}
}
