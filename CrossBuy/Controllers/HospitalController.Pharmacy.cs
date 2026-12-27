using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — H10: the pharmacy. The dispensing queue, the review, the dispense (stock out through the
	// inventory, a charge on the bill) and the pharmacy store setting. Every rule is HospitalPharmacyService's.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalRxVerifyInput { public string? Note { get; set; } }
		public sealed class HospitalPharmacySettingsInput { public int? WarehouseId { get; set; } public int NearExpiryDays { get; set; } = 60; public int? QuarantineWarehouseId { get; set; }
			/// SQL-129: verbal medication orders, and the doctor's signing window.
			public bool? VerbalOrders { get; set; } public int? VerbalSignHours { get; set; }
			/// SQL-135: whether a late dose needs its reason, and after how many minutes.
			public bool? LateReasonOn { get; set; } public int? LateReasonMinutes { get; set; }
			/// SQL-150: the hours a continuous infusion's bag may hang before the nursing station warns.
			public int? BagHangHours { get; set; }
			/// SQL-151: the cart fill sends only the whole bags of a continuous infusion the window needs (off = round up).
			public bool? InfusionFillWholeBags { get; set; }
			/// SQL-156: the ward may ask the pharmacy for an infusion's next bag (off = the pharmacy's right only).
			public bool? WardAsksNextBag { get; set; }
			/// SQL-183 (sg101): a discharge cancels a medicine delivery not yet given, the dose back to the pharmacy (off = it refuses).
			public bool? DischargeReturnsDeliveries { get; set; }
			/// sg110: a penicillin allergy meeting a cephalosporin - 'reason' or 'caution' (HospitalCrossAllergyRule); null leaves it as it is.
			public string? CrossAllergy { get; set; } }

		[HttpGet("Pharmacy")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Dispense, "rx")]
		public async Task<IActionResult> Pharmacy(int? rx, string? status, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			await _pharmacy.SyncAsync(ctx, ct);
			Chrome();
			ViewBag.Status = HospitalDispenseStatus.All.Contains(status ?? "") ? status : null;
			ViewBag.Stats = await _pharmacy.StatsAsync(ctx, DateTime.Today.ToUniversalTime(), DateTime.UtcNow, ct);
			var queue = await _pharmacy.QueueAsync(ctx, ViewBag.Status as string, ct);
			int? pick = rx ?? queue.FirstOrDefault(q => q.Status != HospitalDispenseStatus.Dispensed)?.Id ?? queue.FirstOrDefault()?.Id;
			ViewBag.Selected = pick == null ? null : await _pharmacy.RxAsync(ctx, pick.Value, DateTime.UtcNow, ct);
			if (ViewBag.Selected is HospitalRxView sel)
			{
				await HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Pharmacy, sel.Patient.ID, DateTime.UtcNow, ct);   // SQL-123: who read this prescription
				// H136: what the review weighs, and what the pharmacist raised
				ViewBag.Clinical = await ReviewSvc.ClinicalAsync(ctx, sel.Patient, DateTime.UtcNow, ct);
				ViewBag.Interventions = await ReviewSvc.InterventionsAsync(ctx, sel.Dispense.ID, ct);
				ViewBag.Returns = await ReturnSvc.ListAsync(ctx, sel.Dispense.ID, ct);       // H146
				ViewBag.Returned = await ReturnSvc.ReturnedAsync(ctx, sel.Dispense.ID, ct);
				ViewBag.Scans = await ScanSvc.PendingAsync(ctx, sel.Dispense.ID, ct);          // H150: packs scanned, not yet given
				ViewBag.CompoundRequired = await HospitalCompoundingService.RequiredAsync(_db, ctx, sel.Dispense, sel.Lines.Select(x => x.Line).ToList(), ct);   // H153
				ViewBag.Compounds = await CompoundSvc.LatestByLineAsync(ctx, sel.Dispense.ID, ct);
				var frs = await GovSvc.ForDispenseAsync(ctx, sel.Dispense.ID, ct);             // H152: the committee's requests, by line
				ViewBag.FormularyRequests = frs;
				var frAlt = frs.Values.Where(r => r.AlternativeItemId != null).Select(r => r.AlternativeItemId!.Value).Distinct().ToList();
				ViewBag.FrAlternatives = await _db.Items.AsNoTracking().Where(i => i.CompanyID == ctx.CompanyId && frAlt.Contains(i.ID))
					.ToDictionaryAsync(i => i.ID, i => DisplayName.Of(i.Name, i.NameEn), ct);
			}
			ViewBag.Settings = await _pharmacy.SettingsAsync(ctx, ct);
			ViewBag.Warehouses = await _pharmacy.WarehousesAsync(ctx, ct);
			ViewBag.CanPharmacy = await _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct);
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			return View(queue);
		}

		[HttpPost("Pharmacy/{id:int}/Verify"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[HospitalRecord(HospitalRecordKind.Dispense, "id")]
		public async Task<IActionResult> PharmacyVerify(int id, [FromBody] HospitalRxVerifyInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _pharmacy.VerifyAsync(ctx, id, input?.Note, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// H145: the quantity to give now per line (absent = all that is owed); the rest stays owed.
		public sealed class HospitalDispenseInput { public Dictionary<int, decimal>? Quantities { get; set; } }

		[HttpPost("Pharmacy/{id:int}/Dispense"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[HospitalRecord(HospitalRecordKind.Dispense, "id")]
		public async Task<IActionResult> PharmacyDispense(int id, [FromBody] HospitalDispenseInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _pharmacy.DispenseAsync(ctx, id, ctx.EmployeeId, ctx.UserId, DateTime.UtcNow, ct, input?.Quantities));
		}

		[HttpPost("Pharmacy/Settings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> PharmacySettings([FromBody] HospitalPharmacySettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _pharmacy.SaveSettingsAsync(ctx, input?.WarehouseId, input?.NearExpiryDays ?? 60, ct, input?.QuarantineWarehouseId, input?.VerbalOrders, input?.VerbalSignHours, input?.LateReasonOn, input?.LateReasonMinutes, input?.BagHangHours, input?.InfusionFillWholeBags, input?.WardAsksNextBag,
				input?.DischargeReturnsDeliveries, input?.CrossAllergy));
		}
	}
}
