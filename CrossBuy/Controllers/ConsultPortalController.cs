using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — THE EXTERNAL CONSULTANTS' PORTAL (owner 2026-12-20: a doctor in Germany reads a Kuwait patient's readings).
	//   · Signed in on the portal's own scheme (CrossBuy.Portal, [PortalAuthorize]), like the patient portal. What makes the
	//     person a consultant is a HospitalConsultant row found by the user id alone — never anything in the request — and
	//     ForExternalPortal pins that consultant's company. A patient's sign-in is not a consultant's, and the reverse.
	//   · They see only patients shared with them by a live grant, read-only, and each opening is kept (who, when, from
	//     where): the hospital sees it on the grant. Nothing is downloaded or copied out; they read here.
	//   · No [SessionValidation]: the path is on PortalAuthenticationDefaults.SurfacePathPrefixes (the portal's lane).
	// ==========================================================================================
	[PortalAuthorize]
	[Route("ConsultPortal")]
	public sealed class ConsultPortalController : Controller
	{
		private readonly CrossDbContext _db;
		private readonly IBusinessContextFactory _contexts;
		private readonly IStringLocalizer<HospitalResources> _t;
		private HospitalExternalConsultService? _svc;

		public ConsultPortalController(CrossDbContext db, IBusinessContextFactory contexts, IStringLocalizer<HospitalResources> t) { _db = db; _contexts = contexts; _t = t; }

		private HospitalExternalConsultService Svc => _svc ??= ActivatorUtilities.CreateInstance<HospitalExternalConsultService>(HttpContext.RequestServices);

		/// The signed-in consultant, with their company pinned. Null = not a consultant (or stopped): back to the door.
		private async Task<HospitalConsultant?> MeAsync(CancellationToken ct)
		{
			var userId = User.FindFirstValue(PortalAuthenticationDefaults.RequiredClaim);
			var me = await Svc.ConsultantOfAsync(userId, ct);
			if (me == null) return null;
			_contexts.ForExternalPortal(me.CompanyId, userId!);
			ViewBag.Me = me;
			return me;
		}

		private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

		private HospitalConsultSessionService? _exams;
		private HospitalConsultSessionService Exams => _exams ??= ActivatorUtilities.CreateInstance<HospitalConsultSessionService>(HttpContext.RequestServices);

		[HttpGet("Login")]
		[AllowAnonymous]
		public IActionResult Login() => View();

		[HttpPost("Login")]
		[AllowAnonymous]
		[ValidateAntiForgeryToken]
		[AnonymousByDesign("This endpoint ESTABLISHES the consultant portal credential, so it cannot require one. The credential check stands in " +
			"for authorization and is stricter than one: an active end user, the right password AND an active external consultant row must all hold. " +
			"It is anti-forgery protected, takes no company, patient or consultant id from the request, and every refusal is the same message.")]
		public async Task<IActionResult> Login(string? userName, string? password, CancellationToken ct = default)
		{
			var hit = await Svc.CheckAsync(userName, password, ct);
			if (hit == null) return Json(new { success = false, message = _t["The user name or the password is not right"].Value });
			// where the hospital asks for it (the portal setting «A code by email at sign-in»), the right password sends a code instead
			var step = await Codes.StartAsync(hit.Value.User, hit.Value.Consultant.CompanyId, code => HospitalPortalMails.ConsultSignInCode(_t, code), DateTime.UtcNow, ct, code => HospitalPortalMails.SignInCodeText(_t, code));
			if (step is (_, _, string notSent)) return Json(new { success = false, message = _t[notSent].Value });
			if (step is (string ticket, string to, null)) return Json(new { success = true, then = "cpCode", ticket, to });
			return await SignInAsync(hit.Value.User.Id);
		}

		private HospitalConsultSignInCodeService? _codes;
		private HospitalConsultSignInCodeService Codes => _codes ??= ActivatorUtilities.CreateInstance<HospitalConsultSignInCodeService>(HttpContext.RequestServices,
			(IHospitalPortalMailer)ActivatorUtilities.CreateInstance<SmtpHospitalPortalMailer>(HttpContext.RequestServices));

		/// The second step: the code emailed after the right password.
		[HttpPost("Login/Code")]
		[AllowAnonymous]
		[ValidateAntiForgeryToken]
		[AnonymousByDesign("The second step of the consultant portal sign-in, so it cannot require the credential it completes. It takes only the " +
			"ticket the first step gave this browser (protected, 10 minutes, once) and the code emailed to the user; five wrong codes end the ticket. " +
			"It is anti-forgery protected, takes no company, patient or consultant id from the request, and checks the consultant again before signing in. " +
			"The class's portal authorization does NOT apply here ([AllowAnonymous] lifts it): the gate is the protected ticket plus the emailed code alone.")]
		public async Task<IActionResult> LoginCode(string? ticket, string? code, CancellationToken ct = default)
		{
			var (user, why) = await Codes.FinishAsync(ticket, code, DateTime.UtcNow, ct);
			if (user == null) return Json(new { success = false, message = _t[why!].Value });
			// the consultant must still be allowed in: a user stopped, locked or no longer a consultant between the two steps is refused
			var users = HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>>();
			if (!user.IsActive || !user.IsEndUser || await users.IsLockedOutAsync(user) || await Svc.ConsultantOfAsync(user.Id, ct) == null)
				return Json(new { success = false, message = _t["The user name or the password is not right"].Value });
			return await SignInAsync(user.Id);
		}

		private async Task<IActionResult> SignInAsync(string userId)
		{
			var identity = new ClaimsIdentity(new[] { new Claim(PortalAuthenticationDefaults.RequiredClaim, userId) }, PortalAuthenticationDefaults.AuthenticationScheme);
			await HttpContext.SignInAsync(PortalAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
				new AuthenticationProperties { IsPersistent = false, IssuedUtc = DateTimeOffset.UtcNow });
			return Json(new { success = true, redirectUrl = Url.Action(nameof(Index)) });
		}

		[HttpPost("Logout"), ValidateAntiForgeryToken]
		public async Task<IActionResult> Logout()
		{
			await HttpContext.SignOutAsync(PortalAuthenticationDefaults.AuthenticationScheme);
			return RedirectToAction(nameof(Login));
		}

		/// The patients shared with them now.
		[HttpGet("")]
		[HttpGet("Index")]
		public async Task<IActionResult> Index(CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return RedirectToAction(nameof(Login));
			var grants = await Svc.MyGrantsAsync(me, DateTime.UtcNow, ct);
			ViewBag.LiveExams = await Exams.LiveByGrantAsync(me.CompanyId, grants.Select(g => g.Grant.ID).ToList(), ct);   // SQL-124: «join the exam»
			return View(grants);
		}

		/// One shared record, read-only; the opening is kept. A grant that is not theirs, ended or revoked is the same 404.
		[HttpGet("Patient/{id:int}")]
		public async Task<IActionResult> Patient(int id, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return RedirectToAction(nameof(Login));
			var rec = await Svc.RecordAsync(me, id, Ip, DateTime.UtcNow, ct);
			if (rec == null) return NotFound();
			return View(rec);
		}

		[HttpPost("Patient/{id:int}/Opinion"), ValidateAntiForgeryToken]
		public async Task<IActionResult> Opinion(int id, [FromBody] HospitalConsultOpinionInput input, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var r = await Svc.SubmitOpinionAsync(me, id, input?.Body, DateTime.UtcNow, ct);
			return r == null ? Json(new { ok = true })
				: r.Error == "not_found" ? NotFound(new { ok = false, code = "not_found" })
				: Json(new { ok = false, field = r.Field, error = _t[r.Error, r.Args ?? Array.Empty<object>()].Value });
		}

		/// The shared patient's photo — only while the grant is live and theirs.
		[HttpGet("Patient/{id:int}/Photo")]
		public async Task<IActionResult> Photo(int id, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var pid = await Svc.LivePatientOfAsync(me, id, DateTime.UtcNow, ct);
			if (pid == null) return NotFound();
			var photos = ActivatorUtilities.CreateInstance<HospitalPatientPhotoService>(HttpContext.RequestServices);
			var f = await photos.OpenForPortalAsync(me.CompanyId, pid.Value, ct);
			if (f is not { } file) return NotFound();
			Response.Headers["Cache-Control"] = "private, max-age=600";
			return File(file.Content, file.ContentType);
		}
		// ------------------------------------------------------------------ SQL-124: the remote exam, the consultant's side
		// A session on a grant of theirs only (anything else is the same 404). They answer the hospital's offer, send their
		// own camera and voice, and read the results that reached the record since it began. They cannot end it for the
		// hospital (they leave); it ends by itself when their access ends.

		[HttpGet("Exam/{id:int}")]
		public async Task<IActionResult> Exam(int id, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return RedirectToAction(nameof(Login));
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			var now = DateTime.UtcNow;
			// the page names the patient (its band: name, MRN, the question), so an ended or revoked access is the same 404 as
			// Patient/{id}: what is left to say ("the session ended", "not started yet") is said only while the access is live
			if (room == null || !HospitalConsultRules.Live(room.Grant, now)) return NotFound();
			string? refusal = HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, now);
			if (refusal == null) await Exams.MarkConsultantJoinedAsync(me.CompanyId, id, now, ct);
			ViewBag.Refusal = refusal;
			var calls = ActivatorUtilities.CreateInstance<HospitalCallService>(HttpContext.RequestServices);
			var (ice, relay) = CrossBuy.Views.Hospital.HospitalExamRoomModel.IceFor(await calls.SettingsAsync(me.CompanyId, ct),
				HttpContext.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>(), me.ID, now);
			ViewBag.Ice = ice; ViewBag.Relay = relay;
			return View(room);
		}

		[HttpPost("Exam/{id:int}/Signal"), ValidateAntiForgeryToken]
		public async Task<IActionResult> ExamSignal(int id, [FromBody] HospitalController.HospitalExamSignalInput input, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = input == null ? null : await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			var r = await Exams.SignalAsync(room, HospitalConsultSessionSide.Consultant, input!.Kind, input.Payload, DateTime.UtcNow, ct);
			return r.Ok ? Json(new { ok = true }) : r.Error == "not_found" ? NotFound(new { ok = false, code = "not_found" }) : Json(new { ok = false, error = _t[r.Error!].Value });
		}

		[HttpGet("Exam/{id:int}/Poll")]
		public async Task<IActionResult> ExamPoll(int id, long after = 0, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			var (ended, s) = await Exams.PollAsync(room, HospitalConsultSessionSide.Consultant, after, DateTime.UtcNow, ct);
			return Json(new { ok = true, ended, idle = ended && room.Session.EndReason == HospitalConsultSessionEnd.Idle, signals = s.Select(x => new { id = x.ID, kind = x.Kind, payload = x.Payload }) });
		}

		[HttpGet("Exam/{id:int}/Feed")]
		public async Task<IActionResult> ExamFeed(int id, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			// the results are part of the record: only while the access is live
			if (room == null || !HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)) return NotFound(new { ok = false, code = "not_found" });
			var snaps = ActivatorUtilities.CreateInstance<HospitalExamSnapshotService>(HttpContext.RequestServices);
			return Json(new { ok = true, items = HospitalController.ExamFeedJson(await Exams.FeedAsync(room, ct)), snaps = HospitalController.SnapsJson(await snaps.ListAsync(room, ct)) });
		}

		/// SQL-136: a snapshot the hospital kept during this exam — only while the access is live, like the rest of the record.
		[HttpGet("Exam/{id:int}/Snapshot/{doc:long}")]
		public async Task<IActionResult> ExamSnapshot(int id, long doc, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null || !HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)) return NotFound();
			var snaps = ActivatorUtilities.CreateInstance<HospitalExamSnapshotService>(HttpContext.RequestServices);
			if (await snaps.OpenAsync(room, doc, ct) is not { } f) return NotFound();
			Response.Headers["Cache-Control"] = "private, max-age=600";
			return File(f.Content, f.ContentType);
		}

		/// An ECG tracing of the exam's patient — only while the access is live, like the rest of the record.
		[HttpGet("Exam/{id:int}/Ecg/{study:int}")]
		public async Task<IActionResult> ExamEcg(int id, int study, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null || !HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)) return NotFound();
			var ecg = ActivatorUtilities.CreateInstance<HospitalEcgWaveformService>(HttpContext.RequestServices);
			if (await ecg.RoomTraceAsync(room, study, ct) is not { } t) return NotFound();
			return Json(HospitalEcgWaveformRules.Json(t));
		}

		/// SQL-139: a Holter report of the exam's patient - only while the access is live, like the rest of the record.
		[HttpGet("Exam/{id:int}/Holter/{study:int}")]
		public async Task<IActionResult> ExamHolter(int id, int study, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null || !HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)) return NotFound();
			var holter = ActivatorUtilities.CreateInstance<HospitalHolterReportService>(HttpContext.RequestServices);
			if (await holter.RoomOpenAsync(room, study, ct) is not { } pdf) return NotFound();
			Response.Headers["Cache-Control"] = "private, no-store";
			return File(pdf, HospitalHolterRules.ContentType);
		}

		/// Phase 4c: the patient's live monitor traces, only while the exam (and so the access) is live.
		[HttpGet("Exam/{id:int}/Wave")]
		public async Task<IActionResult> ExamWave(int id, long after = 0, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var room = await Exams.ConsultantRoomAsync(me, id, ct);
			if (room == null) return NotFound(new { ok = false, code = "not_found" });
			var now = DateTime.UtcNow;
			if (HospitalConsultSessionRules.JoinRefusal(room.Session, room.Grant, now) != null) return Json(new { ok = true, ended = true });
			return Json(HospitalController.WaveJson(HospitalWaveHub.Shared.Read(me.CompanyId, room.Grant.PatientId, after, now)));
		}
	}

	public sealed class HospitalConsultOpinionInput { public string? Body { get; set; } }
}
