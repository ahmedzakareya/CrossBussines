using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg32 — the early-warning response (no database): the rising-score rule, the answer times, the escalation steps,
	// the settings' ranges (screen, service and slice agree), the board's note on a tracked tick, and the chain the
	// device alarms now share.
	// ==========================================================================================
	public class HospitalEwsResponseTests
	{
		private static readonly DateTime T0 = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}
		private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

		private static (DateTime, string?, int?) Set(int hoursBefore, int? value, string? scale = HospitalEwsScale.News2) => (T0.AddHours(-hoursBefore), scale, value);

		private static HospitalEwsSettingsInput Good() => new() { TrendRise = 2, TrendHours = 12, MinutesHigh = 15, MinutesMedium = 30, MinutesLow = 60, MinutesTrend = 60, OnCallAfterMinutes = 15 };

		[Fact]
		public void A_steady_climb_under_the_threshold_is_a_rise()
		{
			// 1 -> 3 -> 4 in eight hours: a rise of 3 over the lowest
			Assert.Equal((1, 4), HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, new[] { Set(8, 1), Set(4, 3) }, rise: 2, hours: 12));
			// exactly the rise asked for counts (1 -> 3 with a rise of 2)
			Assert.Equal((1, 3), HospitalEwsRules.Rise(HospitalEwsScale.News2, 3, T0, new[] { Set(6, 1) }, rise: 2, hours: 12));
			// not enough of a rise
			Assert.Null(HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, new[] { Set(4, 3) }, 2, 12));
			// the low set is outside the window
			Assert.Null(HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, new[] { Set(13, 1), Set(2, 3) }, 2, 12));
			// no earlier set: nothing to rise from
			Assert.Null(HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, Array.Empty<(DateTime, string?, int?)>(), 2, 12));
			// an incomplete set has no score
			Assert.Null(HospitalEwsRules.Rise(HospitalEwsScale.News2, null, T0, new[] { Set(4, 0) }, 2, 12));
		}

		[Fact]
		public void A_change_of_scale_is_never_a_rise()
		{
			// a child turning 16 (PEWS -> NEWS2): the PEWS sets are another scale
			Assert.Null(HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, new[] { Set(4, 0, HospitalEwsScale.Pews) }, 2, 12));
			// a set kept before SQL-144 has no scale and was read on NEWS2
			Assert.Equal((1, 4), HospitalEwsRules.Rise(HospitalEwsScale.News2, 4, T0, new[] { Set(4, 1, null) }, 2, 12));
			// MEOWS is compared on its yellow triggers, not a total
			Assert.Equal(1, HospitalEwsRules.Value(HospitalEwsScale.Meows, total: null, meowsYellow: 1));
			Assert.Equal(5, HospitalEwsRules.Value(HospitalEwsScale.News2, total: 5, meowsYellow: 3));
		}

		[Fact]
		public void The_answer_time_follows_the_risk_and_the_kind()
		{
			var s = new HospitalEwsSettings { MinutesHigh = 10, MinutesMedium = 20, MinutesLow = 45, MinutesTrend = 50 };
			Assert.Equal(10, HospitalEwsRules.Minutes(s, HospitalEwsAlertKind.Threshold, HospitalNews2Risk.High));
			Assert.Equal(20, HospitalEwsRules.Minutes(s, HospitalEwsAlertKind.Threshold, HospitalNews2Risk.Medium));
			Assert.Equal(45, HospitalEwsRules.Minutes(s, HospitalEwsAlertKind.Threshold, HospitalNews2Risk.LowSingle));
			Assert.Equal(50, HospitalEwsRules.Minutes(s, HospitalEwsAlertKind.Trend, HospitalNews2Risk.Low));
		}

		[Fact]
		public void An_unanswered_alert_climbs_attending_then_on_call_and_an_answered_one_never()
		{
			var a = new HospitalEwsAlert { RaisedAt = T0, ResponseDueAt = T0.AddMinutes(15) };
			Assert.Empty(HospitalEwsRules.Due(a, T0.AddMinutes(14), 15));
			Assert.Equal(new[] { HospitalEwsRules.Attending }, HospitalEwsRules.Due(a, T0.AddMinutes(15), 15));
			Assert.Equal(new[] { HospitalEwsRules.Attending, HospitalEwsRules.OnCall }, HospitalEwsRules.Due(a, T0.AddMinutes(30), 15));
			a.EscalatedAt = T0.AddMinutes(15);
			Assert.Equal(new[] { HospitalEwsRules.OnCall }, HospitalEwsRules.Due(a, T0.AddMinutes(30), 15));
			a.AnsweredAt = T0.AddMinutes(20); a.AnswerKind = HospitalEwsAnswerKind.NurseResponse; a.AnswerNote = "oxygen started";
			Assert.Empty(HospitalEwsRules.Due(a, T0.AddHours(5), 15));
		}

		[Fact]
		public void The_settings_are_off_by_default_and_each_field_is_refused_under_itself()
		{
			var d = new HospitalEwsSettings();
			Assert.False(d.TrackResponse);
			Assert.False(d.TrendOn);
			Assert.Empty(HospitalEwsRules.Validate(Good()));
			var bad = Good(); bad.TrendRise = 0; bad.TrendHours = 49; bad.MinutesHigh = 4; bad.OnCallAfterMinutes = null;
			var errs = HospitalEwsRules.Validate(bad);
			Assert.Contains(("trendRise", HospitalEwsRules.BadRise), errs);
			Assert.Contains(("trendHours", HospitalEwsRules.BadHours), errs);
			Assert.Contains(("minutesHigh", HospitalEwsRules.BadMinutes), errs);
			Assert.Contains(("onCallAfterMinutes", HospitalEwsRules.BadMinutes), errs);
			Assert.Equal(4, errs.Count);
			var edge = Good(); edge.TrendRise = 10; edge.TrendHours = 1; edge.MinutesLow = 5; edge.MinutesTrend = 240;
			Assert.Empty(HospitalEwsRules.Validate(edge));
		}

		[Fact]
		public void A_trend_task_reads_as_a_sentence_and_counts_as_an_early_warning_task()
		{
			var title = HospitalEwsRules.TrendTitle(HospitalEwsScale.News2, 1, 4);
			Assert.Equal("TREND|NEWS2|1-4", title);
			Assert.Equal("NEWS2 1->4", HospitalNews2Text.TaskText(title, k => k == "ewstrend:NEWS2" ? "NEWS2 {0}->{1}" : k));
			Assert.True(HospitalEwsRules.IsEwsTask(title, HospitalEwsScale.News2));
			Assert.True(HospitalEwsRules.IsEwsTask("NEWS2|High|7", HospitalEwsScale.News2));
			Assert.False(HospitalEwsRules.IsEwsTask("PEWS|High|8", HospitalEwsScale.News2));
			Assert.False(HospitalEwsRules.IsEwsTask("Change the dressing", HospitalEwsScale.News2));
			Assert.Null(HospitalEwsRules.CleanNote("   "));
			Assert.Equal("seen", HospitalEwsRules.CleanNote(" seen "));
		}

		[Fact]
		public void The_device_alarms_and_the_early_warning_climb_the_same_chain_and_the_board_asks_for_the_note()
		{
			var alarms = Src("CrossBuy/BL/Hospital/HospitalDeviceAlarms.cs");
			// sg33: both sweeps ask the shared chain the same way, attending doctor or not
			Assert.Contains("HospitalEscalationChain.OnCallAsync(_db, ctx.CompanyId, adm.AttendingEmployeeId, wardTime, ct)", alarms);
			Assert.Contains("HospitalEscalationChain.Plan(attDue, ocDue, adm.AttendingEmployeeId, onCall)", alarms);
			Assert.DoesNotContain("HospitalOnCallService.OnCallAtAsync", alarms);   // one lookup, in the shared chain
			// the early-warning sweep runs on the same loop, outside the alarms' own switch
			int sw = alarms.IndexOf("if (await HospitalDeviceAlarmService.BackgroundOnAsync(", StringComparison.Ordinal);
			int ews = alarms.IndexOf("CreateInstance<HospitalEwsResponseService>(sp).MaintainAsync(", StringComparison.Ordinal);
			Assert.True(sw > 0 && ews > sw);
			Assert.DoesNotContain("BackgroundOnAsync(sp.GetRequiredService<CrossDbContext>(), companyId, stop)) return;", alarms);
			Assert.Contains("the alarm sweep failed for company {CompanyId}", alarms);   // each sweep has its own try
			Assert.Contains("the early-warning sweep failed for company {CompanyId}", alarms);
			// the tick of a tracked task carries the note, and the service refuses one without
			var board = Src("CrossBuy/Views/Hospital/Nursing.cshtml");
			Assert.Contains("@(ews ? \"data-ews=1\" : \"\")", board);
			Assert.Contains("post(root + '/Task/' + em.getAttribute('data-ews-task') + '/Done', { note: text })", board);
			var nursing = Src("CrossBuy/BL/Hospital/HospitalNursingService.cs");
			Assert.Contains("HospitalEwsResponseService.TrackedAlertAsync(_db, ctx.CompanyId, taskId, ct) is int alertId", nursing);
			Assert.Contains("return HospitalResult.Fail(HospitalEwsRules.NoteNeeded);", nursing);
			// the tick and the answer land in one transaction
			Assert.Contains("return await HospitalEwsResponseService.TickAndAnswerAsync(_db, ctx.CompanyId, taskId, alertId, said, employeeId, nowUtc, ct);", nursing);
			Assert.Contains("await using var tx = await ScopedTx.BeginOrJoinAsync(db);", Src("CrossBuy/BL/Hospital/HospitalEwsResponse.cs"));
			// every set goes through the response after it is saved
			Assert.Contains("await HospitalEwsResponseService.AfterSetAsync(_db, ctx.CompanyId, row, task, nowUtc, ct);", Src("CrossBuy/BL/Hospital/HospitalObservationService.cs"));
		}

		[Fact]
		public void The_slice_refuses_what_the_screen_refuses()
		{
			var sql = Src("CrossBuy/deploy/sql/hospital_ews_response.sql");
			Assert.Contains("TrendRise BETWEEN 1 AND 10 AND TrendHours BETWEEN 1 AND 48", sql);
			foreach (var f in new[] { "MinutesHigh", "MinutesMedium", "MinutesLow", "MinutesTrend", "OnCallAfterMinutes" })
				Assert.Contains(f + " BETWEEN 5 AND 240", sql);
			// both switches default off: no settings row and a new row both mean the hospital as before
			Assert.Contains("TrackResponse          bit NOT NULL CONSTRAINT DF_HospitalEwsSettings_Track DEFAULT (0)", sql);
			Assert.Contains("TrendOn                bit NOT NULL CONSTRAINT DF_HospitalEwsSettings_Trend DEFAULT (0)", sql);
			// an answer is whole: a kind and a note, never a time alone
			Assert.Contains("AnswerKind IS NOT NULL AND AnswerNote IS NOT NULL", sql);
			foreach (var k in HospitalEwsAnswerKind.All) Assert.Contains("N'" + k + "'", sql);
			foreach (var k in HospitalEwsAlertKind.All) Assert.Contains("N'" + k + "'", sql);
		}
	}
}
