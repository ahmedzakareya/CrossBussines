using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL SQL-117 — nerve function test (Sudoscan): the list (`clinical-read`), a request and the signed report
	// (`consult`). The device's own readings come in through HospitalInterfaceApiController (/nerve) or an MLLP port.
	public partial class HospitalController
	{
		private HospitalNerveService? _nerveSvc;
		private HospitalNerveService NerveSvc => _nerveSvc ??= ActivatorUtilities.CreateInstance<HospitalNerveService>(HttpContext.RequestServices);

		[HttpGet("NerveFunction")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		public async Task<IActionResult> NerveFunction(string? q, string? status, string? grade, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			if (!string.IsNullOrEmpty(status) && !HospitalNerveStatus.All.Contains(status)) status = null;
			if (!string.IsNullOrEmpty(grade) && !HospitalNerveGrade.All.Contains(grade)) grade = null;
			var (rows, total, waiting, severe, ready) = await NerveSvc.ListAsync(ctx, q, status, grade, page, ct);
			ViewBag.Q = q; ViewBag.Status = status; ViewBag.Grade = grade; ViewBag.Page = Math.Max(1, page);
			ViewBag.Pages = Math.Max(1, (total + HospitalNerveRules.PageSize - 1) / HospitalNerveRules.PageSize);
			ViewBag.Total = total; ViewBag.Waiting = waiting; ViewBag.Severe = severe; ViewBag.Ready = ready;
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			return View(rows);
		}

		[HttpPost("NerveFunction"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId")]
		public async Task<IActionResult> NerveFunctionRequest([FromBody] HospitalNerveRequestInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, id) = await NerveSvc.RequestAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct);
			return ConsultJson(r, id);
		}

		[HttpPost("NerveFunction/{id:int}/Report"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.NerveStudy, "id")]
		public async Task<IActionResult> NerveFunctionReport(int id, [FromBody] HospitalNerveReportInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return ConsultJson(await NerveSvc.ReportAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct), id);
		}
	}
}
