using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Communication;
using Xunit;

namespace CrossBuy.Tests.Communication
{
	// =============================================================================================
	// PRESENCE AND CALL STATE IN SQL (SQL-186, gap §3 P0.3, p134) — database-free.
	//
	// The rules (PresenceRules) are pure and pinned on the moments that matter: a connection 89 s and 91 s unseen, a
	// process that said it stopped, a call side away just under and just over the grace, a group call one member still
	// holds. The snapshot (PresenceSnapshot.From) is built from plain facts, as the one query returns them, and read the
	// way the screens read it. The rest is pinned on its source: no presence or busy state kept in memory by the hubs,
	// the old warden gone, the beat ONE set-based UPDATE, a missed call claimed before it is notified, the backstop
	// logged, the snapshot ONE query, the heartbeat registered and scoped per company.
	// =============================================================================================
	public class PresenceRulesTests
	{
		private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

		// ---- the rules ------------------------------------------------------------------------------
		[Fact]
		public void A_connection_is_fresh_for_the_grace_and_no_longer()
		{
			Assert.True(PresenceRules.Fresh(Now.AddSeconds(-89), Now));
			Assert.True(PresenceRules.Fresh(Now.AddSeconds(-90), Now));
			Assert.False(PresenceRules.Fresh(Now.AddSeconds(-91), Now));
		}

		[Fact]
		public void The_beat_is_well_inside_the_grace()
		{
			// three beats can be missed before a live process is taken for dead
			Assert.True(PresenceRules.Grace >= PresenceRules.Beat * 4);
			Assert.True(PresenceRules.MemberGrace < PresenceRules.Grace);
		}

		[Fact]
		public void A_process_is_dead_when_it_stopped_or_went_silent()
		{
			Assert.False(PresenceRules.Dead(Now.AddSeconds(-30), null, Now));
			Assert.True(PresenceRules.Dead(Now.AddSeconds(-91), null, Now));
			Assert.True(PresenceRules.Dead(Now.AddSeconds(-5), Now.AddSeconds(-1), Now));   // an orderly stop counts at once
		}

		[Fact]
		public void A_dead_process_went_when_it_stopped_or_at_its_last_beat()
		{
			Assert.Equal(Now.AddSeconds(-50), PresenceRules.GoneAt(Now.AddSeconds(-50), null));
			Assert.Equal(Now.AddSeconds(-60), PresenceRules.GoneAt(Now.AddSeconds(-50), Now.AddSeconds(-60)));
			Assert.Equal(Now.AddSeconds(-40), PresenceRules.GoneAt(Now.AddSeconds(-50), Now.AddSeconds(-40)));   // it lived on to its stop
		}

		[Theory]
		[InlineData(true, false, true, true, "busy")]
		[InlineData(false, true, false, false, "busy")]   // rung: a second caller is told at once
		[InlineData(false, false, true, true, "on")]
		[InlineData(false, false, false, true, "phone")]
		[InlineData(false, false, false, false, "off")]
		public void What_a_person_shows_as(bool inCall, bool ringing, bool callsOn, bool phone, string expected)
			=> Assert.Equal(expected, PresenceRules.State(inCall, ringing, callsOn, phone));

		[Fact]
		public void A_two_person_call_ends_after_the_grace_at_the_moment_the_side_went()
		{
			Assert.Null(PresenceRules.EndAt(null, null, Now));
			Assert.Null(PresenceRules.EndAt(Now.AddSeconds(-80), null, Now));
			Assert.Equal(Now.AddSeconds(-95), PresenceRules.EndAt(Now.AddSeconds(-95), null, Now));
			Assert.Equal(Now.AddSeconds(-95), PresenceRules.EndAt(null, Now.AddSeconds(-95), Now));
			// both away: measured to the first that went
			Assert.Equal(Now.AddSeconds(-120), PresenceRules.EndAt(Now.AddSeconds(-95), Now.AddSeconds(-120), Now));
		}

		[Fact]
		public void A_group_call_ends_only_when_everyone_has_been_away_past_the_grace()
		{
			Assert.Null(PresenceRules.GroupEndAt(Array.Empty<DateTime?>(), Now));
			Assert.Null(PresenceRules.GroupEndAt(new DateTime?[] { Now.AddSeconds(-200), null }, Now));          // one is still there
			Assert.Null(PresenceRules.GroupEndAt(new DateTime?[] { Now.AddSeconds(-200), Now.AddSeconds(-30) }, Now));
			Assert.Equal(Now.AddSeconds(-95), PresenceRules.GroupEndAt(new DateTime?[] { Now.AddSeconds(-200), Now.AddSeconds(-95) }, Now));
		}

		// ---- the snapshot ---------------------------------------------------------------------------
		private static PresenceFact F(int kind, int emp, int call = 0, int other = 0, bool flag = false, bool answered = false)
			=> new() { Kind = kind, EmployeeId = emp, CallId = call, OtherId = other, Flag = flag, Answered = answered };

		[Fact]
		public void The_snapshot_reads_as_the_screens_read_it()
		{
			var s = PresenceSnapshot.From(1, Now, new[]
			{
				F(PresenceFact.ChatConn, 10), F(PresenceFact.CallsConn, 10),
				F(PresenceFact.CallsConn, 11),
				F(PresenceFact.Phone, 12),
				// 13 rings 14 (video)
				F(PresenceFact.InCall, 13, 500, 14, true, false), F(PresenceFact.RingingTwo, 14, 500, 13, true, false),
				// 15 and 16 talk
				F(PresenceFact.InCall, 15, 501, 16, false, true), F(PresenceFact.InCall, 16, 501, 15, false, true),
				// a group call 502: 17 and 18 in it, 19 rung
				F(PresenceFact.GroupIn, 17, 502, 17, false, true), F(PresenceFact.GroupIn, 18, 502, 17, false, true), F(PresenceFact.RingingGroup, 19, 502, 17, false, true),
			});
			Assert.Equal("on", s.StateOf(10));
			Assert.Equal("on", s.StateOf(11));
			Assert.Equal("phone", s.StateOf(12));
			Assert.Equal("busy", s.StateOf(13));
			Assert.Equal("busy", s.StateOf(14));
			Assert.Equal("off", s.StateOf(99));
			Assert.Contains(10, s.ChatOn);
			Assert.DoesNotContain(11, s.ChatOn);
			Assert.Equal((500, 13, true), s.Ringing[14]);
			Assert.Equal((502, 17, false), s.Ringing[19]);
			Assert.False(s.Members.ContainsKey(500));                 // a ringing call has no one in it yet
			Assert.Equal(new[] { 15, 16 }, s.Members[501].OrderBy(x => x));
			Assert.Equal(new[] { 17, 18 }, s.Members[502].OrderBy(x => x));
			Assert.Equal(5, s.InCall.Count);                          // 13 (calling), 15, 16, 17, 18
			Assert.True(s.Knows(12));
			Assert.False(s.Knows(99));
		}

		[Fact]
		public void The_first_ring_found_is_the_one_a_person_sees()
		{
			var s = PresenceSnapshot.From(1, Now, new[] { F(PresenceFact.RingingTwo, 20, 600, 21), F(PresenceFact.RingingGroup, 20, 601, 22) });
			Assert.Equal(600, s.Ringing[20].CallId);
		}

		// ---- the source -----------------------------------------------------------------------------
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "Hubs", "ChatHub.cs"))) return d.FullName;
			throw new DirectoryNotFoundException("CrossBuy/Hubs");
		}
		private static string Source(string rel) => File.ReadAllText(Path.Combine(Root(), rel));
		private static string Between(string s, string from, string to)
		{
			int a = s.IndexOf(from, StringComparison.Ordinal);
			Assert.True(a >= 0, from);
			int b = s.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.True(b > a, to);
			return s[a..b];
		}

		[Fact]
		public void The_hubs_keep_no_presence_or_busy_state_in_memory()
		{
			var hubs = Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Hubs"), "HospitalCallHub*.cs").Select(File.ReadAllText).Append(Source("CrossBuy/Hubs/ChatHub.cs")).ToList();
			foreach (var src in hubs)
			{
				foreach (var gone in new[] { "_online", "_busy", "_company", "_phones", "_phonesLoaded", "_appConns", "ProcessStartUtc", "new Timer(", "CallerAway", "CalleeAway", ".Away[", ".Away.", "RingingInGroup", "StartWarden" })
					Assert.DoesNotContain(gone, src);
			}
			Assert.False(File.Exists(Path.Combine(Root(), "CrossBuy", "Hubs", "HospitalCallHub.Warden.cs")), "the static warden is replaced by CommPresenceHeartbeat");
			var calls = Source("CrossBuy/Hubs/HospitalCallHub.cs");
			Assert.Contains("public static string Presence(int employeeId) => CommPresenceStore.State(employeeId);", calls);
			Assert.Contains("public static int BusyCount(int companyId) => CommPresenceStore.BusyCount(companyId);", calls);
			Assert.Contains("=> CommPresenceStore.RingingFor(employeeId);", calls);
			Assert.Contains("=> CommPresenceStore.MembersOf(callId, employeeId);", calls);
			var chat = Source("CrossBuy/Hubs/ChatHub.cs");
			Assert.Contains("public static bool IsOnline(int employeeId) => CommPresenceStore.ChatOnline(employeeId);", chat);
			Assert.Contains("CommPresenceStore.ConnectAsync(", chat);
			Assert.Contains("CommPresenceStore.DisconnectAsync(", chat);
		}

		[Fact]
		public void Every_connection_and_call_side_is_written_to_SQL_by_the_hub()
		{
			var calls = Source("CrossBuy/Hubs/HospitalCallHub.cs");
			var group = Source("CrossBuy/Hubs/HospitalCallHub.Group.cs");
			Assert.Contains("CommPresenceStore.ConnectAsync(_db, Context.ConnectionId, co, emp, PresenceHubs.Calls", calls);
			Assert.Contains("CommPresenceStore.DisconnectAsync(_db, Context.ConnectionId, co)", calls);
			Assert.Contains("CommPresenceStore.AwayAsync(_db, Context.ConnectionId, DateTime.UtcNow)", Between(calls, "OnDisconnectedAsync", "public async Task<object> Invite("));
			// the caller's side at the ring, the callee's at the answer, a side coming back at Resume
			Assert.Contains("CommPresenceStore.SideAsync(", Between(calls, "public async Task<object> Invite(", "public const string MissedNotificationType"));
			Assert.Contains("CommPresenceStore.SideAsync(", Between(calls, "public async Task<object> Answer(", "public async Task Decline("));
			Assert.Contains("CommPresenceStore.SideAsync(", Between(calls, "public async Task<object> Resume(", "public async Task<object> PresenceOf("));
			// a group member at the start, the join, the conversion and the resume
			Assert.True(Regex.Matches(group, @"CommPresenceStore\.MemberAsync\(").Count >= 4);
			// busy is asked of SQL, never of a map
			Assert.Contains("await BusyAsync(co, me)", Between(calls, "public async Task<object> Invite(", "public const string MissedNotificationType"));
			Assert.True(Regex.Matches(group, @"await BusyAsync\(co, me\)").Count >= 3);
			// a member away past the minute is read from SQL
			Assert.Contains("p.AwayAt < cut", Between(group, "private async Task PruneAwayAsync", "public async Task GroupPing"));
		}

		[Fact]
		public void A_screen_resuming_a_call_that_ended_is_told_so()
		{
			var resume = Between(Source("CrossBuy/Hubs/HospitalCallHub.cs"), "public async Task<object> Resume(", "public async Task<object> PresenceOf(");
			Assert.Contains("if (call.Status == HospitalCallStatus.Ringing) return new { ok = false };", resume);
			Assert.Contains("await Clients.Caller.SendAsync(\"ended\"", resume);
			var gresume = Between(Source("CrossBuy/Hubs/HospitalCallHub.Group.cs"), "public async Task<object> GroupResume(", "private HospitalCallGroupService GroupSvc");
			Assert.Contains("await Clients.Caller.SendAsync(\"ended\"", gresume);
			// a reconnecting screen hears of a call a restart closed under it
			Assert.Contains("await TellClosedAsync(co, emp);", Source("CrossBuy/Hubs/HospitalCallHub.cs"));
		}

		[Fact]
		public void The_beat_is_one_set_based_update_per_process()
		{
			var hb = Source("CrossBuy/BL/Communication/CommPresenceHeartbeat.cs");
			var tick = Between(hb, "private async Task TickAsync", "// the gated half");
			Assert.Single(Regex.Matches(tick, @"Set<PresenceConnection>\(\)"));
			Assert.Contains("Set<PresenceConnection>().Where(c => c.InstanceId == _instance.InstanceId).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSeenAt, now)", tick);
			Assert.DoesNotContain("foreach", tick);
			Assert.Contains("Set<PresenceInstance>().Where(i => i.InstanceId == _instance.InstanceId).ExecuteUpdateAsync(", tick);
		}

		[Fact]
		public void A_missed_call_is_claimed_before_it_is_notified()
		{
			var store = Source("CrossBuy/BL/Communication/CommPresenceStore.cs");
			var claim = Between(store, "public static async Task<bool> ClaimMissedAsync", "}\n");
			Assert.Contains("c.Status == HospitalCallStatus.Ringing", claim);
			Assert.Contains("== 1", claim);
			var hb = Source("CrossBuy/BL/Communication/CommPresenceHeartbeat.cs");
			var claimAll = Between(hb, "private async Task ClaimRestartAsync", "/// Both (all) people of a call");
			int c = claimAll.IndexOf("if (!await CommPresenceStore.ClaimMissedAsync(db, r.ID, atUtc, \"restart\", ct)) continue;", StringComparison.Ordinal);
			int n = claimAll.IndexOf("NotifyMissedAsync(", StringComparison.Ordinal);
			Assert.True(c > 0 && n > c, "claim first, notify after");
			Assert.Contains("WorkerScope.ForCompany(_scopes, r.CompanyId)", claimAll);
			// the one door: both the retiring of a dead process and the lost-ring check go through it
			Assert.Contains("await ClaimRestartAsync(db, ringing, goneAt, ct);", Between(hb, "private async Task RetireAsync", "private async Task CallsOfCompanyAsync"));
			Assert.Single(Regex.Matches(hb, @"ClaimMissedAsync\("));
		}

		[Fact]
		public void A_ring_is_carried_only_by_a_process_that_beats()
		{
			Assert.True(PresenceRules.CarriesRing(Now.AddSeconds(-20), null, Now));
			Assert.True(PresenceRules.CarriesRing(Now.AddSeconds(-45), null, Now));
			Assert.False(PresenceRules.CarriesRing(Now.AddSeconds(-46), null, Now));                 // two beats missed and the margin
			Assert.False(PresenceRules.CarriesRing(Now.AddSeconds(-5), Now.AddSeconds(-1), Now));   // it said it stopped
			// lost before the sweep would ring it out (ring time + 30 s, at least 60 s), and only after two beats
			Assert.True(PresenceRules.CarrierLost < TimeSpan.FromSeconds(60));
			Assert.True(PresenceRules.CarrierLost > PresenceRules.Beat * 2);
		}

		[Fact]
		public void A_ring_cut_by_a_restart_is_claimed_before_the_sweep_and_the_sweep_never_notifies()
		{
			var calls = Between(Source("CrossBuy/BL/Communication/CommPresenceHeartbeat.cs"), "private async Task CallsOfCompanyAsync", "private sealed record RingLost");
			int claim = calls.IndexOf("await ClaimRestartAsync(db, lostRings, now, stop);", StringComparison.Ordinal);
			int sweep = calls.IndexOf("await svc.SweepAsync(companyId, now, stop);", StringComparison.Ordinal);
			Assert.True(claim > 0 && sweep > claim, "the claim runs before the sweep");
			Assert.Contains("i.StoppedAt == null && i.LastBeatAt >= carrierCut", calls);
			Assert.Contains("!carried.Contains(c.CallerConnectionId)", calls);
			Assert.Contains("c.Status == HospitalCallStatus.Ringing", calls);
			// the sweep takes only rows still Ringing (a claimed row is Missed already) and sends no notice
			var sweepSrc = Between(Source("CrossBuy/BL/Hospital/HospitalCallService.cs"), "public async Task<(int RungOut, int Backstop)> SweepAsync", "// WHAT THE SCREENS READ");
			Assert.Contains("c.Status == HospitalCallStatus.Ringing && c.StartedAt < cutoff", sweepSrc);
			Assert.DoesNotContain("Notify", sweepSrc);
		}

		[Fact]
		public void The_chat_clients_never_stop_reconnecting()
		{
			foreach (var f in new[] { "CrossBuy/wwwroot/js/comm/comm.js", "CrossBuy/wwwroot/js/comm/comm-everywhere.js" })
			{
				var js = Source(f);
				Assert.DoesNotContain("withAutomaticReconnect()", js);
				Assert.Contains("nextRetryDelayInMilliseconds: function (r) { return [1000, 2000, 4000, 8000, 16000][r.previousRetryCount] || 30000; }", js);
				Assert.Contains("window.addEventListener('online', again);", js);
				Assert.Contains("document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'visible') again(); });", js);
				Assert.Contains("setTimeout(again, 30000)", js);
			}
			// the page that was away rejoins its conversation and fetches what it missed, however it came back
			var comm = Source("CrossBuy/wwwroot/js/comm/comm.js");
			Assert.Contains("conn.onreconnected(back);", comm);
			Assert.Contains("conn.start().then(back)", comm);
		}

		[Fact]
		public void The_heartbeat_is_a_gated_singleton_scoped_per_company_and_logs_the_backstop()
		{
			var hb = Source("CrossBuy/BL/Communication/CommPresenceHeartbeat.cs");
			Assert.Contains("_certification.BackgroundWritersSuppressed", hb);
			Assert.Contains("await _gate.IsStillAllowedAsync(nameof(CommPresenceHeartbeat), stop)", hb);
			Assert.Contains("WorkerCompanyRunner.ForEachCompanyAsync(", hb);
			Assert.Contains("using var scope = WorkerScope.ForCompany(_scopes, companyId);", Between(hb, "private async Task CallsOfCompanyAsync", "private async Task TellEndedAsync"));
			Assert.Contains("using var scope = WorkerScope.ForCompany(_scopes, companyId);", Between(hb, "private async Task RefreshAsync", "private static string Trim"));
			Assert.Contains("_log.LogWarning(\"Calls: the four-hour backstop ended", hb);
			Assert.DoesNotContain("CrossDbContext db,", Between(hb, "public CommPresenceHeartbeat(", "{ _scopes"));   // no scoped service held by a singleton
			Assert.Contains("public async Task<(int RungOut, int Backstop)> SweepAsync(", Source("CrossBuy/BL/Hospital/HospitalCallService.cs"));
			Assert.Contains("AddHostedService<CrossBuy.BL.Communication.CommPresenceHeartbeat>()", Source("CrossBuy/Program.cs"));
			var stage1 = Source("CrossBuy.Tests/Stage1DiWiringTests.cs");
			Assert.Contains("AddHostedService<CrossBuy.BL.Communication.CommPresenceHeartbeat>()", stage1);
			Assert.Contains("AddHostedService<CrossBuy.BL.Hospital.HospitalConsultIdleSweep>()", stage1);
			Assert.Contains("Assert.Equal(22, first.Length);", stage1);
		}

		[Fact]
		public void The_snapshot_is_one_query()
		{
			var build = Between(Source("CrossBuy/BL/Communication/CommPresenceStore.cs"), "public static async Task<PresenceSnapshot> BuildAsync", "// ---- connection rows");
			Assert.Single(Regex.Matches(build, @"ToListAsync\("));
			Assert.Single(Regex.Matches(build, @"await "));
			Assert.True(Regex.Matches(build, @"\.Concat\(").Count >= 4);
		}

		[Fact]
		public void The_slice_is_registered_and_reads_back()
		{
			var slice = Source("CrossBuy/deploy/sql/presence_and_call_state.sql");
			foreach (var t in new[] { "THROW 53861", "THROW 53862", "THROW 53863", "CK_PresenceConnections_Hub", "IX_PresenceConnections_Person", "IX_PresenceConnections_Instance", "BEGIN TRANSACTION", "COMMIT TRANSACTION" })
				Assert.Contains(t, slice);
			Assert.Contains("\"slice\": \"presence_and_call_state.sql\"", Source("governance/registry/sql-slices.json"));
			var ctx = Source("CrossBuy/Models/Context/CrossDbContext.cs");
			Assert.Contains("Chat.ChatPresenceModel.Configure(builder);", ctx);
		}
	}
}
