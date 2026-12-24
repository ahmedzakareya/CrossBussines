using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Menu;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — EXTERNAL CONSULTANTS, the staff side (owner 2026-12-20: a doctor abroad reads the patient's readings).
	// One screen, three lists: the patients shared (live first), the opinions that came back (waiting first), and the
	// consultants themselves. Sharing, ending, accepting and declining are the treating doctor's (`consult`); the
	// consultants, their sign-ins and the fee rule are the administrator's (`manage`). Every rule is the service's.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalExternalConsultService? _external;
		private HospitalExternalConsultService External => _external ??= ActivatorUtilities.CreateInstance<HospitalExternalConsultService>(HttpContext.RequestServices);

		public sealed class HospitalConsultRevokeInput { public string? Reason { get; set; } }
		public sealed class HospitalConsultDecideInput { public bool Accept { get; set; } public string? Note { get; set; } }
		public sealed class HospitalConsultActiveInput { public bool Active { get; set; } }

		private IActionResult ConsultJson(HospitalConsultRefusal? r, int? id = null) =>
			r == null ? Json(new { ok = true, id })
			: r.Error == "forbidden" ? StatusCode(StatusCodes.Status403Forbidden, new { ok = false, error = _sr["You do not have permission to perform this action"].Value })
			: r.Error == "not_found" ? NotFound(new { ok = false, code = "not_found" })
			: Json(new { ok = false, field = r.Field, error = r.Said?.ForCulture(System.Globalization.CultureInfo.CurrentUICulture) ?? _t[r.Error, r.Args ?? Array.Empty<object>()].Value });

		[HttpGet("ExternalConsult")]
		[HospitalPerm(HospitalActions.Consult)]
		public async Task<IActionResult> ExternalConsult(string? tab, string? q, string? state, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var now = DateTime.UtcNow;
			tab = tab is "opinions" or "consultants" ? tab : "shared";
			state = state is "live" or "ended" ? state : "all";
			bool ready = await External.ReadyAsync(ctx, ct);
			ViewBag.Ready = ready; ViewBag.Tab = tab; ViewBag.Q = q; ViewBag.State = state;
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.PwMin = CrossBuy.BL.Platform.PasswordPolicy.MinimumLength(HttpContext.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>());
			if (!ready) return View();
			ViewBag.Settings = await External.SettingsAsync(ctx, ct);
			ViewBag.Pending = await External.PendingOpinionsAsync(ctx, ct);
			ViewBag.Consultants = await External.ActiveConsultantsAsync(ctx, ct);
			if (tab == "shared")
			{
				var grants = await External.GrantsAsync(ctx, q, state, page, now, ct);
				ViewBag.Grants = grants;
				ViewBag.LiveExams = await ExamSvc.LiveByGrantAsync(ctx.CompanyId, grants.Rows.Select(r => r.Grant.ID).ToList(), ct);   // SQL-124
			}
			else if (tab == "opinions") ViewBag.Opinions = await External.OpinionsAsync(ctx, q, page, ct);
			else ViewBag.List = await External.ConsultantsAsync(ctx, q, page, now, ct);
			return View();
		}

		/// The share window's patient picker: the registry's own search, with each patient's photo.
		[HttpGet("ExternalConsult/Patients")]
		[HospitalPerm(HospitalActions.Consult)]
		public async Task<IActionResult> ExternalConsultPatients(string? q, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var page = await _patients.ListAsync(ctx, q, 1, DateTime.UtcNow, ct);
			return Json(new { ok = true, results = page.Rows.Select(p => new { id = p.Id, text = DisplayName.Of(p.Name, p.NameEn) + " — " + p.Mrn, photo = p.PhotoPath, initials = HospitalUi.Initials(p.NameEn ?? p.Name) }) });
		}

		[HttpPost("ExternalConsult/Share"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId")]
		public async Task<IActionResult> ExternalConsultShare([FromBody] HospitalConsultShareInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, id) = await External.ShareAsync(ctx, input, DateTime.UtcNow, ct);
			return ConsultJson(r, id);
		}

		[HttpPost("ExternalConsult/Grant/{id:int}/Revoke"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultGrant, "id")]
		public async Task<IActionResult> ExternalConsultRevoke(int id, [FromBody] HospitalConsultRevokeInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return ConsultJson(await External.RevokeAsync(ctx, id, input?.Reason, DateTime.UtcNow, ct));
		}

		[HttpPost("ExternalConsult/Opinion/{id:int}/Decide"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.ConsultOpinion, "id")]
		public async Task<IActionResult> ExternalConsultDecide(int id, [FromBody] HospitalConsultDecideInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return ConsultJson(await External.DecideAsync(ctx, id, input.Accept, input.Note, DateTime.UtcNow, ct));
		}

		[HttpPost("ExternalConsult/Consultant"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("an external consultant on the roster")]
		public async Task<IActionResult> ExternalConsultant([FromBody] HospitalConsultantInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, id) = await External.SaveConsultantAsync(ctx, input, DateTime.UtcNow, ct);
			return ConsultJson(r, id);
		}

		[HttpPost("ExternalConsult/Consultant/{id:int}/Active"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("an external consultant")]
		public async Task<IActionResult> ExternalConsultantActive(int id, [FromBody] HospitalConsultActiveInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return ConsultJson(await External.SetActiveAsync(ctx, id, input.Active, ct));
		}

		[HttpPost("ExternalConsult/Settings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> ExternalConsultSettings([FromBody] HospitalConsultSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return ConsultJson(await External.SaveSettingsAsync(ctx, input, HttpContext.Connection.RemoteIpAddress?.ToString(), DateTime.UtcNow, ct));
		}
	}
}
