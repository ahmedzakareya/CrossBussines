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
			return View(await DxCatalogService.CountsAsync(ctx, ct));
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
	}
}
