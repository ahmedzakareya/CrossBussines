using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Views.Hospital
{
	/// SQL-124: what the remote exam room needs — where to send and read the set-up messages and the results, which side
	/// this is, the ICE servers (with a relay password when IT has set a relay), and the anti-forgery token.
	public sealed class HospitalExamRoomModel
	{
		public string SignalUrl { get; init; } = "";
		public string PollUrl { get; init; } = "";
		public string FeedUrl { get; init; } = "";
		public string? EndUrl { get; init; }
		public string DoneUrl { get; init; } = "";
		public string? RecordUrl { get; init; }
		public string Side { get; init; } = HospitalConsultSessionSide.Doctor;
		public IReadOnlyList<object> Ice { get; init; } = Array.Empty<object>();
		public bool Relay { get; init; }
		public string Token { get; init; } = "";
		/// SQL-126: the simulated devices switched on (monitor, lab, ecg) and where to ask one to send; the hospital side only.
		public IReadOnlyList<string> Simulators { get; init; } = Array.Empty<string>();
		public string? SimulateUrl { get; init; }
		/// Phase 4c: where to read the patient's live monitor traces; on the hospital side, where the demonstration monitor streams.
		public string? WaveUrl { get; init; }
		public string? StreamUrl { get; init; }
		/// SQL-136: the session's snapshots — the hospital side posts here to keep one; both sides open one at SnapshotUrl/{document}.
		public string? SnapshotUrl { get; init; }
		/// An ECG study's tracing (DICOM), drawn on paper in the room: EcgUrl/{study}.
		public string? EcgUrl { get; init; }
		/// SQL-139: a Holter study's report (PDF) in the room: HolterUrl/{study}.
		public string? HolterUrl { get; init; }

		/// The hospital's STUN/TURN from the call settings; without any, the STUN servers of Hospital:TeleIceServers.
		public static (IReadOnlyList<object> Servers, bool Relay) IceFor(HospitalCallSettings s, Microsoft.Extensions.Configuration.IConfiguration? config, int who, DateTime nowUtc)
		{
			var servers = HospitalCallRules.IceServers(s.TurnUrls, s.TurnSecret, who, nowUtc, HospitalConsultSessionRules.RelayTtl);
			if (servers.Count == 0) servers.Add(new { urls = HospitalTeleRoomModel.IceFrom(config).ToList() });
			return (servers, HospitalCallRules.HasRelay(s.TurnUrls, s.TurnSecret));
		}
	}
}

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL SQL-124 — REMOTE EXAM SESSIONS, the hospital side (owner 2026-12-22). The treating doctor (`consult`) starts
	// an exam on a live consult grant from Diagnostics > External consultants; the room is opened by the doctor's desk or
	// by the device's own computer (to share its screen), both with `consult`. Every rule is the service's.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalConsultSessionService? _examSvc;
		private HospitalConsultSessionService ExamSvc => _examSvc ??= ActivatorUtilities.CreateInstance<HospitalConsultSessionService>(HttpContext.RequestServices);

		public sealed class HospitalExamSignalInput { public string? Kind { get; set; } public string? Payload { get; set; } }
		public sealed class HospitalExamSimulateInput { public string? Kind { get; set; } }
		private HospitalExamSnapshotService Snaps => ActivatorUtilities.CreateInstance<HospitalExamSnapshotService>(HttpContext.RequestServices);
		private HospitalDeviceSimulator Simulator => ActivatorUtilities.CreateInstance<HospitalDeviceSimulator>(HttpContext.RequestServices);

		/// Starts the exam on a live grant (or opens the one already live) and says where the room is.
		[HttpPost("ExternalConsult/Grant/{id:int}/Exam"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultGrant, "id")]
		public async Task<IActionResult> ConsultExamStart(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || ctx.EmployeeId is not int me) return NotFound(new { ok = false, code = "not_found" });
			if (!await ExamSvc.ReadyAsync(ctx.CompanyId, ct)) return Result(HospitalResult.Fail(HospitalConsultSessionRules.NoTables));
			var r = await ExamSvc.StartAsync(ctx, id, me, DateTime.UtcNow, ct);
			if (!r.Ok) return Result(r);
			return Json(new { ok = true, id = r.Id, url = Url.Action(nameof(ConsultExam), new { id = r.Id }) });
		}

		[HttpGet("ConsultExam/{id:int}")]
		[HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExam(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || ctx.EmployeeId is not int me) return RedirectToAction("Index", "Home");
			Chrome();
			var room = await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound();
			var now = DateTime.UtcNow;
			ViewBag.Refusal = HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, now);
			var (ice, relay) = CrossBuy.Views.Hospital.HospitalExamRoomModel.IceFor(await CallSvc.SettingsAsync(ctx.CompanyId, ct),
				HttpContext.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>(), me, now);
			ViewBag.Ice = ice; ViewBag.Relay = relay;
			ViewBag.Simulators = ViewBag.Refusal == null ? await Simulator.AvailableAsync(ctx.CompanyId, ct) : Array.Empty<string>();
			return View(room);
		}

		[HttpPost("ConsultExam/{id:int}/Signal"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamSignal(int id, [FromBody] HospitalExamSignalInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null || input == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ExamSvc.SignalAsync(room, HospitalConsultSessionSide.Doctor, input!.Kind, input.Payload, DateTime.UtcNow, ct));
		}

		[HttpGet("ConsultExam/{id:int}/Poll"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamPoll(int id, long after = 0, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			var (ended, s) = await ExamSvc.PollAsync(room, HospitalConsultSessionSide.Doctor, after, DateTime.UtcNow, ct);
			return Json(new { ok = true, ended, idle = ended && room.Session.EndReason == HospitalConsultSessionEnd.Idle, signals = s.Select(x => new { id = x.ID, kind = x.Kind, payload = x.Payload }) });
		}

		[HttpGet("ConsultExam/{id:int}/Feed"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamFeed(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			return Json(new { ok = true, items = ExamFeedJson(await ExamSvc.FeedAsync(room, ct)), snaps = SnapsJson(await Snaps.ListAsync(room, ct)) });
		}

		/// SQL-136: a still of the device's screen or video, taken here at its full size, onto the patient's record.
		[HttpPost("ConsultExam/{id:int}/Snapshot"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult), RequestSizeLimit(6 * 1024 * 1024)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamSnapshot(int id, [FromForm] string? source, IFormFile? image, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			if (image == null) return Result(HospitalResult.Fail(HospitalExamSnapshotRules.BadImage));
			await using var content = image.OpenReadStream();
			return Result(await Snaps.TakeAsync(room, source, content, image.Length, DateTime.UtcNow, ct));
		}

		[HttpGet("ConsultExam/{id:int}/Snapshot/{doc:long}"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamSnapshotImage(int id, long doc, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null || await Snaps.OpenAsync(room, doc, ct) is not { } f) return NotFound();
			Response.Headers["Cache-Control"] = "private, max-age=600";
			return File(f.Content, f.ContentType);
		}

		/// An ECG tracing of the exam's own patient, drawn on paper in the room.
		[HttpGet("ConsultExam/{id:int}/Ecg/{study:int}"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamEcg(int id, int study, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			var ecg = ActivatorUtilities.CreateInstance<HospitalEcgWaveformService>(HttpContext.RequestServices);
			if (room == null || await ecg.RoomTraceAsync(room, study, ct) is not { } t) return NotFound(new { ok = false, code = "not_found" });
			return Json(HospitalEcgWaveformRules.Json(t));
		}

		/// SQL-139: a Holter report of the exam's own patient, opened in the room.
		[HttpGet("ConsultExam/{id:int}/Holter/{study:int}"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamHolter(int id, int study, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			var holter = ActivatorUtilities.CreateInstance<HospitalHolterReportService>(HttpContext.RequestServices);
			if (room == null || await holter.RoomOpenAsync(room, study, ct) is not { } pdf) return NotFound();
			Response.Headers["Cache-Control"] = "private, no-store";
			return File(pdf, HospitalHolterRules.ContentType);
		}

		/// The session's snapshots as the room lists them; times in the hospital's.
		internal static IEnumerable<object> SnapsJson(IReadOnlyList<HospitalExamSnapshot> snaps)
		{
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			return snaps.Select(x => new { id = x.DocumentId, source = x.Source, at = HospitalNursingService.UtcToWard(x.At).ToString("HH:mm", inv) });
		}

		/// SQL-126: a simulated device sends one message about the exam's patient, through the real receive path — for a
		/// demonstration of the exam with the devices. Only while the exam is live.
		[HttpPost("ConsultExam/{id:int}/Simulate"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamSimulate(int id, [FromBody] HospitalExamSimulateInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			if (HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, DateTime.UtcNow) is string why) return Result(HospitalResult.Fail(why));
			return Result(await Simulator.SendAsync(ctx!.CompanyId, input?.Kind, room.Grant.PatientId, DateTime.UtcNow, ct));
		}

		/// Phase 4c: the patient's live monitor traces since the reader's last one, while the exam is live.
		[HttpGet("ConsultExam/{id:int}/Wave"), HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamWave(int id, long after = 0, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			var now = DateTime.UtcNow;
			if (HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, now) != null) return Json(new { ok = true, ended = true });
			return Json(WaveJson(HospitalWaveHub.Shared.Read(ctx!.CompanyId, room.Grant.PatientId, after, now)));
		}

		/// Phase 4c: two seconds of the simulated monitor's traces for the exam's patient, through the real receive path.
		[HttpPost("ConsultExam/{id:int}/Stream"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamStream(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			if (HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, DateTime.UtcNow) is string why) return Result(HospitalResult.Fail(why));
			return Result(await ActivatorUtilities.CreateInstance<HospitalWaveSimulator>(HttpContext.RequestServices).StreamAsync(ctx!.CompanyId, room.Grant.PatientId, DateTime.UtcNow, ct));
		}

		internal static object WaveJson(HospitalWaveRead w) => new
		{
			ok = true, ended = false, seq = w.Seq, live = w.Live, simulated = HospitalDeviceSimulatorRules.IsSimulated(w.Device),
			hr = w.HeartRate, spo2 = w.SpO2, rr = w.RespRate,
			strips = w.Chunks.Select(c => new { seq = c.Seq, lead = c.Lead, hz = c.Hz, unit = c.Unit, samples = c.Samples }),
		};

		[HttpPost("ConsultExam/{id:int}/End"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultSession, "id")]
		public async Task<IActionResult> ConsultExamEnd(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			var room = ctx == null ? null : await ExamSvc.RoomAsync(ctx.CompanyId, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ExamSvc.EndAsync(room, ctx!.EmployeeId, DateTime.UtcNow, ct));
		}

		/// The feed as the room shows it, in the reader's language; times in the hospital's.
		internal static IEnumerable<object> ExamFeedJson(IReadOnlyList<HospitalExamFeedItem> items)
		{
			bool en = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			return items.Select(i => new
			{
				kind = i.Kind, id = i.Id, critical = i.Critical, state = i.State, simulated = i.Simulated, trace = i.Trace, report = i.Report,
				at = HospitalNursingService.UtcToWard(i.At).ToString("HH:mm", inv),
				title = en ? DisplayName.Or(i.TitleEn, i.Title) : DisplayName.Or(i.Title, i.TitleEn),
				text = en ? DisplayName.Or(i.TextEn, i.Text) : DisplayName.Or(i.Text, i.TextEn),
			});
		}
	}
}
