using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// sg32 — the early-warning response: every kept alert (open first), its answer by a nurse or a doctor, and the
	// company's settings (managers). Reading is `read`; answering is `admit` (the ward's clinical work); the settings
	// are `manage`. The page's read also sends the unanswered alerts up the line, as the alarm panel does.
	public sealed class HospitalTaskDoneInput { public string? Note { get; set; } }

	public partial class HospitalController
	{
		private HospitalEwsResponseService EwsSvc => ActivatorUtilities.CreateInstance<HospitalEwsResponseService>(HttpContext.RequestServices);

		[HttpGet("Wards/EarlyWarning")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> EwsAlerts(string? q, string? status, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20;
			if (status is not ("open" or "answered")) status = null;
			var svc = EwsSvc;
			await svc.MaintainAsync(ctx, DateTime.UtcNow, DateTime.Now, ct);
			var (rows, total, ready) = await svc.ListAsync(ctx, q, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size);
			ViewBag.Total = total; ViewBag.Ready = ready;
			var (settings, settingsReady) = await svc.SettingsAsync(ctx, ct);
			ViewBag.Settings = settings; ViewBag.SettingsReady = settingsReady;
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.CanAdmit = await _access.CanAsync(ctx, HospitalActions.Admit, null, ct);
			// sg33: the escalation fallback card (shared with the device alarms)
			var (escDept, escReady) = await svc.EscalationAsync(ctx, ct);
			ViewBag.EscDept = escDept; ViewBag.EscReady = escReady;
			ViewBag.Departments = await _db.HospitalDepartments.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && (d.IsActive || d.ID == escDept))
				.OrderBy(d => d.SortOrder).ThenBy(d => d.Name).Select(d => new KeyValuePair<int, string>(d.ID, DisplayName.Of(d.Name, d.NameEn ?? d.Name))).ToListAsync(ct);
			return View(rows);
		}

		[HttpPost("Wards/EarlyWarning/{id:int}/Answer"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.EwsAlert, "id")]
		public async Task<IActionResult> EwsAnswer(int id, [FromBody] HospitalEwsAnswerInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await EwsSvc.AnswerAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		public sealed class HospitalEscalationInput { public int? DepartmentId { get; set; } }

		/// sg33: whose on-call doctor takes a patient with no attending doctor (device alarms and early warnings alike).
		[HttpPost("Wards/EarlyWarning/Escalation"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> EwsEscalation([FromBody] HospitalEscalationInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await EwsSvc.SaveEscalationAsync(ctx, input?.DepartmentId, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Wards/EarlyWarning/Settings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> EwsSettings([FromBody] HospitalEwsSettingsInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await EwsSvc.SaveSettingsAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
