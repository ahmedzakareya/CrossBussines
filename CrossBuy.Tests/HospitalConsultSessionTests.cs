using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-124 — remote exam sessions (owner 2026-12-22: a consultant abroad examines a Kuwait patient with our devices over
	// our own call). The rules, the slice, the doors, the relay, and the stethoscope's sound path. DATABASE-FREE.
	public sealed class HospitalConsultSessionTests
	{
		private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
		private static HospitalConsultGrant LiveGrant() => new() { ID = 7, ConsultantId = 3, PatientId = 9, ValidFrom = Now.AddDays(-1), ValidTo = Now.AddDays(1) };
		private static HospitalConsultSession LiveSession() => new() { ID = 11, GrantId = 7, Status = HospitalConsultSessionStatus.Live, StartedAt = Now.AddMinutes(-5) };

		[Fact]
		public void An_exam_starts_only_on_a_live_grant_of_an_active_consultant()
		{
			Assert.Null(HospitalConsultSessionRules.StartRefusal(LiveGrant(), true, Now));
			Assert.Equal("not_found", HospitalConsultSessionRules.StartRefusal(null, true, Now));
			Assert.Equal(HospitalConsultSessionRules.ConsultantStopped, HospitalConsultSessionRules.StartRefusal(LiveGrant(), false, Now));
			var g = LiveGrant(); g.RevokedAt = Now.AddMinutes(-1); g.RevokedByEmployeeId = 5;
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, HospitalConsultSessionRules.StartRefusal(g, true, Now));
			g = LiveGrant(); g.ValidTo = Now;   // the end is exclusive
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, HospitalConsultSessionRules.StartRefusal(g, true, Now));
			g = LiveGrant(); g.ValidFrom = Now.AddMinutes(1);
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, HospitalConsultSessionRules.StartRefusal(g, true, Now));
		}

		[Fact]
		public void A_session_closes_by_itself_when_the_access_ends_under_it()
		{
			var s = LiveSession(); var g = LiveGrant();
			Assert.Null(HospitalConsultSessionRules.JoinRefusal(s, g, Now));
			Assert.False(HospitalConsultSessionRules.ShouldClose(s, g, Now));
			g.RevokedAt = Now; g.RevokedByEmployeeId = 5;   // the doctor revoked the grant mid-exam
			Assert.True(HospitalConsultSessionRules.ShouldClose(s, g, Now));
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, HospitalConsultSessionRules.JoinRefusal(s, g, Now));
			Assert.True(HospitalConsultSessionRules.ShouldClose(LiveSession(), LiveGrant(), Now.AddDays(1)));   // the window ran out
			s.Status = HospitalConsultSessionStatus.Ended;
			Assert.False(HospitalConsultSessionRules.ShouldClose(s, g, Now));   // already closed: nothing to do
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, HospitalConsultSessionRules.JoinRefusal(s, LiveGrant(), Now));
		}

		[Fact]
		public void Only_the_hospital_offers_and_names_streams_and_nobody_sends_bye()
		{
			string? R(string side, string kind, string? payload = "{}") => HospitalConsultSessionRules.SignalRefusal(LiveSession(), LiveGrant(), side, kind, payload, Now);
			const string D = HospitalConsultSessionSide.Doctor, C = HospitalConsultSessionSide.Consultant;
			Assert.Null(R(D, "offer"));
			Assert.Null(R(D, "tracks", "{\"s1\":\"camera\",\"s2\":\"steth\"}"));
			Assert.Null(R(C, "answer"));
			Assert.Null(R(C, "ice"));
			Assert.Null(R(C, "hello", null));
			Assert.Equal("not_found", R(C, "offer"));                                   // the consultant only answers
			Assert.Equal("not_found", R(C, "tracks", "{\"s1\":\"device\"}"));            // nobody abroad names a stream the device's
			Assert.Equal("not_found", R(D, "bye", null));                                // bye is the doctor's End, never a message
			Assert.Equal("not_found", R(C, "bye", null));
			Assert.Equal("not_found", R(D, "chat"));
			Assert.Equal("The message is too long", R(D, "offer", new string('x', HospitalConsultSessionRules.MaxPayload + 1)));
			var ended = LiveSession(); ended.Status = HospitalConsultSessionStatus.Ended;
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, HospitalConsultSessionRules.SignalRefusal(ended, LiveGrant(), D, "offer", "{}", Now));
			Assert.Equal(HospitalConsultSessionSide.Consultant, HospitalConsultSessionRules.Other(D));
			Assert.Equal(HospitalConsultSessionSide.Doctor, HospitalConsultSessionRules.Other(C));
		}

		[Fact]
		public void Stream_names_are_the_known_sources_only()
		{
			Assert.Equal("steth", HospitalConsultSessionRules.TracksOf("{\"a\":\"camera\",\"b\":\"steth\"}")!["b"]);
			Assert.Empty(HospitalConsultSessionRules.TracksOf("{}")!);                         // every source stopped
			Assert.Null(HospitalConsultSessionRules.TracksOf("{\"a\":\"remote-control\"}"));
			Assert.Null(HospitalConsultSessionRules.TracksOf("[\"camera\"]"));
			Assert.Null(HospitalConsultSessionRules.TracksOf("{\"a\":1}"));
			Assert.Null(HospitalConsultSessionRules.TracksOf("not json"));
			Assert.Null(HospitalConsultSessionRules.TracksOf(null));
			Assert.Null(HospitalConsultSessionRules.TracksOf("{\"" + new string('a', 101) + "\":\"camera\"}"));
			var many = "{" + string.Join(",", Enumerable.Range(0, HospitalConsultSessionRules.MaxStreams + 1).Select(i => $"\"s{i}\":\"camera\"")) + "}";
			Assert.Null(HospitalConsultSessionRules.TracksOf(many));
			Assert.Equal("sim-steth", HospitalConsultSessionRules.TracksOf("{\"a\":\"sim-steth\"}")!["a"]);
			Assert.Equal(new[] { "camera", "screen", "device", "steth", "sim-steth" }, HospitalExamSource.All);
		}

		[Fact]
		public void The_results_read_in_one_line()
		{
			var v = new HospitalDeviceVital { HeartRate = 88, SpO2 = 97, RespRate = 16, SystolicBp = 120, DiastolicBp = 80, TempC = 37.14m };
			Assert.Equal("HR 88 · SpO2 97% · RR 16 · BP 120/80 · T 37.1 °C", HospitalConsultSessionRules.VitalsLine(v));
			Assert.Equal("SpO2 91%", HospitalConsultSessionRules.VitalsLine(new HospitalDeviceVital { SpO2 = 91 }));
			var labs = new[]
			{
				new HospitalLabResult { Name = "هيموغلوبين", NameEn = "Hb", Value = 9.14m, Decimals = 1, Unit = "g/dL", Flag = HospitalLabFlag.Low },
				new HospitalLabResult { Name = "كريات بيضاء", NameEn = "", Value = 7m, Decimals = 0, Flag = HospitalLabFlag.Normal },
			};
			Assert.Equal("Hb 9.1 g/dL (L) · كريات بيضاء 7", HospitalConsultSessionRules.LabLine(labs, english: true));   // an empty English name falls back
			Assert.Equal("هيموغلوبين 9.1 g/dL (L) · كريات بيضاء 7", HospitalConsultSessionRules.LabLine(labs, english: false));
		}

		[Fact]
		public void The_relay_password_is_given_only_with_its_secret()
		{
			Assert.Empty(HospitalCallRules.IceServers(null, null, 5, Now, TimeSpan.FromHours(4)));
			Assert.False(HospitalCallRules.HasRelay("turn:relay.example:3478", null));                 // an address without its secret is useless
			Assert.True(HospitalCallRules.HasRelay("turn:relay.example:3478", "s3cret"));
			Assert.False(HospitalCallRules.HasRelay("stun:relay.example:3478", "s3cret"));
			var servers = HospitalCallRules.IceServers("turn:relay.example:3478", "s3cret", 5, Now, TimeSpan.FromHours(4));
			Assert.Equal(2, servers.Count);   // the TURN with its password, and the same address as STUN
			var turn = servers[0];
			string user = (string)turn.GetType().GetProperty("username")!.GetValue(turn)!;
			long expiry = long.Parse(user.Split(':')[0]);
			Assert.Equal(new DateTimeOffset(Now.AddHours(4)).ToUnixTimeSeconds(), expiry);   // valid the length of an exam, not a day
			Assert.EndsWith(":5", user);
			Assert.Equal(HospitalCallRules.TurnCredential("s3cret", 5, Now, TimeSpan.FromHours(4)).Credential, (string)turn.GetType().GetProperty("credential")!.GetValue(turn)!);
			Assert.Equal(TimeSpan.FromHours(4), HospitalConsultSessionRules.RelayTtl);
		}

		[Fact]
		public void The_tables_match_their_slice()
		{
			var model = HospitalSliceParity.Model(HospitalConsultSessionModel.Configure);
			// SQL-182 adds LastActivityAt by ALTER and widens the end reason for 'idle' (HospitalConsultIdleTests reads it too)
			var s = HospitalSliceParity.Slice("hospital_consult_exam_sessions.sql") + "\n" + HospitalSliceParity.Slice("hospital_consult_idle_close.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalConsultSession), "HospitalConsultSessions");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalConsultSession), "HospitalConsultSessions");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalConsultSessionSignal), "HospitalConsultSessionSignals");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalConsultSessionSignal), "HospitalConsultSessionSignals");
			Assert.Equal(new[] { "HospitalConsultGrants", "Employee" }.OrderBy(x => x), HospitalSliceParity.CheckedPrerequisites(s).OrderBy(x => x));
			// SQL-136 widened the kind check for 'snap' (HospitalExamSnapshotTests reads that slice): every other kind is SQL-124's own
			foreach (var k in HospitalConsultSessionSignalKind.All.Where(k => k != HospitalConsultSessionSignalKind.Snap)) Assert.Contains("N'" + k + "'", s);
			foreach (var st in HospitalConsultSessionStatus.All) Assert.Contains("N'" + st + "'", s);
			foreach (var e in HospitalConsultSessionEnd.All.Where(e => e != HospitalConsultSessionEnd.Idle)) Assert.Contains("N'" + e + "'", s);
			Assert.Contains("N''idle''", s);   // SQL-182 widens it inside EXEC
			// one live session per grant: the model's filter and the slice's are the same
			var ix = model.FindEntityType(typeof(HospitalConsultSession))!.GetIndexes().Single(i => i.IsUnique);
			Assert.Equal("[Status] = N'Live'", ix.GetFilter());
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalConsultSessions_LiveGrant ON dbo.HospitalConsultSessions (CompanyId, GrantId) WHERE Status = N'Live';", s);
		}

		[Fact]
		public void The_hospital_side_is_the_treating_doctors_and_every_post_is_anti_forgery()
		{
			var exam = typeof(HospitalController).GetMethods().Where(m => m.Name.StartsWith("ConsultExam", StringComparison.Ordinal)).ToList();
			Assert.Equal(13, exam.Count);   // SQL-126 added ConsultExamSimulate; phase 4c ConsultExamWave and ConsultExamStream; SQL-136 ConsultExamSnapshot and ConsultExamSnapshotImage; the DICOM ECG ConsultExamEcg (reading only); SQL-139 ConsultExamHolter (reading only)
			foreach (var m in exam)
			{
				var perm = m.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute));
				Assert.Equal(HospitalActions.Consult, (string)perm.ConstructorArguments[0].Value!);
				if (m.GetCustomAttribute<HttpPostAttribute>() != null) Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			}
		}

		[Fact]
		public void The_consultants_side_is_on_the_portal_lane_and_not_open()
		{
			Assert.NotNull(typeof(ConsultPortalController).GetCustomAttribute<PortalAuthorizeAttribute>());
			var exam = typeof(ConsultPortalController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
				.Where(m => m.Name.StartsWith("Exam", StringComparison.Ordinal)).ToList();
			Assert.Equal(8, exam.Count);   // phase 4c added ExamWave; SQL-136 ExamSnapshot (reading only: the consultant asks, the hospital takes); the DICOM ECG ExamEcg (reading only); SQL-139 ExamHolter (reading only)
			foreach (var m in exam)
			{
				Assert.Null(m.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
				if (m.GetCustomAttribute<HttpPostAttribute>() != null) Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			}
			Assert.Null(typeof(ConsultPortalController).GetMethod("ExamEnd"));   // the consultant leaves; only the hospital ends it
		}

		[Fact]
		public void Every_token_key_reads_as_words_in_english()
		{
			// "exam:camera" and the like are keys, not words: the neutral and English values must say what they mean
			// (2026-12-22: the six exam keys first shipped with the key as their English value, and the English room read "exam:screen")
			string? dir = null;
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && dir == null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Resources"))) dir = Path.Combine(d.FullName, "CrossBuy", "Resources");
			Assert.NotNull(dir);
			foreach (var file in new[] { "HospitalResources.resx", "HospitalResources.en.resx" })
			{
				var doc = System.Xml.Linq.XDocument.Load(Path.Combine(dir!, file));
				var raw = doc.Root!.Elements("data")
					.Select(e => (Name: (string)e.Attribute("name")!, Value: (string?)e.Element("value") ?? ""))
					.Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.Name, "^[a-z][a-z0-9-]*:[A-Za-z0-9_-]+$") && x.Value == x.Name)
					.Select(x => x.Name).ToList();
				Assert.True(raw.Count == 0, file + " reads keys as words: " + string.Join(", ", raw));
			}
		}

		[Fact]
		public void The_stethoscope_opens_with_every_voice_filter_off()
		{
			string? js = null;
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && js == null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", "wwwroot", "js", "hospital", "hospital-consult-exam.js");
				if (File.Exists(f)) js = File.ReadAllText(f);
			}
			Assert.NotNull(js);
			var m = System.Text.RegularExpressions.Regex.Match(js!, @"function stethConstraints\(id\) \{ return (.+?); \}");
			Assert.True(m.Success, "stethConstraints is gone");
			foreach (var off in new[] { "echoCancellation: false", "noiseSuppression: false", "autoGainControl: false" }) Assert.Contains(off, m.Groups[1].Value);
			Assert.Contains("getUserMedia(stethConstraints(id))", js);
			Assert.Contains("contentHint = 'detail'", js);   // the device screen stays sharp
			// a page opened into a session under way skips the old messages before its hello (2026-12-22: a re-opened room
			// replayed stale offers and answers and stayed on «Connecting…»), and the call's messages never raise the wait card
			Assert.Contains("return catchUp().catch(", js);
			Assert.Contains("h['X-No-Busy'] = '1'", js);
			Assert.Contains("JSON.stringify(payload) }, true); }", js);
		}
	}
}
