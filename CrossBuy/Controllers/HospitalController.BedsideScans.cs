using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL H205 — bedside scanning: each ward's compliance (doses scanned over doses given, HIMSS 95 %) for a period,
	// and every scan — the ones that stopped a dose first among them when filtered. Read with `clinical-read`.
	public partial class HospitalController
	{
		private HospitalBedsideScanService? _bedsideScanSvc;
		private HospitalBedsideScanService BedsideScanSvc => _bedsideScanSvc ??= ActivatorUtilities.CreateInstance<HospitalBedsideScanService>(HttpContext.RequestServices);

		public sealed class HospitalScanPairInput { public string? First { get; set; } public string? Second { get; set; } public string? ScanOverride { get; set; } }

		/// H207: the transfusion starts at the bedside — the wristband and the bag scanned, or the reason written.
		[HttpPost("BloodBank/Units/{id:int}/Transfuse"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.BloodUnit, "id")]
		public async Task<IActionResult> BloodTransfuse(int id, [FromBody] HospitalScanPairInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await BedsideScanSvc.TransfuseAsync(ctx, id, input?.First, input?.Second, input?.ScanOverride, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-125: one set of observations for an issued bag (before, 15 minutes, after the end, or a suspected reaction —
		/// which stops the bag and tells the blood bank and the doctor).
		[HttpPost("BloodBank/Units/{id:int}/Checks"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.BloodUnit, "id")]
		public async Task<IActionResult> BloodCheck(int id, [FromBody] HospitalTransfusionCheckInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ActivatorUtilities.CreateInstance<HospitalTransfusionMonitor>(HttpContext.RequestServices).RecordAsync(ctx, id, input ?? new(), ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-125: the bag has run through.
		[HttpPost("BloodBank/Units/{id:int}/End"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.BloodUnit, "id")]
		public async Task<IActionResult> BloodEnd(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ActivatorUtilities.CreateInstance<HospitalTransfusionMonitor>(HttpContext.RequestServices).EndAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// H207: the mother's band and the baby's band, checked together.
		[HttpPost("Vital/Births/{id:int}/Bands"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Birth, "id")]
		public async Task<IActionResult> BirthBands(int id, [FromBody] HospitalScanPairInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await BedsideScanSvc.MatchBabyAsync(ctx, id, input?.First, input?.Second, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpGet("Wards/Scanning")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		public async Task<IActionResult> BedsideScans(int? ward, string? kind, string? outcome, string? q, int days = 30, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 25;
			days = days is 7 or 30 or 90 ? days : 30;
			if (!string.IsNullOrEmpty(kind) && !HospitalBedsideScanKind.All.Contains(kind)) kind = null;
			if (!string.IsNullOrEmpty(outcome) && !HospitalBedsideScanOutcome.All.Contains(outcome)) outcome = null;
			var to = DateTime.UtcNow; var from = to.AddDays(-days);
			var wards = await ActivatorUtilities.CreateInstance<HospitalNursingService>(HttpContext.RequestServices).WardsAsync(ctx, ct);
			// sg107: the doses given, scanned or not - the digital-maturity screen's own reads and rules, one definition
			var (himss, _) = await ActivatorUtilities.CreateInstance<HospitalDigitalMaturityService>(HttpContext.RequestServices)
				.RowsAsync(ctx, HospitalNursingService.UtcToWard(from), HospitalNursingService.UtcToWard(to), ct);
			var rows = new List<(HospitalWardOption? Ward, HospitalHimssRow? Meds)>();
			HospitalHimssRow? Meds(int? w) => himss.FirstOrDefault(r => r.Measure == HospitalBedsideScanKind.Medication && r.WardId == w && r.Month == null);
			rows.Add((null, Meds(null)));
			foreach (var w in wards) rows.Add((w, Meds(w.Id)));
			var (list, total) = await BedsideScanSvc.ListAsync(ctx, ward, kind, outcome, q, from, to, page, size, ct);
			ViewBag.Compliance = rows; ViewBag.Wards = wards;
			ViewBag.Ward = ward; ViewBag.Kind = kind; ViewBag.Outcome = outcome; ViewBag.Q = q; ViewBag.Days = days;
			ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size); ViewBag.Total = total;
			ViewBag.Ready = true;
			return View(list);
		}
	}
}
