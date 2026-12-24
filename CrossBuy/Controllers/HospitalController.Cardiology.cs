using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL H218 — cardiac studies: the list (read with `clinical-read`), a request and a report (`consult`).
	public partial class HospitalController
	{
		private HospitalCardiologyService? _cardioSvc;
		private HospitalCardiologyService CardioSvc => _cardioSvc ??= ActivatorUtilities.CreateInstance<HospitalCardiologyService>(HttpContext.RequestServices);

		[HttpGet("Cardiology")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		public async Task<IActionResult> Cardiology(string? q, string? kind, string? status, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20;
			if (!string.IsNullOrEmpty(kind) && !HospitalCardioKind.All.Contains(kind)) kind = null;
			if (!string.IsNullOrEmpty(status) && !HospitalCardioStatus.All.Contains(status)) status = null;
			var (rows, total, waiting, critical, ready) = await CardioSvc.ListAsync(ctx, q, kind, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Kind = kind; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size);
			ViewBag.Total = total; ViewBag.Waiting = waiting; ViewBag.Critical = critical; ViewBag.Ready = ready;
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			// the studies with a tracing (DICOM) on the patient's record
			ViewBag.Traced = await HospitalEcgWaveformService.TracedAsync(_db, ctx.CompanyId, rows.Select(r => r.Study.PatientId).Distinct().ToList(), ct);
			// SQL-139: the Holter studies with their station's report (PDF) on the record
			ViewBag.HolterReports = await HospitalHolterReportService.ReportedAsync(_db, ctx.CompanyId, rows.Where(r => r.Study.Kind == HospitalCardioKind.Holter).Select(r => r.Study.PatientId).Distinct().ToList(), ct);
			return View(rows);
		}

		private HospitalEcgWaveformService EcgSvc => ActivatorUtilities.CreateInstance<HospitalEcgWaveformService>(HttpContext.RequestServices);

		/// The study's tracing, as the paper draws it.
		[HttpGet("Cardiology/{id:int}/Tracing"), HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.CardioStudy, "id")]
		public async Task<IActionResult> CardiologyTracing(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || await EcgSvc.TraceAsync(ctx, id, ct) is not { } t) return NotFound(new { ok = false, code = "not_found" });
			return Json(HospitalEcgWaveformRules.Json(t));
		}

		/// A tracing the ECG cart exported as a DICOM file, attached to its study by a member of staff.
		[HttpPost("Cardiology/{id:int}/Tracing"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult), RequestSizeLimit(11 * 1024 * 1024)]
		[HospitalRecord(HospitalRecordKind.CardioStudy, "id")]
		public async Task<IActionResult> CardiologyAttachTracing(int id, IFormFile? file, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			if (file == null) return Result(HospitalResult.Fail(HospitalEcgWaveformRules.NotDicom));
			await using var content = file.OpenReadStream();
			return Result(await EcgSvc.FileAsync(ctx, id, content, file.Length, DateTime.UtcNow, ct));
		}

		private HospitalHolterReportService HolterSvc => ActivatorUtilities.CreateInstance<HospitalHolterReportService>(HttpContext.RequestServices);

		/// SQL-139: a Holter study's report (PDF), shown in the browser.
		[HttpGet("Cardiology/{id:int}/HolterReport"), HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.CardioStudy, "id")]
		public async Task<IActionResult> CardiologyHolterReport(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || await HolterSvc.OpenAsync(ctx, id, ct) is not { } pdf) return NotFound();
			Response.Headers["Cache-Control"] = "private, no-store";
			return File(pdf, HospitalHolterRules.ContentType);
		}

		/// SQL-139: a report the Holter station saved as a file, attached to its study by a member of staff.
		[HttpPost("Cardiology/{id:int}/HolterReport"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult), RequestSizeLimit(21 * 1024 * 1024)]
		[HospitalRecord(HospitalRecordKind.CardioStudy, "id")]
		public async Task<IActionResult> CardiologyAttachHolterReport(int id, IFormFile? file, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			if (file == null || file.Length == 0) return Result(HospitalResult.Fail(HospitalHolterRules.NotPdf));
			if (file.Length > HospitalHolterRules.MaxBytes) return Result(HospitalResult.Fail(HospitalHolterRules.TooLarge));
			using var buffer = new MemoryStream();
			await using (var content = file.OpenReadStream()) await content.CopyToAsync(buffer, ct);
			return Result(await HolterSvc.FileAsync(ctx, id, buffer.ToArray(), ct));
		}

		[HttpPost("Cardiology"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId")]
		public async Task<IActionResult> CardiologyRequest([FromBody] HospitalCardioRequestInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CardioSvc.RequestAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Cardiology/{id:int}/Report"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.CardioStudy, "id")]
		public async Task<IActionResult> CardiologyReport(int id, [FromBody] HospitalCardioReportInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CardioSvc.ReportAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
