using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H81 — quality indicators, with no database: percentages and rates with no denominator are no value (never
	// zero), NPS, met / not met against a target in the right direction, patient-day overlap, the 30-day readmission rule,
	// what a target may be, the twelve indicators, and the table against its slice.
	// ==========================================================================================
	public class HospitalQualityTests
	{
		[Fact]
		public void No_denominator_means_no_value_not_zero()
		{
			Assert.Null(HospitalQualityRules.Pct(0, 0));
			Assert.Equal(25.0m, HospitalQualityRules.Pct(1, 4));
			Assert.Null(HospitalQualityRules.Per1000(3, 0));
			Assert.Equal(2.5m, HospitalQualityRules.Per1000(1, 400));
			Assert.Null(HospitalQualityRules.Nps(Array.Empty<int>()));
			// 2 promoters, 1 passive, 1 detractor of 4 → 50 − 25 = 25
			Assert.Equal(25m, HospitalQualityRules.Nps(new[] { 10, 9, 8, 3 }));
		}

		[Fact]
		public void Met_follows_the_indicator_direction_and_no_value_is_no_data()
		{
			Assert.Equal("Met", HospitalQualityRules.Status(8m, 10m, true));       // readmission 8% vs ≤ 10%
			Assert.Equal("NotMet", HospitalQualityRules.Status(12m, 10m, true));
			Assert.Equal("Met", HospitalQualityRules.Status(92m, 90m, false));     // reconciliation 92% vs ≥ 90%
			Assert.Equal("NotMet", HospitalQualityRules.Status(70m, 90m, false));
			Assert.Equal("Met", HospitalQualityRules.Status(10m, 10m, true));      // on the target counts as met
			Assert.Equal("NoData", HospitalQualityRules.Status(null, 10m, true));
		}

		[Fact]
		public void Patient_days_are_the_part_of_the_stay_inside_the_month()
		{
			var from = new DateTime(2026, 11, 1); var to = new DateTime(2026, 12, 1);
			Assert.Equal(2m, HospitalQualityRules.OverlapDays(new DateTime(2026, 10, 30), new DateTime(2026, 11, 3), from, to));
			Assert.Equal(1.5m, HospitalQualityRules.OverlapDays(new DateTime(2026, 11, 10, 0, 0, 0), new DateTime(2026, 11, 11, 12, 0, 0), from, to));
			Assert.Equal(30m, HospitalQualityRules.OverlapDays(new DateTime(2026, 10, 1), null, from, to));   // still in
			Assert.Equal(0m, HospitalQualityRules.OverlapDays(new DateTime(2026, 12, 2), null, from, to));
		}

		[Fact]
		public void A_readmission_is_a_new_stay_within_thirty_days_after_discharge()
		{
			var d = new DateTime(2026, 11, 1, 10, 0, 0);
			Assert.True(HospitalQualityRules.Readmitted(d, new[] { d.AddDays(12) }));
			Assert.True(HospitalQualityRules.Readmitted(d, new[] { d.AddDays(30) }));
			Assert.False(HospitalQualityRules.Readmitted(d, new[] { d.AddDays(31) }));
			Assert.False(HospitalQualityRules.Readmitted(d, new[] { d.AddDays(-3) }));   // the stay itself, or an earlier one
		}

		[Fact]
		public void A_target_fits_its_unit()
		{
			Assert.Null(HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.Readmission30, 8m));
			Assert.Equal("not_found", HospitalQualityRules.TargetRefusal("Happiness", 1m));
			Assert.Equal("Write the target", HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.Alos, null));
			Assert.Equal("A percentage target is between 0 and 100", HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.Occupancy, 120m));
			Assert.Equal("A satisfaction target is between 1 and 5", HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.Satisfaction, 7m));
			Assert.Equal("An NPS target is between -100 and 100", HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.Nps, 150m));
			Assert.Equal(18, HospitalQualityIndicator.All.Count);   // sg34: + six accreditation measures
			Assert.Equal(18, HospitalQualityIndicator.All.Select(i => i.Code).Distinct().Count());
		}

		[Fact]
		public void The_table_matches_its_slice_and_names_every_indicator()
		{
			var s = HospitalSliceParity.Slice("hospital_h81_quality_targets.sql");
			var m = HospitalSliceParity.Model(HospitalQualityModel.Configure);
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalQualityTarget), "HospitalQualityTargets");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalQualityTarget), "HospitalQualityTargets");
			// sg34: SQL-158 re-creates the indicator check with every code, the six accreditation measures included
			var widened = HospitalSliceParity.Slice("hospital_quality_accreditation.sql");
			foreach (var i in HospitalQualityIndicator.All) Assert.Contains("'" + i.Code + "'", widened);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_HospitalQualityTargets_Indicator", widened);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_HospitalIncidents_Kind", widened);
		}

		[Fact]
		public void The_accreditation_rules_count_exactly()
		{
			// the median: odd, even, none - a visit no doctor saw is not a zero, it is left out
			Assert.Equal(20m, HospitalQualityRules.Median(new decimal[] { 40, 10, 20 }));
			Assert.Equal(15m, HospitalQualityRules.Median(new decimal[] { 30, 10, 20, 5 }));
			Assert.Null(HospitalQualityRules.Median(Array.Empty<decimal>()));
			// an early warning answered at its due time is on time; a minute late or unanswered is not
			var due = new DateTime(2026, 12, 1, 10, 0, 0);
			Assert.True(HospitalQualityRules.AnsweredOnTime(due, due));
			Assert.False(HospitalQualityRules.AnsweredOnTime(due.AddMinutes(1), due));
			Assert.False(HospitalQualityRules.AnsweredOnTime(null, due));
			// restraint checks every 15 minutes: start → checks → end, each gap ≤ 15
			var s = new DateTime(2026, 12, 1, 8, 0, 0);
			Assert.True(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(40), 15, new[] { s.AddMinutes(15), s.AddMinutes(30) }));
			Assert.False(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(40), 15, new[] { s.AddMinutes(16), s.AddMinutes(30) }));   // the first came late
			Assert.False(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(50), 15, new[] { s.AddMinutes(15), s.AddMinutes(30) }));   // nothing in the last 20
			Assert.True(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(10), 15, Array.Empty<DateTime>()));                          // ended before the first was due
			Assert.False(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(40), 15, new[] { s.AddMinutes(-5), s.AddMinutes(15), s.AddMinutes(50) }));   // checks outside the episode do not count
			Assert.True(HospitalQualityRules.RestraintChecksOnTime(s, s.AddMinutes(30), 15, new[] { s.AddMinutes(30), s.AddMinutes(15) }));     // order does not matter
			// the minutes unit
			Assert.Null(HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.EdDoorToDoctor, 30m));
			Assert.Equal("A minutes target is between 0 and 1440", HospitalQualityRules.TargetRefusal(HospitalQualityIndicator.EdDoorToDoctor, 2000m));
		}

		[Fact]
		public void The_report_reads_up_to_twelve_months_and_never_the_future()
		{
			var today = new DateTime(2026, 12, 25);
			Assert.Equal(new[] { new DateTime(2026, 10, 1), new DateTime(2026, 11, 1), new DateTime(2026, 12, 1) },
				CrossBuy.BL.Reporting.HospitalQualityIndicatorsSource.Months(new DateTime(2026, 10, 15), new DateTime(2027, 3, 1), today));
			var two = CrossBuy.BL.Reporting.HospitalQualityIndicatorsSource.Months(new DateTime(2024, 1, 1), new DateTime(2026, 12, 26), today);
			Assert.Equal(12, two.Count); Assert.Equal(new DateTime(2026, 12, 1), two[^1]);
			Assert.Empty(CrossBuy.BL.Reporting.HospitalQualityIndicatorsSource.Months(new DateTime(2027, 1, 1), new DateTime(2027, 2, 1), today));
		}

		[Fact]
		public void Every_indicator_and_the_new_incident_kind_have_their_words()
		{
			var en = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources.resx"));
			var ar = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources.ar.resx"));
			foreach (var key in HospitalQualityIndicator.All.SelectMany(i => new[] { "qi:" + i.Code, "qd:" + i.Code, "qu:" + i.Unit }).Append("kind:" + HospitalIncidentKind.PressureInjury).Distinct())
			{
				Assert.Contains($"<data name=\"{key}\"", en);
				Assert.Contains($"<data name=\"{key}\"", ar);
			}
		}

		private static string Root()
		{
			var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root");
		}
	}
}
