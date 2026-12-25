using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// SNOMED step 4: the hospital's SNOMED CT allergen map (SQL-159). Two lists:
	//   · each allergen list item's code;
	//   · the "falls under" pairs, searched and paged.
	// The screen is guarded like its saves (GET and POST alike): whoever edits the drug record (HospitalActions.Pharmacy)
	// edits the map. No patient's record is read or written here.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalSnomedMapService? _snomedMap;
		private HospitalSnomedMapService SnomedMapService => _snomedMap ??= ActivatorUtilities.CreateInstance<HospitalSnomedMapService>(HttpContext.RequestServices);
		private HospitalSnomedImportService? _snomedImport;
		private HospitalSnomedImportService SnomedImportService => _snomedImport ??= ActivatorUtilities.CreateInstance<HospitalSnomedImportService>(HttpContext.RequestServices);

		[HttpGet("Pharmacy/Snomed")]
		[HospitalPerm(HospitalActions.Pharmacy)]
		public async Task<IActionResult> SnomedMap(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			ViewBag.SnomedImports = await SnomedImportService.RecentAsync(ctx, CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Pairs, 10, ct);   // sg50b: the latest imports, each with its file
			return View(await SnomedMapService.CodesAsync(ctx, ct));
		}

		// sg50b: a CSV of "falls under" pairs. Upload = checked, counted and kept (an import row + its file in the File
		// Manager); nothing on the map changes until Apply, which is done once.
		private object SnomedPlan(int id, HospitalSnomedImportPlan p) => new
		{
			ok = true, id, lines = p.Total, added = p.Added, changed = p.Changed, unchanged = p.Unchanged, refused = p.Refused,
			refusedLines = p.RefusedLines.Take(50).Select(l => new { line = l.Line, why = _t[l.Refusal!].Value }),
		};

		[HttpPost("Pharmacy/Snomed/Import"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[RequestSizeLimit(3_000_000)]
		[NotAPatientRecord("a SNOMED CT map import file")]
		public async Task<IActionResult> SnomedImportPreview(IFormFile? file, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			await using var st = file?.OpenReadStream();
			var (r, plan) = await SnomedImportService.PreviewAsync(ctx, file?.FileName, st, file?.Length ?? 0, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok && plan != null ? Json(SnomedPlan(r.Id!.Value, plan)) : Result(r);
		}

		[HttpPost("Pharmacy/Snomed/Import/{id:int}/Apply"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[NotAPatientRecord("the hospital's SNOMED CT allergen map")]
		public async Task<IActionResult> SnomedImportApply(int id, bool isTest = false, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, plan) = await SnomedImportService.ApplyAsync(ctx, id, isTest, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok && plan != null ? Json(SnomedPlan(id, plan)) : Result(r);
		}

		[HttpGet("Pharmacy/Snomed/Members")]
		[HospitalPerm(HospitalActions.Pharmacy)]
		public async Task<IActionResult> SnomedMembers(string? q, int page = 1, int pageSize = 25, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			Paging(ref page, ref pageSize);
			var (rows, total) = await SnomedMapService.MembersAsync(ctx, q, page, pageSize, ct);
			PageHeaders(total, page, pageSize);
			return PartialView("_SnomedMemberRows", rows);
		}

		[HttpPost("Pharmacy/Snomed/Code"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		public async Task<IActionResult> SnomedCodeSave([FromBody] HospitalSnomedCodeInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SnomedMapService.SaveCodeAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Pharmacy/Snomed/Member"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[NotAPatientRecord("a pair of the hospital's SNOMED CT allergen map")]
		public async Task<IActionResult> SnomedMemberSave([FromBody] HospitalSnomedMemberInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SnomedMapService.SaveMemberAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Pharmacy/Snomed/Member/{id:int}/Remove"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[NotAPatientRecord("a pair of the hospital's SNOMED CT allergen map")]
		public async Task<IActionResult> SnomedMemberRemove(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SnomedMapService.RemoveMemberAsync(ctx, id, ct));
		}
	}
}
