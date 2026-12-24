using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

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

		[HttpPost("Wards/EarlyWarning/Settings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> EwsSettings([FromBody] HospitalEwsSettingsInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await EwsSvc.SaveSettingsAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
