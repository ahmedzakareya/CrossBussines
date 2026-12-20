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
			var identity = new ClaimsIdentity(new[] { new Claim(PortalAuthenticationDefaults.RequiredClaim, hit.Value.User.Id) }, PortalAuthenticationDefaults.AuthenticationScheme);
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
			return View(await Svc.MyGrantsAsync(me, DateTime.UtcNow, ct));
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
	}

	public sealed class HospitalConsultOpinionInput { public string? Body { get; set; } }
}
