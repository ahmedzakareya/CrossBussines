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
	// HOSPITAL — H16: the dental practice. The chair day (the dentistry landing page), lab cases, and recall &
	// sterilisation. Every rule is HospitalDentalPracticeService's. Built from the request's services like
	// H11–H15, so Program.cs and the shared constructor are untouched. Wall-clock times are the facility's.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalVisitMoveInput { public string To { get; set; } = ""; }
		public sealed class HospitalLabCaseMoveInput { public string To { get; set; } = ""; public string? Fault { get; set; } public string? Reason { get; set; }
			/// H187: the disinfectant when a conventional impression is sent; the checks the work passed on receipt.
			public string? Disinfectant { get; set; } public List<string>? Qc { get; set; } }
		public sealed class HospitalIndicatorInput { public string Kind { get; set; } = ""; public string Result { get; set; } = ""; }
		public sealed class HospitalKitUseInput { public int PatientId { get; set; } public int? AppointmentId { get; set; } public bool PackIntact { get; set; } }
		public sealed class HospitalSterilReasonInput { public string? Reason { get; set; } }

		private HospitalDentalPracticeService? _practiceSvc;
		private HospitalDentalPracticeService PracticeSvc => _practiceSvc ??= ActivatorUtilities.CreateInstance<HospitalDentalPracticeService>(HttpContext.RequestServices, DentalSvc);

		/// The chair day: every chair's appointments for the day, at the length of their procedures.
		[HttpGet("Dental")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> Dental(DateTime? day, int? branch, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var d = (day ?? DateTime.Now).Date;
			ViewBag.PlanStats = (await DentalSvc.PlansAsync(ctx, DateTime.UtcNow, ct)).Stats;
			ViewBag.AcceptedThisMonth = await AcceptedThisMonthAsync(ctx, ct);
			ViewBag.Procedures = await DentalSvc.ProceduresAsync(ctx, ct);
			ViewBag.StandardPresent = await DentalSvc.StandardPresentAsync(ctx, ct);   // dental phase 1c
			ViewBag.Dentists = await DentalSvc.DentistsAsync(ctx, ct);
			var allChairs = await PracticeSvc.ChairsAsync(ctx, false, ct);
			ViewBag.AllChairs = allChairs;
			// dental phase 3i: the board of one branch (the user's own by default) once chairs stand in branches
			var withChairs = allChairs.Where(c => c.IsActive && c.BranchId != null).Select(c => c.BranchId!.Value).Distinct().ToList();
			int? board = HospitalDentalBranchRules.Board(branch, ctx.BranchId, withChairs);
			ViewBag.Branches = await HospitalDentalBranchRules.OptionsAsync(_db, ctx.CompanyId, ct);
			ViewBag.BranchesWithChairs = withChairs;
			ViewBag.Board = board;
			ViewBag.CanBook = await _access.CanAsync(ctx, HospitalActions.Book, null, ct);
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);   // dental phase 1: the visit note
			if (ViewBag.CanManage == true)   // dental phase 1: how many of the dental note templates are not laid in yet
			{
				var noteCodes = HospitalDentalNotePack.Templates.Select(t => t.Code).ToList();
				ViewBag.NotePackMissing = noteCodes.Count - await _db.Set<HospitalClinicalTemplate>().AsNoTracking().CountAsync(t => t.CompanyId == ctx.CompanyId && noteCodes.Contains(t.Code), ct);
			}
			if (ViewBag.CanManage == true)   // dental phase 0b: the consumables card — the store and each procedure's kit
			{
				ViewBag.DentalStore = await DentalKitSvc.StoreAsync(ctx, ct);
				ViewBag.ProcedureKits = await DentalKitSvc.ProcedureKitsAsync(ctx, ct);
				ViewBag.KitItems = await KitSvc.KitItemsAsync(ctx, ct);
				ViewBag.Stores = await _db.Warehouses.AsNoTracking().Where(w => w.CompanyID == ctx.CompanyId && w.IsActive).OrderBy(w => w.Code)
					.Select(w => new HospitalChoice(w.ID, w.Name, w.NameEn, w.Code)).ToListAsync(ct);
			}
			return View(await PracticeSvc.DayAsync(ctx, d, DateTime.Now, ct, board));
		}

		/// The value of the work patients accepted this month (the plans' own figure, for the chair day's tile).
		private async Task<(decimal Accepted, decimal Presented, string? Currency, int Decimals)> AcceptedThisMonthAsync(BusinessContext ctx, CancellationToken ct)
		{
			var (rows, stats) = await DentalSvc.PlansAsync(ctx, DateTime.UtcNow, ct);
			var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
			var mine = rows.Where(r => r.Plan.CreatedAt >= month && r.Currency == stats.Currency).ToList();
			decimal presented = mine.Sum(r => r.Quote.Gross);
			decimal accepted = 0;
			foreach (var r in mine.Where(r => r.State is "Accepted" or "Partial"))
			{
				var v = await DentalSvc.PlanAsync(ctx, r.Plan.ID, DateTime.UtcNow, ct);
				accepted += v?.Phases.Where(p => p.Phase.Decision == HospitalDentalDecision.Accepted).SelectMany(p => p.Lines).Sum(l => l.Line.Fee) ?? 0;
			}
			return (accepted, presented, stats.Currency, stats.Decimals);
		}

		/// Dental phase 1c: load the ticked procedures of the standard dental catalogue, each at the clinic's price.
		[HttpPost("Dental/StandardProcedures"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> DentalLoadStandard([FromBody] List<HospitalStandardDentalPick>? picks, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DentalSvc.LoadStandardProceduresAsync(ctx, picks, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Chair"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a dental chair")]
		public async Task<IActionResult> DentalSaveChair([FromBody] HospitalChairInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var r = await PracticeSvc.SaveChairAsync(ctx, input, ct);
			// dental phase 3i: a refusal is shown under the control it is about
			if (!r.Ok && HospitalDentalBranchRules.ChairField(r.Error) is { Length: > 0 } field) return Json(new { ok = false, error = _t[r.Error!].Value, field });
			return Result(r);
		}

		[HttpPost("Dental/Book"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId", Also = new[] { HospitalRecordKind.DentalLine + ":input.PlanLineId" })]
		public async Task<IActionResult> DentalBook([FromBody] HospitalChairBookingInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.BookAsync(ctx, input, ctx.EmployeeId, DateTime.Now, ct));
		}

		[HttpPost("Dental/Visit/{id:int}/Move"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		[HospitalRecord(HospitalRecordKind.Appointment, "id")]
		public async Task<IActionResult> DentalVisitMove(int id, [FromBody] HospitalVisitMoveInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.MoveAsync(ctx, id, input.To, ctx.EmployeeId, DateTime.Now, ct));
		}

		/// A patient's coming chair appointments (the lab prescription's fit appointment picker).
		[HttpGet("Dental/Patient/{patientId:int}/Visits")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Patient, "patientId")]
		public async Task<IActionResult> DentalPatientVisits(int patientId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var today = DateTime.Now.Date;
			var rows = await (from v in _db.Set<HospitalDentalVisit>().AsNoTracking()
							  join a in _db.HospitalAppointments.AsNoTracking() on v.AppointmentId equals a.ID
							  join c in _db.Set<HospitalDentalChair>().AsNoTracking() on v.ChairId equals c.ID
							  where v.CompanyId == ctx.CompanyId && a.PatientId == patientId && a.AppointmentDate >= today && a.Status == HospitalAppointmentStatus.Booked
							  orderby a.AppointmentDate, a.StartMinute
							  select new { a.ID, a.AppointmentDate, a.StartMinute, c.Name, c.NameEn }).Take(20).ToListAsync(ct);
			return Json(new { ok = true, results = rows.Select(r => new { id = r.ID, text = r.AppointmentDate.ToString("yyyy-MM-dd") + " " + HospitalUi.Clock(r.StartMinute) + " · " + DisplayName.Of(r.Name, r.NameEn) }) });
		}

		// ---------------- lab ----------------

		[HttpGet("Dental/Lab")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DentalLab(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			ViewBag.Stats = await PracticeSvc.LabStatsAsync(ctx, DateTime.Now.Date, ct);
			ViewBag.Performance = await PracticeSvc.LabPerformanceAsync(ctx, DateTime.Now.Date, ct);   // H187
			ViewBag.Labs = await PracticeSvc.LabsAsync(ctx, ct);
			ViewBag.Facility = await _pricing.FacilityCurrencyAsync(ctx, ct);
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			ViewBag.CanMove = ViewBag.CanConsult == true || await _access.CanAsync(ctx, HospitalActions.Book, null, ct);
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.CanBill = ViewBag.CanManage == true || await _access.CanAsync(ctx, HospitalActions.Bill, null, ct);   // dental phase 0a
			if (ViewBag.CanManage == true) ViewBag.Vendors = await PracticeSvc.LabVendorsAsync(ctx, ct);
			return View(await PracticeSvc.CasesAsync(ctx, DateTime.Now, ct));
		}

		[HttpPost("Dental/Labs"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a dental laboratory (a supplier)")]
		public async Task<IActionResult> DentalSaveLab([FromBody] HospitalDentalLabInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.SaveLabAsync(ctx, input, ct));
		}

		[HttpPost("Dental/LabCase"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId", Also = new[] { HospitalRecordKind.DentalLine + ":input.PlanLineId" })]
		public async Task<IActionResult> DentalCreateCase([FromBody] HospitalLabCaseInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.CreateCaseAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// `read` at the door; the service asks `consult` or `book` (the desk receives a case from the courier).
		[HttpPost("Dental/LabCase/{id:int}/Move"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.DentalLabCase, "id")]
		public async Task<IActionResult> DentalMoveCase(int id, [FromBody] HospitalLabCaseMoveInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.MoveCaseAsync(ctx, id, input.To, input.Fault, input.Reason, DateTime.UtcNow, ct, input.Disinfectant, input.Qc, ctx.EmployeeId));
		}

		/// Dental phase 0a: bill a received case whose lab was not linked (or the account not mapped) when it arrived.
		/// `read` at the door; the service asks `bill` or `manage`.
		[HttpPost("Dental/LabCase/{id:int}/Bill"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.DentalLabCase, "id")]
		public async Task<IActionResult> DentalBillCase(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.BillCaseAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		// ---------------- recall & sterilisation ----------------

		[HttpGet("Dental/Recall")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DentalRecall(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var (rows, stats) = await PracticeSvc.RecallsAsync(ctx, DateTime.Now.Date, ct);
			ViewBag.Stats = stats;
			ViewBag.Cycles = await PracticeSvc.CyclesAsync(ctx, ct);
			ViewBag.SterilRecalls = await PracticeSvc.SterilRecallsAsync(ctx, DateTime.UtcNow, ct);   // H169
			ViewBag.CanBook = await _access.CanAsync(ctx, HospitalActions.Book, null, ct);
			ViewBag.CanConsult = await _access.CanAsync(ctx, HospitalActions.Consult, null, ct);
			return View(rows);
		}

		[HttpPost("Dental/Recall/{id:int}/Contact"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		[HospitalRecord(HospitalRecordKind.DentalRecall, "id")]
		public async Task<IActionResult> DentalRecallContact(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.RecallContactAsync(ctx, id, DateTime.UtcNow, ct));
		}

		// dental phase 3: the recall message (one patient, or every recall due for it)
		private HospitalDentalRecallSmsService? _recallSms;
		private HospitalDentalRecallSmsService RecallSmsSvc => _recallSms ??= ActivatorUtilities.CreateInstance<HospitalDentalRecallSmsService>(HttpContext.RequestServices);

		[HttpPost("Dental/Recall/{id:int}/Message"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		[HospitalRecord(HospitalRecordKind.DentalRecall, "id")]
		public async Task<IActionResult> DentalRecallMessage(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await RecallSmsSvc.SendAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct));
		}

		[HttpPost("Dental/Recall/Messages"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		public async Task<IActionResult> DentalRecallMessages(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var run = await RecallSmsSvc.SendAllAsync(ctx, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now.Date, ct);
			if (run == null) return StatusCode(403, new { ok = false, code = "forbidden" });
			return Json(new { ok = true, queued = run.Queued, skipped = run.Skipped, already = run.Already, off = run.Off });
		}

		// dental phase 3g: the SMS telling the patient the care instructions of a session wait in the portal
		[HttpPost("Dental/Session/{id:int}/AfterCare"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Book)]
		[HospitalRecord(HospitalRecordKind.DentalSession, "id")]
		public async Task<IActionResult> DentalAfterCareMessage(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ActivatorUtilities.CreateInstance<HospitalDentalAfterCareService>(HttpContext.RequestServices).SendAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Steril"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		public async Task<IActionResult> DentalCreateCycle([FromBody] HospitalSterilCycleInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.CreateCycleAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, DateTime.Now, ct));
		}

		[HttpPost("Dental/Steril/{id:int}/Indicator"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation cycle")]
		public async Task<IActionResult> DentalIndicator(int id, [FromBody] HospitalIndicatorInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.RecordIndicatorAsync(ctx, id, input.Kind, input.Result, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Steril/{id:int}/Use"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId", Also = new[] { HospitalRecordKind.Appointment + ":input.AppointmentId" })]
		public async Task<IActionResult> DentalUseKit(int id, [FromBody] HospitalKitUseInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.UseKitAsync(ctx, id, input.PatientId, input.AppointmentId, input.PackIntact, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		// H169: the physical record of a run, its release by a person, a recall by hand, and the recall follow-up.
		[HttpPost("Dental/Steril/{id:int}/Physical"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation cycle")]
		public async Task<IActionResult> DentalSterilPhysical(int id, [FromBody] HospitalSterilPhysicalInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.RecordPhysicalAsync(ctx, id, input, ct));
		}

		[HttpPost("Dental/Steril/{id:int}/Release"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation cycle")]
		public async Task<IActionResult> DentalSterilRelease(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.ReleaseAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Steril/{id:int}/Recall"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation cycle")]
		public async Task<IActionResult> DentalSterilRecall(int id, [FromBody] HospitalSterilReasonInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.RecallCycleAsync(ctx, id, input.Reason, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Steril/Recalls/{id:int}/Notified"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation recall")]
		public async Task<IActionResult> DentalSterilRecallNotified(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.SterilRecallNotifyAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/Steril/Recalls/{id:int}/Close"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[NotAPatientRecord("a dental sterilisation recall")]
		public async Task<IActionResult> DentalSterilRecallClose(int id, [FromBody] HospitalSterilReasonInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PracticeSvc.SterilRecallCloseAsync(ctx, id, input.Reason, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
