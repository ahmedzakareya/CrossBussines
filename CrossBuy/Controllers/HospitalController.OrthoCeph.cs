using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — dental phase 1: ortho ceph (SQL-101). An orthodontic case's cephalometric tracings: drawn on a picture
	// already attached to the patient's imaging order, landmarks placed on it, the angles computed on every read. Every rule
	// is HospitalDentalCasesService's and HospitalCephRules'.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalCephPointsInput { public string? Points { get; set; } }
		public sealed class HospitalCephVoidInput { public string? Reason { get; set; } }

		[HttpGet("Dental/Ortho/{id:int}/Ceph")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.OrthoCase, "id")]
		public async Task<IActionResult> DentalCeph(int id, int? tracing, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var page = await CasesSvc.CephPageAsync(ctx, id, ct);
			if (page == null) return NotFound();
			Chrome();
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			ViewBag.Tracing = tracing;
			return View(page);
		}

		[HttpPost("Dental/Ortho/{id:int}/Ceph"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.OrthoCase, "id", Also = new[] { HospitalRecordKind.RadImage + ":input.RadImageId" })]
		public async Task<IActionResult> DentalCephAdd(int id, [FromBody] HospitalCephInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.AddCephAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct));
		}

		[HttpPost("Dental/Ceph/{id:int}/Points"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.OrthoCeph, "id")]
		public async Task<IActionResult> DentalCephPoints(int id, [FromBody] HospitalCephPointsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.SaveCephPointsAsync(ctx, id, input.Points, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Ceph/{id:int}/Void"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.OrthoCeph, "id")]
		public async Task<IActionResult> DentalCephVoid(int id, [FromBody] HospitalCephVoidInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.VoidCephAsync(ctx, id, input.Reason, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
