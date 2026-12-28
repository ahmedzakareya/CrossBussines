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
	// HOSPITAL — H14: the nursing station of a ward. The medication administration record, the inpatient
	// medication orders, nursing tasks and the shift handover. Every rule is HospitalNursingService's.
	// Built from the request's services like H11–H13, so Program.cs and the shared constructor are untouched.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalNursingTaskInput { public int AdmissionId { get; set; } public string? Title { get; set; } public DateTime DueAt { get; set; } }
		public sealed class HospitalHandoverInput { public int WardId { get; set; } public string? Note { get; set; } }
		public sealed class HospitalHandoverAcceptInput { public string? Synthesis { get; set; } }

		private HospitalNursingService? _nursingSvc;
		private HospitalNursingService NursingSvc => _nursingSvc ??= ActivatorUtilities.CreateInstance<HospitalNursingService>(HttpContext.RequestServices);

		[HttpGet("Nursing")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> Nursing(int? ward, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var wards = await NursingSvc.WardsAsync(ctx, ct);
			ViewBag.Wards = wards;
			int? pick = ward ?? wards.FirstOrDefault()?.Id;
			ViewBag.Staff = await NursingSvc.StaffAsync(ctx, ct);
			ViewBag.CanAdmit = await _access.CanAsync(ctx, HospitalActions.Admit, null, ct);
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			ViewBag.CanAskBag = await MedRoutingSvc.CanAskNextBagAsync(ctx, ct);   // SQL-156: the pharmacy's right, or the ward's where the settings allow it
			// SQL-129: a nurse takes a verbal order where the hospital allows it - the order form then opens for her too
			var (verbal, _) = await NursingSvc.VerbalPolicyAsync(ctx, ct);
			ViewBag.CanVerbal = verbal && ViewBag.CanAdmit == true;
			ViewBag.MyEmployeeId = ctx.EmployeeId;
			if (ViewBag.CanVerbal == true) ViewBag.Prescribers = await NursingSvc.PrescribersAsync(ctx, ct);
			// H270: the order picks the pharmacy's medicine (its item: the pack scan at the bedside matches through it)
			if (ViewBag.CanConsult == true || ViewBag.CanVerbal == true) ViewBag.Formulary = await _pharmacy.MedicinesAsync(ctx, ct);   // H272: medicines only, never a glove or a kit
			var board = pick == null ? null : await NursingSvc.BoardAsync(ctx, pick.Value, DateTime.UtcNow, ct);
			// H76: each patient's isolation and the devices in place, beside the name
			if (board != null) ViewBag.Ic = await HospitalInfectionService.BadgesAsync(_db, ctx.CompanyId, board.Patients.Select(p => (p.AdmissionId, p.PatientId)).ToList(), DateTime.UtcNow, ct);
			// D1: each patient's code status, beside the name (the board is also the medication chart)
			if (board != null)
			{
				var codes = new HospitalCodeStatusService(_db);
				ViewBag.Code = await codes.CurrentAsync(ctx.CompanyId, board.Patients.Select(p => p.PatientId), DateTime.UtcNow, ct);
				ViewBag.CodePolicy = await codes.PolicyAsync(ctx.CompanyId, ct);
			}
			// H77: the open consultation requests and the fresh answers
			if (board != null) ViewBag.Cr = await HospitalConsultRequestService.BadgesAsync(_db, ctx.CompanyId, board.Patients.Select(p => p.AdmissionId).ToList(), DateTime.UtcNow, ct);
			// H78: today's fluid balance
			if (board != null) ViewBag.Fb = await HospitalFluidService.BadgesAsync(_db, ctx.CompanyId, board.Patients.Select(p => p.AdmissionId).ToList(), DateTime.UtcNow, ct);
			// H79: active care plans, reviews due and suggestions
			if (board != null) ViewBag.Cp = await HospitalCarePlanService.BadgesAsync(_db, ctx.CompanyId, board.Patients.Select(p => p.AdmissionId).ToList(), DateTime.UtcNow, ct);
			// the English screen reads a stocked medicine's English name (HospitalDrugNames)
			if (board != null) ViewBag.DrugEn = await HospitalDrugNames.EnglishByOrderAsync(_db, ctx.CompanyId, board.Patients.Select(p => p.AdmissionId).ToList(), ct);
			return View(board);
		}

		/// H270: what the scanned wristband and pack name, for the line under each box (read only; the dose itself is
		/// checked again when it is recorded). Spaces around a scan are ignored.
		[HttpGet("Nursing/ScanLook")]
		[HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "orderId")]
		public async Task<IActionResult> NursingScanLook(int orderId, string? wristband, string? pack, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var order = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalMedOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.ID == orderId && o.CompanyId == ctx.CompanyId, ct);
			if (order == null) return NotFound(new { ok = false, code = "not_found" });
			object? wrist = null, packOut = null;
			var w = (wristband ?? "").Trim();
			if (w.Length > 0)
			{
				// a wristband of another restricted file answers by its number only (step 3): the scan says "not this
				// order's patient" without saying who it is
				var mask = await CrossBuy.BL.Hospital.HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.Mrn == w.ToUpper()).Select(x => new { x.ID, x.Mrn, x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
				wrist = p == null ? new { ok = false, text = _t["No patient file has this wristband code"].Value }
					: new { ok = p.ID == order.PatientId, text = string.Format(_t[p.ID == order.PatientId ? "{0} · {1} — this order's patient" : "{0} · {1} — NOT this order's patient"].Value, HospitalUi.LatinDigits(DisplayName.Of(mask.Name(p.ID, p.Name), mask.NameEn(p.ID, p.NameEn))), p.Mrn) };
			}
			var k = (pack ?? "").Trim();
			if (k.Length > 0)
			{
				var itemId = await HospitalBedsideScanLookup.ItemOfAsync(_db, ctx, k, ct);
				var item = itemId == null ? null : await _db.Items.AsNoTracking().Where(i => i.ID == itemId).Select(i => new { i.Name, i.NameEn }).FirstOrDefaultAsync(ct);
				packOut = item == null ? new { ok = false, text = _t["No medicine of the drug list has this code"].Value }
					: new { ok = itemId == order.ItemId, text = string.Format(_t[itemId == order.ItemId ? "{0} — the ordered medicine" : "{0} — NOT the ordered medicine"].Value, HospitalUi.LatinDigits(DisplayName.Of(item.Name, item.NameEn))) };
			}
			return Json(new { ok = true, wristband = wrist, pack = packOut });
		}

		[HttpPost("Nursing/Order"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Admission, "input.AdmissionId")]
		public async Task<IActionResult> NursingOrder([FromBody] HospitalMedOrderInput input, CancellationToken ct = default)
		{
			if (input != null) { input.Mode = null; input.PrescriberEmployeeId = null; input.ReadBack = false; }   // the doctor's own order
			return await PlaceMedOrderAsync(input, ct);
		}

		/// SQL-129: a verbal or telephone order, taken by a nurse from the doctor named on it and read back; the doctor signs it later.
		[HttpPost("Nursing/VerbalOrder"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Admission, "input.AdmissionId")]
		public async Task<IActionResult> NursingVerbalOrder([FromBody] HospitalMedOrderInput input, CancellationToken ct = default)
		{
			if (input != null && input.Mode == null) return Result(HospitalResult.Fail(HospitalVerbalOrderRules.ChooseMode));
			return await PlaceMedOrderAsync(input, ct);
		}

		/// SQL-129: the doctor who gave a verbal order signs it.
		[HttpPost("Nursing/Order/{id:int}/Sign"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "id")]
		public async Task<IActionResult> NursingSignOrder(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.SignOrderAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// The order's path, the doctor's and the verbal one alike: the pharmacy's list, the safety alerts, then the order.
		/// sg93: `erVisitId` - an emergency visit's order, checked against the visit's own running orders and patient.
		private async Task<IActionResult> PlaceMedOrderAsync(HospitalMedOrderInput? input, CancellationToken ct, int? erVisitId = null)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			// H270: the ward orders from the pharmacy's list; a drug outside it (the patient's own medicine) is an explicit
			// choice with its reason, never typed words the search did not find
			if (input.ItemId is int pick && !(await _pharmacy.MedicineItemIdsAsync(ctx, ct)).Contains(pick)) return Result(HospitalResult.Fail("Choose a medicine of the pharmacy's list"));
			if (input.ItemId == null && string.IsNullOrWhiteSpace(input.Note)) return Result(HospitalResult.Fail("A drug outside the pharmacy's list needs its reason"));
			var alerts = await DrugSafetySvc.CheckOrderAsync(ctx, input.AdmissionId, input.Drug ?? "", input.Dose, input.Route, input.Hours, input.AsNeeded, ct, itemId: input.ItemId, erVisitId: erVisitId);
			bool stops = alerts.Any(a => a.Blocks), seen = alerts.Any(a => a.Acknowledge);
			// sg110: a stopping alert needs its reason, a caution to be read needs the tick - both shown in the form, before the save
			if (HospitalDrugSafetyService.Unanswered(alerts, input.OverrideReason, input.Acknowledged) is string asks)
				return Json(new { ok = false, code = asks, error = _t[asks == HospitalDrugSafetyService.NeedsReason ? "This order meets a safety alert" : HospitalDrugSafetyService.TickRefusal].Value,
					alerts = alerts.Where(a => a.Blocks || a.Acknowledge).Select(AlertJson) });
			var placed = await NursingSvc.AddOrderAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct, erVisitId);
			if (!placed.Ok || alerts.Count == 0) return Result(placed);
			if (stops || seen)
			{
				// the order just placed names its patient and its owner (a stay, or sg93's emergency visit: no admission)
				var owner = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(_db.Set<HospitalMedOrder>().Where(o => o.ID == placed.Id!.Value && o.CompanyId == ctx.CompanyId).Select(o => new { o.PatientId, o.AdmissionId }), ct);
				if (stops) await DrugSafetySvc.RecordOverridesAsync(ctx, owner.PatientId, owner.AdmissionId, "MedOrder", placed.Id!.Value, alerts, input.OverrideReason!, ctx.EmployeeId, DateTime.UtcNow, ct);
				if (seen) await DrugSafetySvc.RecordAcknowledgedAsync(ctx, owner.PatientId, owner.AdmissionId, "MedOrder", placed.Id!.Value, alerts, ctx.EmployeeId, DateTime.UtcNow, ct);
			}
			return Json(new { ok = true, id = placed.Id, warnings = alerts.Where(a => !a.Blocks && !a.Acknowledge).Select(AlertJson) });
		}

		[HttpPost("Nursing/Order/{id:int}/Stop"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "id")]
		public async Task<IActionResult> NursingStopOrder(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.StopOrderAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nursing/Record"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> NursingRecord([FromBody] HospitalMarInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.RecordAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// The station asks the pharmacy for an infusion's next bag: one urgent delivery. SQL-156: the right is checked in the
		/// service (the pharmacy's, or the ward's where the pharmacy settings allow it), as a delivery step checks its own.
		[HttpPost("Nursing/NextBag"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> NursingNextBag([FromBody] HospitalNextBagInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MedRoutingSvc.NextBagAsync(ctx, input.OrderId, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-149: the nurse records a continuous infusion's actual end.
		[HttpPost("Nursing/EndInfusion"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> NursingEndInfusion([FromBody] HospitalInfusionEndInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.EndInfusionAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-150: the nurse pauses a running infusion (the same bag stays up), and resumes it at the bedside.
		[HttpPost("Nursing/PauseInfusion"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> NursingPauseInfusion([FromBody] HospitalInfusionPauseInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.PauseInfusionAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nursing/ResumeInfusion"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> NursingResumeInfusion([FromBody] HospitalInfusionResumeInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.ResumeInfusionAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nursing/Task"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Admission, "input.AdmissionId")]
		public async Task<IActionResult> NursingTask([FromBody] HospitalNursingTaskInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			// the form's time is the ward's clock
			return Result(await NursingSvc.AddTaskAsync(ctx, input.AdmissionId, input.Title, HospitalNursingService.WardToUtc(input.DueAt), ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nursing/Task/{id:int}/Done"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.NursingTask, "id")]
		public async Task<IActionResult> NursingTaskDone(int id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] HospitalTaskDoneInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			// sg32: an early-warning task with an unanswered alert is ticked with what was done (input.Note)
			return Result(await NursingSvc.DoneTaskAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct, input?.Note));
		}

		[HttpPost("Nursing/Handover"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		public async Task<IActionResult> NursingHandover([FromBody] HospitalHandoverInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.SaveHandoverAsync(ctx, input.WardId, input.Note, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-131: the outgoing nurse writes one patient's structured handover (I-PASS).
		[HttpPost("Nursing/PatientHandover"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Admission, "input.AdmissionId")]
		public async Task<IActionResult> NursingPatientHandover([FromBody] HospitalPatientHandoverInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.SavePatientHandoverAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-131: a nurse of the next shift accepts it, saying back what they took over.
		[HttpPost("Nursing/PatientHandover/{id:int}/Accept"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.PatientHandover, "id")]
		public async Task<IActionResult> NursingAcceptHandover(int id, [FromBody] HospitalHandoverAcceptInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await NursingSvc.AcceptPatientHandoverAsync(ctx, id, input?.Synthesis, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
