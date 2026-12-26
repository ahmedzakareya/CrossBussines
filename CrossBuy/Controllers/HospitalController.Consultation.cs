using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — H5: the doctor's worklist and the consultation (SOAP note, vitals, diagnoses,
	// prescription, follow-up). Every rule is HospitalConsultationService's.
	// ==========================================================================================
	public partial class HospitalController
	{
		[HttpGet("Worklist")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> Worklist(int? doctor, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var doctors = await _outpatient.PractitionersAsync(ctx, ct);
			var today = ClinicToday();
			// Whose list: the one asked for, else the signed-in doctor's own, else the first doctor working today (H26: by his schedule).
			var sch = await HospitalScheduleLoader.LoadAsync(_db, ctx.CompanyId, doctors.Select(d => d.Row).ToList(), today, today, ct);
			var chosen = doctors.FirstOrDefault(d => d.Row.ID == doctor)
				?? doctors.FirstOrDefault(d => d.Row.EmployeeId != null && d.Row.EmployeeId == ctx.EmployeeId)
				?? doctors.FirstOrDefault(d => sch[d.Row.ID].WorksOn(today))
				?? doctors.FirstOrDefault();
			ViewBag.Doctors = doctors;
			ViewBag.Doctor = chosen;
			ViewBag.Today = today;
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			// newest appointment first (owner: «اعرض فيها القائمة تنازلي»); the view keeps each row's queue number
			var rows = chosen == null ? new List<HospitalWorklistRow>() : (await _consult.WorklistAsync(ctx, _outpatient, chosen.Row.ID, today, ct))
				.OrderByDescending(r => r.Appointment.StartMinute).ThenByDescending(r => r.Appointment.Id).ToList();
			return View(rows);
		}

		[HttpPost("Consult/Open/{appointmentId:int}"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Appointment, "appointmentId")]
		public async Task<IActionResult> OpenConsultation(int appointmentId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _consult.OpenAsync(ctx, appointmentId, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpGet("Consult/{id:int}")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> Consult(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var enc = await _consult.GetAsync(ctx, id, ct);
			if (enc == null) return NotFound();
			var patient = await _patients.OpenAsync(ctx, enc.Encounter.PatientId, ctx.EmployeeId, ct);   // reading a visit opens the file: logged
			if (patient == null) return NotFound();
			Chrome();
			ViewBag.Patient = patient;
			ViewBag.Doctor = await _outpatient.PractitionerAsync(ctx, enc.Encounter.PractitionerId, ct);
			ViewBag.Departments = await _outpatient.DepartmentsAsync(ctx, ct);
			ViewBag.CanEdit = enc.Encounter.Status == HospitalEncounterStatus.Draft && await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			ViewBag.CodeCount = await _consult.CodeCountAsync(ctx, ct);
			ViewBag.Lab = await _lab.HistoryAsync(ctx, patient.ID, true, ct);
			ViewBag.Rad = await _rad.HistoryAsync(ctx, patient.ID, true, ct);
			ViewBag.Formulary = await _pharmacy.MedicinesAsync(ctx, ct);   // H272: medicines only, never a glove or a kit
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			// At a glance: the patient's earlier visits, newest first, without this one.
			ViewBag.History = (await _consult.PatientEncountersAsync(ctx, patient.ID, ct)).Where(e => e.Id != id).Take(5).ToList();
			ViewBag.Doctors = (await _outpatient.PractitionersAsync(ctx, ct)).ToDictionary(d => d.Row.ID);
			ViewBag.Addenda = await AddendaSvc.BlockAsync(ctx, CrossBuy.Models.Context.Hospital.HospitalAddendumSubject.Encounter, id, ct);   // H177
			// H272aq: the orders' cover column said "Cash" for every order, also on a visit the desk verified as insured -
			// it now shows the visit's payer, and which orders that payer approves first
			var aid = enc.Encounter.AppointmentId;
			var cover = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalVisitCoverage>().AsNoTracking()
				.Where(v => v.CompanyId == ctx.CompanyId && v.AppointmentId == aid).OrderByDescending(v => v.ID)
				.Select(v => new { v.Decision, v.PayerId }).FirstOrDefaultAsync(ct);
			if (cover is { Decision: CrossBuy.Models.Context.Hospital.HospitalCoverageDecision.Insured, PayerId: int payerId })
			{
				var py = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalPayer>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == payerId && x.CompanyId == ctx.CompanyId, ct);
				if (py != null) ViewBag.Cover = (Payer: DisplayName.Of(py.Name, py.NameEn), Preauth: HospitalInsuranceRules.PreauthCategories(py.PreauthCategories).ToArray());
			}
			// sg94b: an emergency visit's note gives its orders a priority; with the setting on, a new order on an urgent
			// enough triage level starts as Stat
			var erEsi = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalErVisit>().AsNoTracking().Where(v => v.CompanyId == ctx.CompanyId && v.AppointmentId == aid)
				.Select(v => new { v.Esi }).FirstOrDefaultAsync(ct);
			ViewBag.Emergency = erEsi != null;
			if (erEsi != null)
			{
				var statFrom = await _db.HospitalBillingSettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.ErStatFromEsi).FirstOrDefaultAsync(ct);
				ViewBag.NewOrderPriority = CrossBuy.BL.Hospital.HospitalErOrderRules.DefaultPriority(erEsi.Esi, statFrom);
			}
			return View(enc);
		}

		[HttpPost("Consult/{id:int}/Save"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> SaveConsultation(int id, [FromBody] HospitalEncounterInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var saved = await _consult.SaveDraftAsync(ctx, id, input ?? new(), ctx.EmployeeId, ct);
			if (saved.Ok) await VisitQueuesAsync(ctx, ct);   // sg94b: an emergency visit's Urgent/Stat order reaches the lab or radiology now
			return Result(saved);
		}

		[HttpPost("Consult/{id:int}/Sign"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> SignConsultation(int id, [FromBody] HospitalEncounterInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			// H94: one signature — the visit's specialty forms are checked first and signed with it
			var signed = await VisitSvc.SignAsync(ctx, _consult, id, input ?? new(), UiEnglish, ctx.EmployeeId, DateTime.UtcNow, ct);
			if (signed.Ok) await VisitQueuesAsync(ctx, ct);
			return Result(signed);
		}

		/// The diagnosis picker (select2, as the doctor types a code or a word).
		[HttpGet("DiagnosisCodes/Search")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> SearchDiagnosisCodes(string? q, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var codes = await _consult.SearchCodesAsync(ctx, q, ct);
			return Json(new { ok = true, results = codes.Select(c => new { id = c.Code, text = c.Code + " — " + DisplayName.Of(c.Name, c.NameEn), name = DisplayName.Of(c.Name, c.NameEn) }) });
		}

		[HttpPost("DiagnosisCodes/SeedDefaults"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> SeedDiagnosisCodes(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await _consult.SeedDefaultCodesAsync(ctx, ct));
		}
	}
}
