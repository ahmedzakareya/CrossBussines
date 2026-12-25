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

		[HttpGet("Pharmacy/Snomed")]
		[HospitalPerm(HospitalActions.Pharmacy)]
		public async Task<IActionResult> SnomedMap(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			return View(await SnomedMapService.CodesAsync(ctx, ct));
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
