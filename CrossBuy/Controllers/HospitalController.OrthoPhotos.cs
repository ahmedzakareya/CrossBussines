using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — dental phase 1: ortho progress photos (SQL-102). An orthodontic case's clinical photo set at each stage,
	// kept on the document platform as documents of the case, and two sessions side by side. Every rule is
	// HospitalOrthoPhotoService's and HospitalOrthoPhotoRules'.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalOrthoPhotoService? _orthoPhotoSvc;
		private HospitalOrthoPhotoService OrthoPhotoSvc => _orthoPhotoSvc ??= ActivatorUtilities.CreateInstance<HospitalOrthoPhotoService>(HttpContext.RequestServices);

		public sealed class HospitalOrthoPhotoVoidInput { public string? Reason { get; set; } }

		[HttpGet("Dental/Ortho/{id:int}/Photos")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.OrthoCase, "id")]
		public async Task<IActionResult> DentalOrthoPhotos(int id, string? before, string? after, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var page = await OrthoPhotoSvc.PageAsync(ctx, id, before, after, ct);
			if (page == null) return NotFound();
			Chrome();
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			return View(page);
		}

		[HttpPost("Dental/Ortho/{id:int}/Photos"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[RequestSizeLimit(16_000_000)]
		[HospitalRecord(HospitalRecordKind.OrthoCase, "id")]
		public async Task<IActionResult> DentalOrthoPhotoUpload(int id, IFormFile? file, string? view, string? stage, DateTime? takenOn, string? caption, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			await using var s = file?.OpenReadStream() ?? Stream.Null;
			return Result(await OrthoPhotoSvc.UploadAsync(ctx, id, s, file?.Length ?? 0, file?.FileName, view, stage, takenOn, caption, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct));
		}

		[HttpGet("Dental/Ortho/Photo/{id:int}")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.OrthoPhoto, "id")]
		public async Task<IActionResult> DentalOrthoPhoto(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			var p = await OrthoPhotoSvc.OpenAsync(ctx, id, ct);
			if (p is not { } x) return NotFound();
			Response.Headers["Cache-Control"] = "private, max-age=600";
			return File(x.Content, x.Type);
		}

		[HttpPost("Dental/Ortho/Photo/{id:int}/Void"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.OrthoPhoto, "id")]
		public async Task<IActionResult> DentalOrthoPhotoVoid(int id, [FromBody] HospitalOrthoPhotoVoidInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await OrthoPhotoSvc.VoidAsync(ctx, id, input.Reason, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
