using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// D2 — the outages and their re-entry. A manager records when the system went down and came back (downtime screen);
	// the checklist lists every scheduled ward dose of the outage not entered yet, and the nurse enters each with the time
	// it was really given (Nursing/Record, the dose's own gates: the right to give, the order's record gate).
	public partial class HospitalController
	{
		private HospitalDowntimeReentryService Reentry => ActivatorUtilities.CreateInstance<HospitalDowntimeReentryService>(HttpContext.RequestServices);

		[HttpPost("Wards/Downtime/Outages/Start"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("the company's outage log")]
		public async Task<IActionResult> StartOutage([FromBody] HospitalDowntimeStartInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await Reentry.StartAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Wards/Downtime/Outages/End"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("the company's outage log")]
		public async Task<IActionResult> EndOutage([FromBody] HospitalDowntimeEndInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await Reentry.EndAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpGet("Wards/Downtime/Outages/{id:int}")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[NotAPatientRecord("an outage of the company: its checklist lists the ward doses of that time, as the nursing board does")]
		public async Task<IActionResult> DowntimeReentry(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var o = await Reentry.FindAsync(ctx.CompanyId, id, ct);
			if (o == null) return NotFound();
			Chrome();
			var now = DateTime.UtcNow;
			ViewBag.Outage = o;
			ViewBag.CanAdmit = await _access.CanAsync(ctx, HospitalActions.Admit, null, ct);
			ViewBag.Staff = await NursingSvc.StaffAsync(ctx, ct);
			return View(await Reentry.ChecklistAsync(ctx, o.StartedAt, o.EndedAt ?? now, ct));
		}
	}
}
