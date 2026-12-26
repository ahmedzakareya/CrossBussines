using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-182 (p129, Primary 2026-12-26) — a remote exam nobody is in ends by itself. The one close rule (CloseReason) and
	// the two closers that share it, the activity stamp, the idle limit's range, the sweep's registration (Stage1DiWiringTests
	// never runs, so the line is pinned here), the slice, and the fact that a session carries no charge. DATABASE-FREE.
	public sealed class HospitalConsultIdleTests
	{
		private static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
		private static HospitalConsultGrant LiveGrant() => new() { ID = 7, ConsultantId = 3, PatientId = 9, ValidFrom = Now.AddDays(-1), ValidTo = Now.AddDays(1) };
		private static HospitalConsultSession Live(int minutesSinceActivity) =>
			new() { ID = 11, GrantId = 7, Status = HospitalConsultSessionStatus.Live, StartedAt = Now.AddDays(-2), LastActivityAt = Now.AddMinutes(-minutesSinceActivity) };   // started long before any activity tested here

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "Program.cs"))) return d.FullName;
			throw new InvalidOperationException("the source tree is not above the test binaries");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
		private static string Body(string src, string signature, string next)
		{
			int a = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(a >= 0, signature + " is gone");
			int b = src.IndexOf(next, a + signature.Length, StringComparison.Ordinal);
			Assert.True(b > a, next + " no longer follows " + signature);
			return src[a..b];
		}

		[Fact]
		public void One_rule_ends_a_live_exam_when_access_ends_or_nobody_was_in_it_for_the_limit()
		{
			Assert.Null(HospitalConsultSessionRules.CloseReason(Live(59), LiveGrant(), Now, 60));
			Assert.Equal(HospitalConsultSessionEnd.Idle, HospitalConsultSessionRules.CloseReason(Live(60), LiveGrant(), Now, 60));
			Assert.Equal(HospitalConsultSessionEnd.Idle, HospitalConsultSessionRules.CloseReason(Live(10), LiveGrant(), Now, 10));
			Assert.Null(HospitalConsultSessionRules.CloseReason(Live(10), LiveGrant(), Now, 11));
			// the grant ending is the stronger reason, idle or not
			var g = LiveGrant(); g.RevokedAt = Now.AddMinutes(-1); g.RevokedByEmployeeId = 5;
			Assert.Equal(HospitalConsultSessionEnd.Access, HospitalConsultSessionRules.CloseReason(Live(0), g, Now, 60));
			Assert.Equal(HospitalConsultSessionEnd.Access, HospitalConsultSessionRules.CloseReason(Live(500), g, Now, 60));
			// an ended session is never closed again
			var ended = Live(500); ended.Status = HospitalConsultSessionStatus.Ended; ended.EndedAt = Now.AddMinutes(-1); ended.EndReason = HospitalConsultSessionEnd.Doctor;
			Assert.Null(HospitalConsultSessionRules.CloseReason(ended, LiveGrant(), Now, 60));
			// a limit saved out of range is held to it: never under five minutes, never over a day
			Assert.Null(HospitalConsultSessionRules.CloseReason(Live(4), LiveGrant(), Now, 1));
			Assert.Equal(HospitalConsultSessionEnd.Idle, HospitalConsultSessionRules.CloseReason(Live(5), LiveGrant(), Now, 1));
			Assert.Equal(HospitalConsultSessionEnd.Idle, HospitalConsultSessionRules.CloseReason(Live(1440), LiveGrant(), Now, 99999));
			Assert.Equal((5, 60, 1440), (HospitalConsultSessionIdle.MinMinutes, HospitalConsultSessionIdle.DefaultMinutes, HospitalConsultSessionIdle.MaxMinutes));
		}

		[Fact]
		public void A_session_from_before_the_slice_counts_from_the_joining_or_the_start()
		{
			var s = new HospitalConsultSession { Status = HospitalConsultSessionStatus.Live, StartedAt = Now.AddMinutes(-90) };
			Assert.Equal(Now.AddMinutes(-90), HospitalConsultSessionRules.LastSeen(s));
			Assert.Equal(HospitalConsultSessionEnd.Idle, HospitalConsultSessionRules.CloseReason(s, LiveGrant(), Now, 60));
			s.ConsultantJoinedAt = Now.AddMinutes(-30);
			Assert.Equal(Now.AddMinutes(-30), HospitalConsultSessionRules.LastSeen(s));
			Assert.Null(HospitalConsultSessionRules.CloseReason(s, LiveGrant(), Now, 60));
			s.LastActivityAt = Now.AddMinutes(-2);
			Assert.Equal(Now.AddMinutes(-2), HospitalConsultSessionRules.LastSeen(s));
			// the latest of the three, whichever it is
			s.LastActivityAt = Now.AddMinutes(-40);
			Assert.Equal(Now.AddMinutes(-30), HospitalConsultSessionRules.LastSeen(s));
		}

		[Fact]
		public void Activity_is_written_at_most_once_a_minute_and_the_limit_is_read_only_when_it_can_matter()
		{
			var s = Live(0); s.LastActivityAt = null;
			Assert.True(HospitalConsultSessionRules.ShouldStamp(s, Now));
			s.LastActivityAt = Now.AddSeconds(-59);
			Assert.False(HospitalConsultSessionRules.ShouldStamp(s, Now));
			s.LastActivityAt = Now.AddSeconds(-60);
			Assert.True(HospitalConsultSessionRules.ShouldStamp(s, Now));
			s.Status = HospitalConsultSessionStatus.Ended;
			Assert.False(HospitalConsultSessionRules.ShouldStamp(s, Now));
			Assert.Equal(TimeSpan.FromMinutes(1), HospitalConsultSessionIdle.StampEvery);
			Assert.False(HospitalConsultSessionRules.MayBeIdle(Live(4), Now));
			Assert.True(HospitalConsultSessionRules.MayBeIdle(Live(5), Now));
		}

		[Fact]
		public void Both_sides_are_told_the_exam_ended_for_no_activity()
		{
			var s = Live(0); s.Status = HospitalConsultSessionStatus.Ended; s.EndedAt = Now; s.EndReason = HospitalConsultSessionEnd.Idle;
			Assert.Equal(HospitalConsultSessionRules.IdleEnded, HospitalConsultSessionRules.JoinRefusal(s, LiveGrant(), Now));
			Assert.Equal(HospitalConsultSessionRules.IdleEnded, HospitalConsultSessionRules.SignalRefusal(s, LiveGrant(), HospitalConsultSessionSide.Doctor, "offer", "{}", Now));
			s.EndReason = HospitalConsultSessionEnd.Doctor;
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, HospitalConsultSessionRules.JoinRefusal(s, LiveGrant(), Now));
			Assert.Equal(HospitalConsultSessionRules.IdleEnded, HospitalConsultSessionRules.EndedMessage(false, HospitalConsultSessionEnd.Idle));
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, HospitalConsultSessionRules.EndedMessage(false, HospitalConsultSessionEnd.Access));
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, HospitalConsultSessionRules.EndedMessage(true, HospitalConsultSessionEnd.Doctor));
			// the room on either side says so (the poll answers idle), and the page's badge names the reason
			foreach (var c in new[] { "HospitalController.ConsultExam.cs", "ConsultPortalController.cs" })
				Assert.Contains("idle = ended && room.Session.EndReason == HospitalConsultSessionEnd.Idle", Src("Controllers", c));
			var js = Src("wwwroot", "js", "hospital", "hospital-consult-exam.js");
			Assert.Contains("say(idle ? W.idleEnded : W.ended, 'danger')", js);
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(js, @"finish\(d\.idle\)").Count);
			Assert.Contains("[\"idleEnded\"] = T[\"This exam ended by itself after no activity\"].Value", Src("Views", "Shared", "_HospitalExamRoom.cshtml"));
			Assert.Contains("T[\"exam-end:\" + s.EndReason]", Src("Views", "Hospital", "ConsultExam.cshtml"));
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", "HospitalResources." + lang + ".resx");
				foreach (var e in HospitalConsultSessionEnd.All) Assert.Contains("<data name=\"exam-end:" + e + "\"", resx);
				Assert.Contains("<data name=\"" + HospitalConsultSessionRules.IdleEnded + "\"", resx);
			}
			Assert.Contains("<data name=\"exam-end:idle\" xml:space=\"preserve\"><value>انتهى: لا نشاط</value></data>", Src("Resources", "HospitalResources.ar.resx"));
			Assert.Contains("<data name=\"exam-end:idle\" xml:space=\"preserve\"><value>Ended: no activity</value></data>", Src("Resources", "HospitalResources.en.resx"));
		}

		[Fact]
		public void The_next_poll_applies_the_whole_rule_the_sweep_only_its_idle_half_and_every_door_into_the_room_is_activity()
		{
			var svc = Src("BL", "Hospital", "HospitalConsultSessionService.cs");
			var settle = Body(svc, "private async Task<bool> SettleAsync(", "public async Task<int> CloseStaleAsync(");
			var sweep = Body(svc, "public async Task<int> CloseStaleAsync(", "public async Task<HospitalResult> SignalAsync(");
			// the next poll or message: the whole rule (the grant's end first, then idle)
			Assert.Contains("HospitalConsultSessionRules.CloseReason(", settle);
			Assert.Contains("StampAsync(", settle);
			// the sweep (Primary 2026-12-26): one company or nothing, the idle half only, and it writes 'idle' and no other reason
			Assert.True(sweep.IndexOf("if (companyId <= 0) return 0;", StringComparison.Ordinal) is >= 0 and var guard
				&& guard < sweep.IndexOf("Sessions(companyId)", StringComparison.Ordinal), "no company, no read");
			Assert.Contains("HospitalConsultSessionRules.IsIdle(s, nowUtc, idle)) n += await CloseAsync(s, HospitalConsultSessionEnd.Idle, nowUtc, ct);", sweep);
			Assert.DoesNotContain("CloseReason(", sweep);
			Assert.DoesNotContain("HospitalConsultSessionEnd.Access", sweep);
			Assert.DoesNotContain("HospitalConsultSessionEnd.Doctor", sweep);
			Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(sweep, @"CloseAsync\(").Count);
			foreach (var closer in new[] { settle, sweep })
			{
				Assert.Contains("CloseAsync(", closer);
				Assert.DoesNotContain("ShouldClose(", closer);
				// no charge or billing effect: the fee sits on the grant, never on a session
				foreach (var money in new[] { "Fee", "Bill", "Charge", "Price", "Invoice" }) Assert.DoesNotContain(money, closer);
			}
			// no query filter is ever bypassed on this path
			Assert.DoesNotContain("IgnoreQueryFilters", svc);
			Assert.DoesNotContain("IgnoreQueryFilters", Src("BL", "Hospital", "HospitalConsultIdleSweep.cs"));
			// an idle close holds only while nobody stamped the session since it was read
			var close = Body(svc, "private Task<int> CloseAsync(", "private async Task<bool> SettleAsync(");
			Assert.Contains("if (reason == HospitalConsultSessionEnd.Idle)", close);
			Assert.Contains("q.Where(x => x.LastActivityAt == at) : q.Where(x => x.LastActivityAt == null)", close);
			Assert.Contains("x.Status == HospitalConsultSessionStatus.Live", close);
			// poll and message both settle first; start (new or again) and the consultant's joining stamp
			Assert.Contains("bool ended = await SettleAsync(room, nowUtc, ct);", Body(svc, "public async Task<(bool Ended, IReadOnlyList<HospitalConsultSessionSignal> Signals)> PollAsync(", "public async Task<HospitalResult> EndAsync("));
			Assert.Contains("if (await SettleAsync(room, nowUtc, ct))", Body(svc, "public async Task<HospitalResult> SignalAsync(", "public async Task<(bool Ended"));
			var start = Body(svc, "public async Task<HospitalResult> StartAsync(", "public async Task<HospitalExamRoom?> RoomAsync(");
			Assert.Contains("LastActivityAt = nowUtc", start);
			Assert.Contains("await StampAsync(co, open, nowUtc, ct);", start);
			Assert.Contains("await StampAsync(companyId, sessionId, nowUtc, ct);", Body(svc, "public async Task MarkConsultantJoinedAsync(", "private Task<int> StampAsync("));
			// the session itself holds no money
			Assert.DoesNotContain(typeof(HospitalConsultSession).GetProperties(), p => p.Name.Contains("Fee") || p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?));
		}

		[Fact]
		public void The_sweep_runs_every_five_minutes_per_company_as_one_gated_worker_and_is_registered()
		{
			Assert.Contains("builder.Services.AddHostedService<CrossBuy.BL.Hospital.HospitalConsultIdleSweep>();", Src("Program.cs"));
			var w = Src("BL", "Hospital", "HospitalConsultIdleSweep.cs");
			Assert.Contains("public sealed class HospitalConsultIdleSweep : BackgroundService", w);
			Assert.Contains("public HospitalConsultIdleSweep(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalConsultIdleSweep> log)", w);
			Assert.Contains("if (_certification.BackgroundWritersSuppressed)", w);
			Assert.Contains("_gate.WaitUntilAllowedAsync(nameof(HospitalConsultIdleSweep), stop)", w);
			Assert.Contains("_gate.IsStillAllowedAsync(nameof(HospitalConsultIdleSweep), stop)", w);
			Assert.Contains("new PeriodicTimer(HospitalConsultSessionIdle.SweepEvery)", w);
			Assert.Contains("WorkerCompanyRunner.ForEachCompanyAsync(", w);
			// a scope per company, bound to it BEFORE the service is made from it; the root scope only lists the companies
			int bind = w.IndexOf("using var scope = WorkerScope.ForCompany(_scopes, companyId);", StringComparison.Ordinal);
			int use = w.IndexOf(".CloseStaleAsync(companyId, DateTime.UtcNow, stop)", StringComparison.Ordinal);
			Assert.True(bind > 0 && use > bind);
			Assert.Contains("ActivatorUtilities.CreateInstance<HospitalConsultSessionService>(scope.ServiceProvider)", w);
			Assert.Single(System.Text.RegularExpressions.Regex.Matches(w, @"_scopes\.CreateScope\(\)"));
			Assert.Contains("root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>()", w);
			Assert.DoesNotContain("CrossDbContext", w);
			foreach (var money in new[] { "Fee", "Bill", "Charge", "Price", "Invoice" }) Assert.DoesNotContain(money, w);
			Assert.Equal(TimeSpan.FromMinutes(5), HospitalConsultSessionIdle.SweepEvery);
			// a singleton holds no scoped service: its constructor takes none
			var ctor = typeof(HospitalConsultIdleSweep).GetConstructors().Single();
			Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == typeof(CrossBuy.Models.Context.CrossDbContext) || p.ParameterType == typeof(HospitalConsultSessionService));
		}

		[Fact]
		public void The_idle_limit_is_a_setting_from_5_to_1440_minutes_saved_with_a_reason()
		{
			Assert.Equal("IdleMinutes", HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { MaxDays = 14, IdleMinutes = 4 })!.Field);
			Assert.Equal("IdleMinutes", HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { MaxDays = 14, IdleMinutes = 1441 })!.Field);
			Assert.Null(HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { MaxDays = 14, IdleMinutes = 5 }));
			Assert.Null(HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { MaxDays = 14, IdleMinutes = 1440 }));
			Assert.Equal(60, new HospitalConsultSettingsInput().IdleMinutes);
			Assert.Equal(60, new HospitalConsultSetting().IdleMinutes);
			var svc = Src("BL", "Hospital", "HospitalExternalConsultService.cs");
			Assert.Contains("new(\"ConsultIdleMinutes\", (row?.IdleMinutes ?? HospitalConsultSessionIdle.DefaultMinutes).ToString(inv), i.IdleMinutes.ToString(inv))", svc);
			Assert.Contains("row.IdleMinutes = i.IdleMinutes;", svc);
			var view = Src("Views", "Hospital", "ExternalConsult.cshtml");
			Assert.Contains("data-n=\"idleMinutes\"", view);
			Assert.Contains("data-err=\"IdleMinutes\"", view);
			Assert.Contains("idleMinutes: +v(f, 'idleMinutes') || 0", view);
		}

		[Fact]
		public void The_slice_adds_the_stamp_and_the_limit_and_widens_the_reason()
		{
			var s = HospitalSliceParity.Slice("hospital_consult_idle_close.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalConsultSessions ADD LastActivityAt datetime2 NULL;", s);
			Assert.Contains("CHECK (EndReason IS NULL OR EndReason IN (N''doctor'', N''access'', N''idle''))", s);
			Assert.Contains("ALTER TABLE dbo.HospitalConsultSettings ADD IdleMinutes int NOT NULL CONSTRAINT DF_HospitalConsultSettings_IdleMinutes DEFAULT 60", s);
			Assert.Contains("CHECK (IdleMinutes BETWEEN 5 AND 1440)", s);
			Assert.Contains("THROW 53701,", s);
			Assert.Contains("THROW 53702,", s);
			foreach (var e in HospitalConsultSessionEnd.All) Assert.Contains("N''" + e + "''", s);
			Assert.True(s.IndexOf("THROW 53701", StringComparison.Ordinal) < s.IndexOf("ALTER TABLE", StringComparison.Ordinal), "the guard runs before any change");
			Assert.DoesNotContain("UPDATE ", s);
			Assert.DoesNotContain("INSERT ", s);
		}
	}
}
