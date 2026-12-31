using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// SQL-163 (sg51a): the hospital's ICD-10 diagnosis codes, each with its SNOMED CT concept id: the hospital's own
	// ICD-10 -> SNOMED CT map. The screen is guarded like its save (GET and POST alike): whoever manages the hospital's setup
	// (HospitalActions.Manage, the gate of the catalogue's seed). No patient's record is read or written here.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalDiagnosisCatalogService? _dxCatalog;
		private HospitalDiagnosisCatalogService DxCatalogService => _dxCatalog ??= ActivatorUtilities.CreateInstance<HospitalDiagnosisCatalogService>(HttpContext.RequestServices);

		[HttpGet("Settings/DiagnosisCodes")]
		[HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> DiagnosisCodes(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			ViewBag.SnomedImports = await SnomedImportService.RecentAsync(ctx, CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Dx, 10, ct);   // sg53: the latest imports, each with its file
			ViewBag.Icd10Loaded = await ReferenceListSvc.Icd10CountAsync(ct);   // SQL-207
			return View(await DxCatalogService.CountsAsync(ctx, ct));
		}

		/// SQL-207: the full ICD-10-CM list that ships with the product, loaded once for the doctor's search.
		[HttpPost("Settings/DiagnosisCodes/FullList"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> LoadFullIcd10(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ReferenceListSvc.LoadIcd10Async(ctx, ct));
		}

		/// The codes list (cbServerList): the search matches the code, either name or the concept id; the filter narrows it
		/// to the codes with ("yes") or without ("no") a concept.
		[HttpGet("Settings/DiagnosisCodes/Rows")]
		[HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> DiagnosisCodeRows(string? q, string? filter, int page = 1, int pageSize = 25, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			Paging(ref page, ref pageSize);
			var (rows, total) = await DxCatalogService.ListAsync(ctx, q, filter, page, pageSize, ct);
			PageHeaders(total, page, pageSize);
			return PartialView("_DiagnosisCodeRows", rows);
		}

		[HttpPost("Settings/DiagnosisCodes/{id:int}/Snomed"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a code of the hospital's ICD-10 diagnosis catalogue")]
		public async Task<IActionResult> DiagnosisCodeSnomedSave(int id, [FromBody] HospitalDiagnosisSnomedInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DxCatalogService.SaveSnomedAsync(ctx, id, input, ct));
		}

		// sg53 (SQL-164): a CSV of "ICD-10 code, SNOMED CT concept". Upload = checked, counted against the catalogue and kept (an
		// import row + its file in the File Manager, under this screen's own gate); nothing changes until Apply, which is done once.
		private object DxPlan(int id, HospitalSnomedDxPlan p) => new
		{
			ok = true, id, lines = p.Total, added = p.Added, changed = p.Changed, unchanged = p.Unchanged, refused = p.Refused,
			refusedLines = p.RefusedLines.Take(50).Select(l => new { line = l.Line, why = _t[l.Refusal!].Value }),
			changes = p.Changes.Take(50).Select(c => new { line = c.Line, code = c.Icd10, recorded = c.Recorded, inFile = c.InFile }),
		};

		[HttpPost("Settings/DiagnosisCodes/Import"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[RequestSizeLimit(3_000_000)]
		[NotAPatientRecord("a SNOMED CT import file of the ICD-10 diagnosis codes")]
		public async Task<IActionResult> DiagnosisCodeImportPreview(IFormFile? file, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			await using var st = file?.OpenReadStream();
			var (r, plan) = await SnomedImportService.PreviewDxAsync(ctx, file?.FileName, st, file?.Length ?? 0, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok && plan != null ? Json(DxPlan(r.Id!.Value, plan)) : Result(r);
		}

		[HttpPost("Settings/DiagnosisCodes/Import/{id:int}/Apply"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("the hospital's ICD-10 diagnosis catalogue")]
		public async Task<IActionResult> DiagnosisCodeImportApply(int id, bool replace = false, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, plan) = await SnomedImportService.ApplyDxAsync(ctx, id, replace, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok && plan != null ? Json(DxPlan(id, plan)) : Result(r);
		}
	}
}
