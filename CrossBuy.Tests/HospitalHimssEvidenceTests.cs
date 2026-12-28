using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// The HIMSS EMRAM evidence: 95 % or more over the previous four months, for each scan kind, CPOE, the pharmacy's
	/// verification and results reviewed, month by month, for the period, and ward by ward (sg107). DATABASE-FREE: the
	/// counting rules, the report's definition, and the screen and the dataset reading one service.
	public sealed class HospitalHimssEvidenceTests
	{
		private static readonly DateTime From = new(2026, 9, 1), To = new(2027, 1, 1);
		private const string Med = HospitalBedsideScanKind.Medication;
		private const string Done = HospitalHimssOutcome.Done, Reason = HospitalHimssOutcome.WithReason, Missing = HospitalHimssOutcome.Missing;
		private const int W1 = 11, W2 = 12;
		private static readonly int[] Wards = { W1, W2 };

		private static IEnumerable<HospitalHimssAct> Acts(DateTime month, string measure, int done, int reason = 0, int missing = 0, int ward = W1) =>
			Enumerable.Repeat(new HospitalHimssAct(measure, month.AddDays(3), ward, Done), done)
				.Concat(Enumerable.Repeat(new HospitalHimssAct(measure, month.AddDays(4), ward, Reason), reason))
				.Concat(Enumerable.Repeat(new HospitalHimssAct(measure, month.AddDays(5), ward, Missing), missing));

		private static IReadOnlyList<HospitalHimssRow> Build(IEnumerable<HospitalHimssAct> acts, IEnumerable<HospitalHimssNearMiss>? near = null) =>
			HospitalHimssRules.Build(From, To, acts, near ?? Array.Empty<HospitalHimssNearMiss>(), Wards);

		private static HospitalHimssRow Hospital(IReadOnlyList<HospitalHimssRow> rows, string measure, DateTime? month) =>
			rows.Single(r => r.Measure == measure && r.WardId == null && r.Month == month);

		[Fact]
		public void Each_measured_measure_has_four_months_and_a_period_row_for_the_hospital_and_every_ward_human_milk_included()
		{
			var rows = Build(Array.Empty<HospitalHimssAct>());
			foreach (var m in HospitalHimssRules.Measures.Where(HospitalHimssRules.IsMeasured))
				foreach (var w in new int?[] { null, W1, W2, HospitalHimssRules.NotOnAWard })
					Assert.Equal(new DateTime?[] { new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1), new(2026, 12, 1), null },
						rows.Where(r => r.Measure == m && r.WardId == w).Select(r => r.Month));
			// sg115: human milk is scanned at the cot now, so it is measured like the other scan kinds
			Assert.True(HospitalHimssRules.IsMeasured(HospitalHimssRules.HumanMilk));
			Assert.Contains(HospitalHimssRules.HumanMilk, HospitalHimssRules.ScanMeasures);
			Assert.Empty(rows.Where(r => !r.Measured));
		}

		[Fact]
		public void Nothing_to_count_has_no_rate_and_does_not_meet_the_threshold()
		{
			Assert.All(Build(Array.Empty<HospitalHimssAct>()), r => { Assert.Null(r.Percent); Assert.False(r.Met); });
		}

		// sg107: the honesty fix - a dose given with no scan at all is in the denominator and lowers the rate
		[Fact]
		public void The_rate_is_done_over_every_act_so_an_act_with_no_scan_lowers_it()
		{
			var rows = Build(Acts(new DateTime(2026, 10, 1), Med, 19, reason: 0, missing: 1).Concat(Acts(new DateTime(2026, 11, 1), Med, 18, reason: 1, missing: 1)));
			var oct = Hospital(rows, Med, new DateTime(2026, 10, 1));
			Assert.Equal((20, 19, 0, 1, 95.0, true), (oct.Total, oct.Done, oct.WithReason, oct.Missing, oct.Percent!.Value, oct.Met));   // 95 % exactly meets it
			var nov = Hospital(rows, Med, new DateTime(2026, 11, 1));
			Assert.Equal((90.0, false), (nov.Percent!.Value, nov.Met));
			var all = Hospital(rows, Med, null);
			Assert.Equal((40, 37, 1, 2, 92.5), (all.Total, all.Done, all.WithReason, all.Missing, all.Percent!.Value));
		}

		[Theory]
		[InlineData(true, true, HospitalHimssOutcome.Done)]
		[InlineData(true, false, HospitalHimssOutcome.Done)]
		[InlineData(false, true, HospitalHimssOutcome.WithReason)]
		[InlineData(false, false, HospitalHimssOutcome.Missing)]
		public void A_scanned_act_is_done_when_matched_with_reason_when_overridden_and_missing_with_no_scan(bool matched, bool overridden, string expected) =>
			Assert.Equal(expected, HospitalHimssRules.Scanned(matched, overridden));

		[Fact]
		public void A_refused_scan_is_a_near_miss_never_an_act()
		{
			var near = Enumerable.Repeat(new HospitalHimssNearMiss(Med, new DateTime(2026, 10, 9), W1), 3);
			var rows = Build(Acts(new DateTime(2026, 10, 1), Med, 10), near);
			var oct = Hospital(rows, Med, new DateTime(2026, 10, 1));
			Assert.Equal((10, 3, 100.0), (oct.Total, oct.NearMisses!.Value, oct.Percent!.Value));
			Assert.Null(Hospital(rows, HospitalHimssRules.Cpoe, null).NearMisses);
		}

		// sg107: CPOE counts every order kind, and only a prescriber's own entry is done
		[Theory]
		[InlineData(true, false, HospitalHimssOutcome.Done)]
		[InlineData(true, true, HospitalHimssOutcome.WithReason)]
		[InlineData(false, true, HospitalHimssOutcome.WithReason)]
		[InlineData(false, false, HospitalHimssOutcome.Missing)]
		public void An_order_is_done_only_when_a_prescriber_entered_it_and_a_verbal_order_is_the_exception(bool byPrescriber, bool verbal, string expected) =>
			Assert.Equal(expected, HospitalHimssRules.Ordered(byPrescriber, verbal));

		[Fact]
		public void Cpoe_counts_medication_laboratory_and_radiology_orders_and_each_kind_on_its_own_row()
		{
			var dec = new DateTime(2026, 12, 1);
			var rows = Build(Acts(dec, HospitalHimssRules.CpoeMedication, 18, reason: 1, missing: 1).Concat(Acts(dec, HospitalHimssRules.CpoeLab, 10, missing: 0))
				.Concat(Acts(dec, HospitalHimssRules.CpoeRad, 0, missing: 2)));
			var all = Hospital(rows, HospitalHimssRules.Cpoe, dec);
			Assert.Equal((32, 28, 1, 3, 87.5), (all.Total, all.Done, all.WithReason, all.Missing, all.Percent!.Value));
			Assert.Equal(90.0, Hospital(rows, HospitalHimssRules.CpoeMedication, dec).Percent);
			Assert.Equal(100.0, Hospital(rows, HospitalHimssRules.CpoeLab, dec).Percent);
			Assert.Equal(0.0, Hospital(rows, HospitalHimssRules.CpoeRad, dec).Percent);
		}

		[Fact]
		public void A_delivery_is_verified_only_by_someone_else_and_before_the_dose()
		{
			var t = new DateTime(2026, 10, 1, 8, 0, 0);
			Assert.Equal(Done, HospitalHimssRules.Verified(t, 9, 4, t.AddHours(1)));
			Assert.Equal(Done, HospitalHimssRules.Verified(t, 9, 4, null));
			Assert.Equal(Missing, HospitalHimssRules.Verified(t, 4, 4, t.AddHours(1)));          // the prescriber checked their own order
			Assert.Equal(Missing, HospitalHimssRules.Verified(t, 9, 4, t.AddHours(-1)));         // verified after it was given
			Assert.Equal(Missing, HospitalHimssRules.Verified(null, null, 4, null));
		}

		[Fact]
		public void A_result_is_reviewed_or_a_critical_one_acknowledged_and_on_time_within_the_review_screens_own_limit()
		{
			var t = new DateTime(2026, 10, 1, 8, 0, 0);
			Assert.Equal((Done, true), HospitalHimssRules.Reviewed(t, t.AddHours(23), null, HospitalResultReviewRules.Critical));
			Assert.Equal((Done, false), HospitalHimssRules.Reviewed(t, t.AddHours(25), null, HospitalResultReviewRules.Critical));
			Assert.Equal((Done, true), HospitalHimssRules.Reviewed(t, null, t.AddHours(1), HospitalResultReviewRules.Critical));
			Assert.Equal((Done, true), HospitalHimssRules.Reviewed(t, t.AddDays(6), null, HospitalResultReviewRules.Normal));
			Assert.Equal(Missing, HospitalHimssRules.Reviewed(t, null, null, HospitalResultReviewRules.Abnormal).Outcome);
			var rows = Build(new[] { new HospitalHimssAct(HospitalHimssRules.Review, t, W1, Done, true), new HospitalHimssAct(HospitalHimssRules.Review, t, W1, Done, false),
				new HospitalHimssAct(HospitalHimssRules.Review, t, W1, Missing, false) });
			Assert.Equal(1, Hospital(rows, HospitalHimssRules.Review, null).OnTime);
			Assert.Null(Hospital(rows, Med, null).OnTime);
		}

		// Primary 2026-12-26: a ward's cell under five acts shows "<5" and no number, so one patient cannot be told from it
		[Fact]
		public void A_wards_cell_under_five_acts_is_suppressed_and_carries_no_number_while_the_hospital_row_keeps_it()
		{
			var rows = Build(Acts(new DateTime(2026, 10, 1), Med, 3, missing: 1, ward: W1).Concat(Acts(new DateTime(2026, 10, 1), Med, 5, ward: W2)));
			var small = rows.Single(r => r.Measure == Med && r.WardId == W1 && r.Month == null);
			Assert.True(small.Suppressed);
			Assert.Equal((0, 0, 0, 0), (small.Total, small.Done, small.WithReason, small.Missing));
			Assert.Null(small.Percent); Assert.False(small.Met);
			var five = rows.Single(r => r.Measure == Med && r.WardId == W2 && r.Month == null);
			Assert.False(five.Suppressed); Assert.Equal((5, 100.0), (five.Total, five.Percent!.Value));   // exactly five is shown
			var empty = rows.Single(r => r.Measure == Med && r.WardId == HospitalHimssRules.NotOnAWard && r.Month == null);
			Assert.False(empty.Suppressed);   // nothing at all is "no data", not a hidden patient
			var hospital = Hospital(rows, Med, null);
			Assert.False(hospital.Suppressed); Assert.Equal(9, hospital.Total);
			Assert.Equal(5, HospitalHimssRules.MinCell);
		}

		[Fact]
		public void What_falls_outside_the_period_is_not_counted()
		{
			var rows = Build(Acts(new DateTime(2026, 8, 1), Med, 5).Concat(Acts(new DateTime(2027, 1, 1), Med, 5)));
			Assert.Equal(0, Hospital(rows, Med, null).Total);
		}

		[Fact]
		public void The_default_period_is_the_four_full_months_before_this_one()
		{
			Assert.Equal((new DateTime(2026, 8, 1), new DateTime(2026, 12, 1)), HospitalHimssRules.DefaultPeriod(new DateTime(2026, 12, 26)));
			Assert.Equal((new DateTime(2025, 9, 1), new DateTime(2026, 1, 1)), HospitalHimssRules.DefaultPeriod(new DateTime(2026, 1, 1)));
			Assert.Equal(95.0, HospitalHimssRules.Target);
		}

		[Fact]
		public void The_report_opens_on_the_previous_four_months_sorts_in_the_rules_order_and_says_the_definitions_changed()
		{
			var r = HospitalManagementDatasets.All().Single(x => x.Dataset.DatasetCode == HospitalReportCodes.HimssEvidence);
			Assert.Equal(HospitalReportGroups.Clinical, r.Group);
			Assert.Equal("today-120", r.Dataset.Parameters.Single(p => p.Key == "From").DefaultValue);
			Assert.Equal("Order", r.Sort);
			Assert.False(r.Descending);
			// the fields an existing design binds keep their keys; the new ones are added
			var keys = r.Dataset.Fields.Select(f => f.Key).ToList();
			foreach (var k in new[] { "Order", "Measure", "Month", "Done", "Exceptions", "Total", "Stopped", "RatePct", "TargetPct", "MeetsTarget", "Ward", "Missing", "OnTime", "Note" })
				Assert.Contains(k, keys);
			Assert.Contains("Since this update the definitions changed", r.Dataset.DescriptionEn);   // sg107b: the change is said in plain words
			Assert.Contains("منذ هذا التحديث تغيّر التعريف", r.Dataset.DescriptionAr);
			Assert.DoesNotMatch(@"\bsg\d", r.Dataset.DescriptionEn + r.Dataset.DescriptionAr);   // no work code in what the reader sees
			Assert.Contains("\"<5\"", r.Dataset.DescriptionEn);
		}

		// ---------------- one reader for the screen and the printout ----------------

		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		[Fact]
		public void The_screen_and_the_report_read_the_same_service_and_count_with_the_same_rules()
		{
			var source = Src("BL", "Reporting", "HospitalManagementSources.cs");
			int a = source.IndexOf("class HospitalHimssEvidenceSource", StringComparison.Ordinal), b = source.IndexOf("class HospitalQualityIndicatorsSource", StringComparison.Ordinal);
			var himss = source[a..b];
			Assert.Contains("new HospitalDigitalMaturityService(Db).RowsAsync(", himss);
			Assert.DoesNotContain("Db.Set<", himss);   // no second query
			Assert.Contains("x.Suppressed ? \"<5\"", himss);
			var screen = Src("Controllers", "HospitalController.DigitalMaturity.cs");
			Assert.Contains("CreateInstance<HospitalDigitalMaturityService>(HttpContext.RequestServices).RowsAsync(", screen);
			Assert.Contains("[HospitalPerm(HospitalActions.Read)]", screen);
			Assert.DoesNotContain("HttpPost", screen);   // read-only
			// Primary 2026-12-26: one definition of scan compliance - the bedside-scanning screen reads the same service
			var scanning = Src("Controllers", "HospitalController.BedsideScans.cs");
			Assert.Contains("CreateInstance<HospitalDigitalMaturityService>(HttpContext.RequestServices)", scanning);
			Assert.DoesNotContain("ComplianceAsync", scanning);
			var scanSvc = Src("BL", "Hospital", "HospitalBedsideScanService.cs");
			Assert.DoesNotContain("ComplianceAsync", scanSvc);
			Assert.DoesNotContain("static double? Percent(", scanSvc);
			Assert.Contains("Target = HospitalHimssRules.Target", scanSvc);
			Assert.Contains("c.Suppressed ? \"<5\"", Src("Views", "Hospital", "BedsideScans.cshtml"));
			var svc = Src("BL", "Hospital", "HospitalDigitalMaturityService.cs");
			Assert.Contains("HospitalHimssRules.Build(", svc);
			Assert.DoesNotContain("HospitalPatients", svc);   // aggregates only: no patient's name or number is read
			Assert.DoesNotContain(".Mrn", svc);
		}

		[Fact]
		public void The_screen_prints_through_report_studio_shows_a_suppressed_cell_as_under_five_and_never_colour_alone()
		{
			var v = Src("Views", "Hospital", "DigitalMaturity.cshtml");
			Assert.Contains("Url.Action(\"Viewer\", \"Reports\", new { id = CrossBuy.BL.Reporting.HospitalReportCodes.HimssEvidence", v);
			Assert.DoesNotContain("window.print", v);
			Assert.Contains("r.Suppressed ? \"<5\"", v);
			Assert.Contains("@T[\"qs:\" + st]", v);   // the word beside the colour
			Assert.DoesNotContain("success", v); Assert.DoesNotContain("warning", v);   // theme only: no green, no amber
			Assert.Contains("Action = \"DigitalMaturity\", Controller = \"Hospital\"", Src("Models", "Menu", "MainMenu.cs"));
		}

		[Fact]
		public void Every_string_the_screen_and_the_report_name_is_in_the_three_languages()
		{
			var keys = new List<string> { "Digital maturity (HIMSS EMRAM)", "Whole period", "Not on a ward", "Not measured", "emram-note:Verification", "emram-note:Cpoe" };
			keys.AddRange(HospitalHimssRules.Measures.Select(m => "emram:" + m));
			keys.AddRange(HospitalHimssRules.Measures.Where(HospitalHimssRules.IsMeasured).SelectMany(m => new[] { "emram-short:" + m, "emram-missing:" + m }));
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", "HospitalResources." + l + ".resx");
				foreach (var k in keys) Assert.Contains("<data name=\"" + k + "\"", resx);
			}
		}
	}
}
