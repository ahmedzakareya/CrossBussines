using System.Reflection;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-136 — snapshots of the remote exam: a still of a device's screen or video, kept on the patient's record. Who may
	// ask, what may be kept, the tag that finds a session's snapshots, the slice, and the room's capture. DATABASE-FREE.
	public sealed class HospitalExamSnapshotTests
	{
		private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
		private static HospitalConsultGrant LiveGrant() => new() { ID = 7, ConsultantId = 3, PatientId = 9, ValidFrom = Now.AddDays(-1), ValidTo = Now.AddDays(1) };
		private static HospitalConsultSession LiveSession() => new() { ID = 11, GrantId = 7, Status = HospitalConsultSessionStatus.Live, StartedAt = Now.AddMinutes(-5) };

		private static string Find(params string[] parts)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
			{
				var f = Path.Combine(new[] { d.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}

		[Fact]
		public void Only_the_consultant_asks_and_only_for_a_devices_picture()
		{
			string? R(string side, string? payload) => HospitalConsultSessionRules.SignalRefusal(LiveSession(), LiveGrant(), side, HospitalConsultSessionSignalKind.Snap, payload, Now);
			const string D = HospitalConsultSessionSide.Doctor, C = HospitalConsultSessionSide.Consultant;
			Assert.Null(R(C, "{\"source\":\"screen\"}"));
			Assert.Null(R(C, "{\"source\":\"device\"}"));
			Assert.Equal("not_found", R(C, "{\"source\":\"camera\"}"));   // the room camera shows the patient: a photo needs its own consent
			Assert.Equal("not_found", R(C, "{\"source\":\"steth\"}"));
			Assert.Equal("not_found", R(C, "{\"source\":7}"));
			Assert.Equal("not_found", R(C, "[\"device\"]"));
			Assert.Equal("not_found", R(C, "not json"));
			Assert.Equal("not_found", R(C, null));
			Assert.Equal("not_found", R(D, "{\"source\":\"device\"}"));   // the hospital side takes its own, it does not ask
			var ended = LiveSession(); ended.Status = HospitalConsultSessionStatus.Ended;
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, HospitalConsultSessionRules.SignalRefusal(ended, LiveGrant(), C, "snap", "{\"source\":\"device\"}", Now));
			Assert.Contains("snap", HospitalConsultSessionSignalKind.All);
		}

		[Fact]
		public void A_snapshot_is_kept_only_while_the_exam_is_live_and_only_of_a_device()
		{
			string? R(string? source, long length = 1000, int kept = 0, HospitalConsultSession? s = null, HospitalConsultGrant? g = null) =>
				HospitalExamSnapshotRules.TakeRefusal(s ?? LiveSession(), g ?? LiveGrant(), source, length, kept, Now);
			Assert.Null(R("screen"));
			Assert.Null(R("device"));
			Assert.Equal(HospitalExamSnapshotRules.NotADevice, R("camera"));
			Assert.Equal(HospitalExamSnapshotRules.NotADevice, R(null));
			Assert.Equal(HospitalExamSnapshotRules.BadImage, R("device", 0));
			Assert.Equal(HospitalExamSnapshotRules.BadImage, R("device", HospitalExamSnapshotRules.MaxBytes + 1));
			Assert.Null(R("device", HospitalExamSnapshotRules.MaxBytes));
			Assert.Equal(HospitalExamSnapshotRules.TooMany, R("device", kept: HospitalExamSnapshotRules.MaxPerSession));
			var g = LiveGrant(); g.RevokedAt = Now; g.RevokedByEmployeeId = 5;
			Assert.Equal(HospitalConsultSessionRules.AccessEnded, R("device", g: g));
			var s = LiveSession(); s.Status = HospitalConsultSessionStatus.Ended;
			Assert.Equal(HospitalConsultSessionRules.SessionEnded, R("device", s: s));
		}

		[Fact]
		public void The_tag_finds_one_sessions_snapshots_and_its_source()
		{
			var m = HospitalExamSnapshotRules.Metadata(11, "device");
			Assert.Equal("{\"hospital\":\"exam-snapshot\",\"session\":11,\"source\":\"device\"}", m);
			System.Text.Json.JsonDocument.Parse(m).Dispose();   // the platform takes a JSON object
			Assert.StartsWith(HospitalExamSnapshotRules.SessionPrefix(11), m);
			Assert.False(m.StartsWith(HospitalExamSnapshotRules.SessionPrefix(1), StringComparison.Ordinal));   // session 1 never reads session 11's
			Assert.Equal("device", HospitalExamSnapshotRules.SourceOf(m));
			Assert.Equal("screen", HospitalExamSnapshotRules.SourceOf(HospitalExamSnapshotRules.Metadata(3, "screen")));
			Assert.Null(HospitalExamSnapshotRules.SourceOf("{\"hospital\":\"desk-scan\",\"kind\":\"other\"}"));
			Assert.Equal("exam-11-device-20261223-100000.png", HospitalExamSnapshotRules.FileName(11, "device", Now, ".png"));
		}

		[Fact]
		public void The_slice_widens_the_kind_check_under_its_own_name()
		{
			var sql = Find("CrossBuy", "deploy", "sql", "hospital_consult_exam_snapshot.sql");
			Assert.Contains("DROP CONSTRAINT CK_HospitalConsultSessionSignals_Kind", sql);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_HospitalConsultSessionSignals_Kind CHECK (Kind IN (N''hello'', N''offer'', N''answer'', N''ice'', N''tracks'', N''bye'', N''snap''))", sql);
			Assert.Contains("THROW 52795", sql);
			Assert.Contains("THROW 52796", sql);
			Assert.DoesNotContain("INSERT", sql);
			Assert.DoesNotContain("\r", sql);
			foreach (var k in HospitalConsultSessionSignalKind.All) Assert.Contains("N''" + k + "''", sql);   // the code's kinds and the check's agree
		}

		[Fact]
		public void The_hospital_takes_it_from_the_source_and_the_consultant_only_reads_it()
		{
			var take = typeof(HospitalController).GetMethod(nameof(HospitalController.ConsultExamSnapshot))!;
			Assert.NotNull(take.GetCustomAttribute<HttpPostAttribute>());
			Assert.NotNull(take.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			Assert.NotNull(take.GetCustomAttribute<RequestSizeLimitAttribute>());
			var read = typeof(ConsultPortalController).GetMethod(nameof(ConsultPortalController.ExamSnapshot))!;
			Assert.NotNull(read.GetCustomAttribute<HttpGetAttribute>());
			Assert.Null(typeof(ConsultPortalController).GetMethods().FirstOrDefault(m => m.Name.Contains("Snapshot") && m.GetCustomAttribute<HttpPostAttribute>() != null));

			var js = Find("CrossBuy", "wwwroot", "js", "hospital", "hospital-consult-exam.js");
			Assert.Contains("if (s.kind === 'snap' && H) { var src = body && body.source; if (src === 'screen' || src === 'device') snapshot(src, W.snapAsked); return; }", js);
			Assert.Contains("grab(sources[kind].stream)", js);          // the hospital's own source, at its full size
			Assert.Contains("c.width = v.videoWidth; c.height = v.videoHeight;", js);
			Assert.Contains("send('snap', { source: k })", js);         // the consultant only asks
			Assert.DoesNotContain("snapshot('camera'", js);
		}
	}
}
