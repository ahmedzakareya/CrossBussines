using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H16 — the dental practice: the chair day, lab cases, recall and sterilisation.
	//
	//   · A chair booking (`book`) is an H4 appointment (HospitalOutpatientService.BookAsync keeps every H4 rule:
	//     the dentist's days and slots, the licence, the patient's own clash) plus its dental visit. Here: the
	//     chair is free for the whole chair time of the procedure, and so is the dentist.
	//   · The flow (`book`) is H4's (MoveAsync), except "in the chair": a dentist works two chairs, so the
	//     limit is one patient per CHAIR. A finished preventive visit moves the patient's recall on.
	//   · Lab cases (`consult` prescribes; `consult` or `book` moves them): the pipeline of HospitalDentalPracticeRules.
	//   · Recall (`book`): a contact attempt is recorded; the booking itself is a chair booking.
	//   · Sterilisation (`consult`): cycles, their indicators, and the kits used on patients from them.
	//   · Nothing is billed or posted here, and no job runs. Wired through HospitalDentalOpsModel.Configure.
	// ==========================================================================================

	public sealed class HospitalChairInput
	{
		public int? Id { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public int? PractitionerId { get; set; }
		public int SortOrder { get; set; }
		public bool IsActive { get; set; } = true;
		/// Dental phase 3i: the branch it stands in; null = the facility's own.
		public int? BranchId { get; set; }
	}

	public sealed class HospitalChairBookingInput
	{
		public int PatientId { get; set; }
		public int ChairId { get; set; }
		public int PractitionerId { get; set; }
		public DateTime Date { get; set; }
		public int StartMinute { get; set; }
		public int? ServiceId { get; set; }
		public int? Tooth { get; set; }
		public int? PlanLineId { get; set; }
		public int? LabCaseId { get; set; }
		public string? Note { get; set; }
		/// H28: a portal request keeps its visit type (a follow-up stays one); the chair schedule books a new visit.
		public string? VisitType { get; set; }
	}

	public sealed class HospitalDentalLabInput
	{
		public int? Id { get; set; }
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string? Phone { get; set; }
		public bool IsActive { get; set; } = true;
		/// Dental phase 0a: the supplier the lab bills as.
		public int? VendorId { get; set; }
	}

	public sealed class HospitalLabCaseInput
	{
		public int PatientId { get; set; }
		public int LabId { get; set; }
		public string? Teeth { get; set; }
		public string CaseType { get; set; } = "Crown";
		public string Material { get; set; } = "";
		public string? Shade { get; set; }
		public DateTime DueDate { get; set; }
		public int? FitAppointmentId { get; set; }
		public int? PlanLineId { get; set; }
		public decimal Cost { get; set; }
		/// H187: Digital or Conventional.
		public string? ImpressionKind { get; set; }
	}

	public sealed class HospitalSterilCycleInput
	{
		public string Unit { get; set; } = "";
		public string Load { get; set; } = "";
		public DateTime? RunAt { get; set; }
		/// H169: the load holds implantable items — its biological indicator must pass before release.
		public bool ImplantLoad { get; set; }
	}

	/// H169: the physical record of a run.
	public sealed class HospitalSterilPhysicalInput
	{
		public int? ExposureMinutes { get; set; }
		public decimal? TemperatureC { get; set; }
		public decimal? PressureKpa { get; set; }
		public bool? Ok { get; set; }
	}

	/// H169: a patient a recalled cycle's kit reached, for infection control.
	public sealed record HospitalSterilRecallRow(HospitalSterilRecall Recall, string CycleNo, string? RecallReason, string PatientName, string PatientNameEn, string Mrn, string? Phone, string? Photo, DateTime UsedAt);

	public sealed record HospitalChairSlot(HospitalAppointment Appointment, HospitalDentalVisit Visit, string PatientName, string PatientNameEn, string Mrn, string? PatientPhoto,
		string? Procedure, string? ProcedureEn, string? LabCaseNo, bool LabAtRisk);

	public sealed record HospitalChairColumn(HospitalDentalChair Chair, HospitalDentist? Person, IReadOnlyList<HospitalChairSlot> Slots);

	public sealed record HospitalChairDay(DateTime Day, IReadOnlyList<HospitalChairColumn> Chairs, int Appointments, int? Occupancy, IReadOnlyList<HospitalLabCaseRow> LabAtRisk);

	public sealed record HospitalLabCaseRow(HospitalDentalLabCase Case, string PatientName, string PatientNameEn, string Mrn, string? PatientPhoto, string Lab, string LabEn, DateTime? FitAt, bool AtRisk, string? BillNo = null);

	public sealed record HospitalDentalLabStats(int Open, decimal? OnTimeRate, decimal? RemakeRate, decimal? RemakeLabShare, decimal CostThisMonth, decimal Unbilled = 0, int UnbilledCases = 0);

	public sealed record HospitalRecallRow(HospitalDentalRecall Recall, string PatientName, string PatientNameEn, string Mrn, string? Phone, string? Photo, DateTime? NextVisit, string State);

	public sealed record HospitalSterilRow(HospitalSterilisationCycle Cycle, int Used, string? Operator, string? OperatorEn, string? OperatorPhoto, IReadOnlyList<string> UsedOn, string? ReleasedBy = null);

	public sealed record HospitalRecallStats(int? PreBookedRate, int DueThisMonth, int Overdue, int FailedCycles);

	public sealed class HospitalDentalPracticeService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalOutpatientService _outpatient;
		private readonly HospitalDentalService _dental;
		private readonly IPayableService? _payables;

		public HospitalDentalPracticeService(CrossDbContext db, IHospitalAccessService access, HospitalOutpatientService outpatient, HospitalDentalService dental, IPayableService? payables = null)
		{ _db = db; _access = access; _outpatient = outpatient; _dental = dental; _payables = payables; }

		public const string ConcurrentChange = HospitalInsuranceService.ConcurrentChange;
		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];
		private IQueryable<HospitalDentalChair> Chairs(BusinessContext ctx) => _db.Set<HospitalDentalChair>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDentalVisit> Visits(BusinessContext ctx) => _db.Set<HospitalDentalVisit>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDentalLabCase> Cases(BusinessContext ctx) => _db.Set<HospitalDentalLabCase>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDentalRecall> Recalls(BusinessContext ctx) => _db.Set<HospitalDentalRecall>().Where(x => x.CompanyId == ctx.CompanyId);
		/// H193: the one sterilisation register (the central unit's), not a dental copy.
		private IQueryable<HospitalSterilisationCycle> Cycles(BusinessContext ctx) => _db.Set<HospitalSterilisationCycle>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalAppointment> Appts(BusinessContext ctx) => _db.HospitalAppointments.Where(a => a.CompanyId == ctx.CompanyId);

		private async Task<HospitalResult> SaveAsync(CancellationToken ct, int? id = null)
		{
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(id);
		}

		// ====================================================================================
		// CHAIRS
		// ====================================================================================

		public async Task<IReadOnlyList<HospitalDentalChair>> ChairsAsync(BusinessContext ctx, bool activeOnly, CancellationToken ct = default) =>
			await Chairs(ctx).AsNoTracking().Where(c => !activeOnly || c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Code).ToListAsync(ct);

		public async Task<HospitalResult> SaveChairAsync(BusinessContext ctx, HospitalChairInput input, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			var code = HospitalDrugSafetyRules.NormalizeDigits(input.Code).Trim().ToUpperInvariant();
			if (code.Length is 0 or > 20) return HospitalResult.Fail("Enter a code of up to 20 characters");
			if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.NameEn)) return HospitalResult.Fail("Enter the name in both languages");
			if (input.PractitionerId is int pid && !await _db.HospitalPractitioners.AnyAsync(d => d.ID == pid && d.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (input.BranchId is int bid && !await _db.Branches.AnyAsync(b => b.ID == bid && b.CompanyID == ctx.CompanyId, ct)) return HospitalResult.Fail(HospitalDentalBranchRules.NotABranch);
			int self = input.Id ?? 0;
			if (await Chairs(ctx).AnyAsync(c => c.Code == code && c.ID != self, ct)) return HospitalResult.Fail("Another chair uses this code");
			HospitalDentalChair? c;
			if (input.Id is int id) { c = await Chairs(ctx).FirstOrDefaultAsync(x => x.ID == id, ct); if (c == null) return HospitalResult.Fail("not_found"); }
			else { c = new HospitalDentalChair { CompanyId = ctx.CompanyId }; _db.Add(c); }
			c.Code = code; c.Name = HospitalDrugSafetyRules.NormalizeDigits(input.Name).Trim(); c.NameEn = HospitalDrugSafetyRules.NormalizeDigits(input.NameEn).Trim(); c.PractitionerId = input.PractitionerId; c.SortOrder = input.SortOrder; c.IsActive = input.IsActive; c.BranchId = input.BranchId;   // names keep Western digits: «كرسي ٥» showed as «كرسي 0» on the board
			{ var saved = await SaveAsync(ct); return saved.Ok ? HospitalResult.Success(c.ID) : saved; }   // the id exists only after the save
		}

		/// Dental phase 3i: branchId = the branch whose board it is (its own chairs and the facility's); null = every chair.
		public async Task<HospitalChairDay> DayAsync(BusinessContext ctx, DateTime day, DateTime nowLocal, CancellationToken ct = default, int? branchId = null)
		{
			day = day.Date;
			var chairs = (await ChairsAsync(ctx, true, ct)).Where(c => HospitalDentalBranchRules.Shows(c.BranchId, branchId)).ToList();
			var people = await _dental.DentistsAsync(ctx, ct);
			var q = from v in Visits(ctx).AsNoTracking()
					join a in Appts(ctx).AsNoTracking() on v.AppointmentId equals a.ID
					join p in _db.HospitalPatients.AsNoTracking() on a.PatientId equals p.ID
					join s0 in _db.HospitalServices.AsNoTracking() on v.ServiceId equals s0.ID into ss
					from s in ss.DefaultIfEmpty()
					join l0 in Cases(ctx).AsNoTracking() on v.LabCaseId equals l0.ID into ls
					from l in ls.DefaultIfEmpty()
					where a.AppointmentDate == day && a.Status != HospitalAppointmentStatus.Cancelled
					select new { v, a, p.Name, p.NameEn, p.Mrn, p.PhotoPath, SName = s == null ? null : s.Name, SNameEn = s == null ? null : s.NameEn, LabNo = l == null ? null : l.CaseNo, LabStage = l == null ? null : l.Stage };
			var rows = await q.ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var cols = chairs.Select(c => new HospitalChairColumn(c, people.FirstOrDefault(x => x.Id == c.PractitionerId),
				rows.Where(r => r.v.ChairId == c.ID).OrderBy(r => r.a.StartMinute).Select(r => new HospitalChairSlot(r.a, r.v, mask.Name(r.a.PatientId, r.Name), mask.NameEn(r.a.PatientId, r.NameEn!), r.Mrn, mask.Detail(r.a.PatientId, r.PhotoPath), r.SName, r.SNameEn, r.LabNo,
					r.LabStage != null && HospitalDentalPracticeRules.AtRisk(r.LabStage, r.a.AppointmentDate.AddMinutes(r.a.StartMinute), nowLocal))).ToList())).ToList();
			int booked = rows.Where(r => chairs.Any(c => c.ID == r.v.ChairId)).Sum(r => r.a.DurationMinutes);
			var risky = (await CasesAsync(ctx, nowLocal, ct)).Where(c => c.AtRisk).ToList();
			return new HospitalChairDay(day, cols, cols.Sum(c => c.Slots.Count), HospitalDentalPracticeRules.Occupancy(booked, chairs.Count), risky);
		}

		/// A chair booking: the H4 appointment (every H4 rule), then its chair time and its dental visit.
		public async Task<HospitalResult> BookAsync(BusinessContext ctx, HospitalChairBookingInput input, int? employeeId, DateTime today, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Book, ct)) return HospitalResult.Fail("forbidden");
			var chair = await Chairs(ctx).AsNoTracking().FirstOrDefaultAsync(c => c.ID == input.ChairId && c.IsActive, ct);
			if (chair == null) return HospitalResult.Fail("not_found");
			int minutes = HospitalDentalPracticeRules.DefaultMinutes;
			if (input.ServiceId is int sid)
			{
				var proc = await _dental.ProcedureOfAsync(ctx, sid, ct);
				if (proc == null) return HospitalResult.Fail("not_found");
				minutes = proc.Minutes;
			}
			if (input.Tooth is int t && !HospitalDentalRules.IsTooth(t)) return HospitalResult.Fail("Choose the tooth");
			if (input.LabCaseId is int lc && !await Cases(ctx).AnyAsync(c => c.ID == lc && c.PatientId == input.PatientId, ct)) return HospitalResult.Fail("not_found");
			var day = input.Date.Date;
			// the chair and the dentist are free for the whole chair time
			var same = await (from v in Visits(ctx) join a in Appts(ctx) on v.AppointmentId equals a.ID
							  where a.AppointmentDate == day && a.Status != HospitalAppointmentStatus.Cancelled && a.Status != HospitalAppointmentStatus.NoShow
							  select new { v.ChairId, a.PractitionerId, a.StartMinute, a.DurationMinutes }).ToListAsync(ct);
			if (same.Any(x => x.ChairId == chair.ID && HospitalDentalPracticeRules.Overlaps(input.StartMinute, minutes, x.StartMinute, x.DurationMinutes)))
				return HospitalResult.Fail("The chair is taken at that time");
			if (same.Any(x => x.PractitionerId == input.PractitionerId && HospitalDentalPracticeRules.Overlaps(input.StartMinute, minutes, x.StartMinute, x.DurationMinutes)))
				return HospitalResult.Fail("The dentist is with another patient at that time");

			// own-or-join: a portal request booked on a chair (H28) runs this inside the request's transaction
			await using var tx = _db.Database.IsRelational() ? await ScopedTx.BeginOrJoinAsync(_db) : null;
			var r = await _outpatient.BookAsync(ctx, new HospitalBookingInput { PatientId = input.PatientId, PractitionerId = input.PractitionerId, Date = day, StartMinute = input.StartMinute, VisitType = input.VisitType ?? HospitalVisitTypes.New, Note = Clip(input.Note, 400) }, employeeId, today, ct);
			if (!r.Ok || r.Id is not int apptId) return r;
			await Appts(ctx).Where(a => a.ID == apptId).ExecuteUpdateAsync(u => u.SetProperty(a => a.DurationMinutes, minutes), ct);
			_db.Add(new HospitalDentalVisit { CompanyId = ctx.CompanyId, AppointmentId = apptId, ChairId = chair.ID, ServiceId = input.ServiceId, Tooth = input.Tooth, PlanLineId = input.PlanLineId, LabCaseId = input.LabCaseId, BranchId = chair.BranchId });
			r = await SaveAsync(ct, apptId);
			if (r.Ok && tx != null) await tx.CommitAsync();
			return r;
		}

		/// The flow of a chair appointment. "In the chair" is one patient per chair (a dentist works two); every
		/// other move is H4's. A finished preventive visit moves the patient's recall on.
		public async Task<HospitalResult> MoveAsync(BusinessContext ctx, int appointmentId, string to, int? employeeId, DateTime nowLocal, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Book, ct)) return HospitalResult.Fail("forbidden");
			var v = await Visits(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == appointmentId, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			if (to == HospitalAppointmentStatus.InRoom)
			{
				var a = await Appts(ctx).AsNoTracking().FirstAsync(x => x.ID == appointmentId, ct);
				if (!HospitalAppointmentStatus.CanMove(a.Status, to)) return HospitalResult.Fail("This appointment cannot make that move");
				bool busy = await (from x in Visits(ctx) join b in Appts(ctx) on x.AppointmentId equals b.ID
								   where x.ChairId == v.ChairId && b.Status == HospitalAppointmentStatus.InRoom && b.ID != appointmentId && b.AppointmentDate == a.AppointmentDate select b.ID).AnyAsync(ct);   // H105: the same day only
				if (busy) return HospitalResult.Fail("Another patient is in this chair");
				int n = await Appts(ctx).Where(x => x.ID == appointmentId && x.Status == a.Status).ExecuteUpdateAsync(u => u
					.SetProperty(x => x.Status, to).SetProperty(x => x.StartedAt, nowLocal).SetProperty(x => x.UpdatedAt, DateTime.UtcNow).SetProperty(x => x.UpdatedByEmployeeId, employeeId), ct);
				return n == 1 ? HospitalResult.Success(appointmentId) : HospitalResult.Fail(ConcurrentChange);
			}
			var r = await _outpatient.MoveAsync(ctx, appointmentId, to, employeeId, nowLocal, ct);
			if (r.Ok && to == HospitalAppointmentStatus.Done && v.ServiceId is int sid && (await _dental.ProcedureOfAsync(ctx, sid, ct))?.Category == HospitalDentalCategory.Preventive)
			{
				var patientId = await Appts(ctx).Where(x => x.ID == appointmentId).Select(x => x.PatientId).FirstAsync(ct);
				var rc = await Recalls(ctx).FirstOrDefaultAsync(x => x.PatientId == patientId, ct);
				if (rc == null) { rc = new HospitalDentalRecall { CompanyId = ctx.CompanyId, PatientId = patientId }; _db.Add(rc); }
				rc.LastVisit = nowLocal.Date; rc.DueDate = HospitalDentalPracticeRules.NextRecall(nowLocal.Date, rc.IntervalMonths); rc.Attempts = 0; rc.UpdatedAt = DateTime.UtcNow;
				await SaveAsync(ct);
			}
			return r;
		}

		// ====================================================================================
		// LAB CASES
		// ====================================================================================

		public async Task<IReadOnlyList<HospitalDentalLab>> LabsAsync(BusinessContext ctx, CancellationToken ct = default) =>
			await _db.Set<HospitalDentalLab>().AsNoTracking().Where(l => l.CompanyId == ctx.CompanyId).OrderBy(l => l.Name).ToListAsync(ct);

		/// Dental phase 0a: the suppliers a lab can be linked to (active ones of this company).
		public async Task<IReadOnlyList<(int Id, string Name, string? NameEn)>> LabVendorsAsync(BusinessContext ctx, CancellationToken ct = default) =>
			(await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == ctx.CompanyId && v.IsActive).OrderBy(v => v.Name).Select(v => new { v.ID, v.Name, v.NameEn }).Take(500).ToListAsync(ct))
				.Select(v => (v.ID, v.Name, v.NameEn)).ToList();

		public async Task<HospitalResult> SaveLabAsync(BusinessContext ctx, HospitalDentalLabInput input, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.NameEn)) return HospitalResult.Fail("Enter the name in both languages");
			HospitalDentalLab? l;
			if (input.Id is int id) { l = await _db.Set<HospitalDentalLab>().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct); if (l == null) return HospitalResult.Fail("not_found"); }
			else { l = new HospitalDentalLab { CompanyId = ctx.CompanyId }; _db.Add(l); }
			// dental phase 0a: the supplier the lab bills as, of this company
			if (input.VendorId is int vid && !await _db.Vendors.AnyAsync(v => v.ID == vid && v.CompanyID == ctx.CompanyId, ct)) return HospitalResult.Fail("Choose a supplier of this company");
			l.Name = input.Name.Trim(); l.NameEn = input.NameEn.Trim(); l.Phone = Clip(input.Phone, 30); l.IsActive = input.IsActive; l.VendorId = input.VendorId;
			{ var saved = await SaveAsync(ct); return saved.Ok ? HospitalResult.Success(l.ID) : saved; }   // the id exists only after the save
		}

		public async Task<IReadOnlyList<HospitalLabCaseRow>> CasesAsync(BusinessContext ctx, DateTime nowLocal, CancellationToken ct = default)
		{
			var q = from c in Cases(ctx).AsNoTracking()
					join p in _db.HospitalPatients.AsNoTracking() on c.PatientId equals p.ID
					join l in _db.Set<HospitalDentalLab>().AsNoTracking() on c.LabId equals l.ID
					join a0 in Appts(ctx).AsNoTracking() on c.FitAppointmentId equals a0.ID into aa
					from a in aa.DefaultIfEmpty()
					join b0 in _db.PurchaseInvoices.AsNoTracking() on c.PurchaseInvoiceId equals (int?)b0.ID into bb
					from b in bb.DefaultIfEmpty()
					select new { c, p.Name, p.NameEn, p.Mrn, p.PhotoPath, Lab = l.Name, LabEn = l.NameEn, FitDay = a == null ? (DateTime?)null : a.AppointmentDate, FitMin = a == null ? 0 : a.StartMinute, BillNo = b == null ? null : b.InvoiceNo };
			var rows = await q.OrderByDescending(x => x.c.CreatedAt).Take(300).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			return rows.Select(x =>
			{
				DateTime? fit = x.FitDay?.AddMinutes(x.FitMin);
				return new HospitalLabCaseRow(x.c, mask.Name(x.c.PatientId, x.Name), mask.NameEn(x.c.PatientId, x.NameEn!), x.Mrn, mask.Detail(x.c.PatientId, x.PhotoPath), x.Lab, x.LabEn, fit, HospitalDentalPracticeRules.AtRisk(x.c.Stage, fit, nowLocal), x.BillNo);
			}).ToList();
		}

		public async Task<HospitalDentalLabStats> LabStatsAsync(BusinessContext ctx, DateTime today, CancellationToken ct = default)
		{
			var all = await Cases(ctx).AsNoTracking().Select(c => new { c.Stage, c.DueDate, c.ReceivedAt, c.Remakes, c.RemakeFault, c.Cost, c.CreatedAt, c.PurchaseInvoiceId }).ToListAsync(ct);
			var unbilled = all.Where(c => HospitalDentalLabBillingRules.Unbilled(c.ReceivedAt, c.Cost, c.PurchaseInvoiceId)).ToList();
			var month = new DateTime(today.Year, today.Month, 1);
			int remakes = all.Sum(c => (int)c.Remakes), labFault = all.Count(c => c.RemakeFault == "Lab");
			return new HospitalDentalLabStats(all.Count(c => c.Stage != HospitalLabCaseStage.Fitted),
				HospitalDentalPracticeRules.OnTimeRate(all.Select(c => (c.DueDate, c.ReceivedAt)), today),
				HospitalDentalPracticeRules.RemakeRate(all.Count, remakes),
				remakes == 0 ? null : Math.Round(labFault * 100m / all.Count(c => c.RemakeFault != null), 0),
				all.Where(c => c.CreatedAt >= month).Sum(c => c.Cost), unbilled.Sum(c => c.Cost), unbilled.Count);
		}

		/// A prescription never leaves incomplete: the lab, the type, the material, the date it is due.
		public async Task<HospitalResult> CreateCaseAsync(BusinessContext ctx, HospitalLabCaseInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (!await _db.HospitalPatients.AnyAsync(p => p.ID == input.PatientId && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (!await _db.Set<HospitalDentalLab>().AnyAsync(l => l.ID == input.LabId && l.CompanyId == ctx.CompanyId && l.IsActive, ct)) return HospitalResult.Fail("Choose the lab");
			if (!HospitalLabCaseType.All.Contains(input.CaseType)) return HospitalResult.Fail("Choose the type of work");
			if (string.IsNullOrWhiteSpace(input.Material)) return HospitalResult.Fail("Enter the material");
			if (input.DueDate.Date < nowUtc.Date) return HospitalResult.Fail("The due date cannot be in the past");
			if (input.Cost < 0) return HospitalResult.Fail("A cost cannot be negative");
			if (HospitalDentalLabQcRules.ImpressionRefusal(input.ImpressionKind) is string imp) return HospitalResult.Fail(imp);   // H187
			// dental phase 1a: the teeth are typed in the facility's notation and kept as FDI (the lab and the payer read FDI)
			var (teeth, teethWhy) = HospitalDentalRules.ParseTeeth(input.Teeth, await HospitalToothNotation.NotationAsync(_db, ctx.CompanyId, ct));
			if (teethWhy != null) return HospitalResult.Fail(teethWhy);
			if (teeth?.Length > 20) return HospitalResult.Fail("A lab case lists up to 7 teeth");
			if (input.FitAppointmentId is int fa && !await Appts(ctx).AnyAsync(a => a.ID == fa && a.PatientId == input.PatientId && a.Status != HospitalAppointmentStatus.Cancelled, ct)) return HospitalResult.Fail("not_found");
			// dental phase 3i: the prescriber's branch, only when it is a real branch of this company
			int? branch = ctx.BranchId is int cb && await _db.Branches.AnyAsync(b => b.ID == cb && b.CompanyID == ctx.CompanyId, ct) ? cb : null;
			var nos = await Cases(ctx).Where(c => c.CaseNo.StartsWith("LC-")).Select(c => c.CaseNo).ToListAsync(ct);
			var c = new HospitalDentalLabCase
			{
				CompanyId = ctx.CompanyId, CaseNo = HospitalDentalPracticeRules.NextNo(nos, "LC-", 4), PatientId = input.PatientId, PlanLineId = input.PlanLineId, Teeth = teeth,
				CaseType = input.CaseType, Material = input.Material.Trim()[..Math.Min(60, input.Material.Trim().Length)], Shade = Clip(input.Shade, 10), LabId = input.LabId, DueDate = input.DueDate.Date,
				FitAppointmentId = input.FitAppointmentId, Cost = input.Cost, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId, ImpressionKind = input.ImpressionKind,
				BranchId = branch,
			};
			_db.Add(c);
			var r = await SaveAsync(ct, null);
			if (!r.Ok) return r;
			// the fit appointment waits for this case
			if (input.FitAppointmentId is int fit) await Visits(ctx).Where(v => v.AppointmentId == fit).ExecuteUpdateAsync(u => u.SetProperty(v => v.LabCaseId, c.ID), ct);
			return HospitalResult.Success(c.ID);
		}

		/// H187: each lab's record over every case it was sent.
		public async Task<IReadOnlyList<HospitalLabPerformance>> LabPerformanceAsync(BusinessContext ctx, DateTime today, CancellationToken ct = default)
		{
			var labs = await LabsAsync(ctx, ct);
			var rows = await Cases(ctx).AsNoTracking().Select(c => new { c.LabId, c.DueDate, c.SentAt, c.ReceivedAt, c.Remakes, c.RemakeFault }).ToListAsync(ct);
			return HospitalDentalLabQcRules.Performance(labs, rows.Select(c => (c.LabId, c.DueDate, c.SentAt, c.ReceivedAt, (int)c.Remakes, c.RemakeFault)).ToList(), today);
		}

		public async Task<HospitalResult> MoveCaseAsync(BusinessContext ctx, int id, string to, string? fault, string? reason, DateTime nowUtc, CancellationToken ct = default,
			string? disinfectant = null, IReadOnlyList<string>? qcPassed = null, int? employeeId = null)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct) && !await Can(ctx, HospitalActions.Book, ct)) return HospitalResult.Fail("forbidden");
			var c = await Cases(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			if (!HospitalDentalPracticeRules.CanMove(c.Stage, to)) return HospitalResult.Fail("This case cannot make that move");
			var why = Clip(reason, 300);
			if (to == HospitalLabCaseStage.Remake && (fault is not ("Lab" or "Clinic") || why == null)) return HospitalResult.Fail("Say whose fault the remake is, and why");
			// H187: a conventional impression leaves disinfected; the work is checked before it is received or fitted
			var disinfect = to == HospitalLabCaseStage.Sent ? Clip(disinfectant, 60) : null;
			if (to == HospitalLabCaseStage.Sent && HospitalDentalLabQcRules.SendRefusal(c.ImpressionKind, disinfect) is string sw) return HospitalResult.Fail(sw);
			if (HospitalDentalLabQcRules.QcRefusal(to, c.QcAt, qcPassed) is string qw) return HospitalResult.Fail(qw);
			bool checkedNow = (to == HospitalLabCaseStage.Received || (to == HospitalLabCaseStage.Fitted && c.QcAt == null)) && HospitalDentalLabQcRules.QcPassed(qcPassed);
			// dental phase 0a: the lab's work received is the lab's bill — raised in the same transaction when the lab is
			// linked to a supplier and the expense account is mapped; otherwise the case waits as "received, not billed"
			var billing = to == HospitalLabCaseStage.Received && c.ReceivedAt == null ? await BillingSetupAsync(ctx, c, ct) : null;
			bool bill = billing != null && HospitalDentalLabBillingRules.BillRefusal(nowUtc, c.Cost, c.PurchaseInvoiceId, billing.Value.VendorId, billing.Value.AccountId) == null;
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			int n = await Cases(ctx).Where(x => x.ID == id && x.Stage == c.Stage).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Stage, to)
				.SetProperty(x => x.SentAt, x => to == HospitalLabCaseStage.Sent ? nowUtc : x.SentAt)
				.SetProperty(x => x.ReceivedAt, x => to == HospitalLabCaseStage.Received ? nowUtc : x.ReceivedAt)
				.SetProperty(x => x.FittedAt, x => to == HospitalLabCaseStage.Fitted ? nowUtc : x.FittedAt)
				.SetProperty(x => x.RemakeFault, x => to == HospitalLabCaseStage.Remake ? fault : x.RemakeFault)
				.SetProperty(x => x.RemakeReason, x => to == HospitalLabCaseStage.Remake ? why : x.RemakeReason)
				.SetProperty(x => x.Remakes, x => to == HospitalLabCaseStage.Remake ? (byte)(x.Remakes + 1) : x.Remakes)
				.SetProperty(x => x.Disinfectant, x => to == HospitalLabCaseStage.Sent ? disinfect : x.Disinfectant)
				.SetProperty(x => x.DisinfectedAt, x => to == HospitalLabCaseStage.Sent ? (disinfect == null ? null : nowUtc) : x.DisinfectedAt)
				.SetProperty(x => x.QcAt, x => to == HospitalLabCaseStage.Remake ? null : checkedNow ? nowUtc : x.QcAt)
				.SetProperty(x => x.QcByEmployeeId, x => to == HospitalLabCaseStage.Remake ? null : checkedNow ? employeeId : x.QcByEmployeeId), ct);
			if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
			if (bill)
			{
				var billed = await BillInTxAsync(ctx, c, billing!.Value.VendorId!.Value, billing.Value.AccountId!.Value, employeeId, nowUtc, ct);
				if (!billed.Ok) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return billed; }
			}
			await tx.CommitAsync();
			return HospitalResult.Success(id);
		}

		/// The lab's supplier and the expense account its work is charged to (either may be missing).
		private async Task<(int? VendorId, int? AccountId)?> BillingSetupAsync(BusinessContext ctx, HospitalDentalLabCase c, CancellationToken ct)
		{
			if (_payables == null) return null;
			var vendor = await _db.Set<HospitalDentalLab>().AsNoTracking().Where(l => l.ID == c.LabId && l.CompanyId == ctx.CompanyId).Select(l => l.VendorId).FirstOrDefaultAsync(ct);
			var account = await _db.HospitalBillingSettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.DentalLabExpenseAccountId).FirstOrDefaultAsync(ct);
			return (vendor, account);
		}

		/// Dental phase 0a: bill a case received before its lab was linked or the account mapped. Billing staff or a manager.
		public async Task<HospitalResult> BillCaseAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct) && !await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			if (_payables == null) return HospitalResult.Fail("not_found");
			var c = await Cases(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			var setup = (await BillingSetupAsync(ctx, c, ct))!.Value;
			if (HospitalDentalLabBillingRules.BillRefusal(c.ReceivedAt, c.Cost, c.PurchaseInvoiceId, setup.VendorId, setup.AccountId) is string why) return HospitalResult.Fail(why);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var r = await BillInTxAsync(ctx, c, setup.VendorId!.Value, setup.AccountId!.Value, employeeId, nowUtc, ct);
			if (!r.Ok) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return r; }
			await tx.CommitAsync();
			return HospitalResult.Success(id);
		}

		/// The supplier bill through PayableService (Dr the lab expense account, Cr the supplier; the ledger is written by
		/// JournalEntryService inside it), then the case is stamped with it — set once, so a second bill cannot slip in.
		private async Task<HospitalResult> BillInTxAsync(BusinessContext ctx, HospitalDentalLabCase c, int vendorId, int accountId, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			if (!await _db.Accounts.AsNoTracking().AnyAsync(a => a.ID == accountId && a.CompanyID == ctx.CompanyId && a.IsActive && a.IsPostable, ct))
				return HospitalResult.Fail(HospitalDentalLabBillingRules.NoAccount);
			var (ok, error, inv) = await _payables!.CreatePurchaseInvoiceAsync(ctx.CompanyId, vendorId, nowUtc,
				new List<PurchaseLineInput> { new() { ItemDescription = HospitalDentalLabBillingRules.LineText(c), Qty = 1, UnitPrice = c.Cost, TaxRate = 0, ExpenseAccountId = accountId } },
				"Dental lab case " + c.CaseNo, employeeId);
			if (!ok || inv == null) return HospitalResult.Fail("The lab's bill was refused: {0}", error ?? "");
			int n = await Cases(ctx).Where(x => x.ID == c.ID && x.PurchaseInvoiceId == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.PurchaseInvoiceId, inv.ID), ct);
			return n == 1 ? HospitalResult.Success(c.ID) : HospitalResult.Fail(ConcurrentChange);
		}

		// ====================================================================================
		// RECALL AND STERILISATION
		// ====================================================================================

		public async Task<(IReadOnlyList<HospitalRecallRow> Rows, HospitalRecallStats Stats)> RecallsAsync(BusinessContext ctx, DateTime today, CancellationToken ct = default)
		{
			var q = from r in Recalls(ctx).AsNoTracking() join p in _db.HospitalPatients.AsNoTracking() on r.PatientId equals p.ID
					select new { r, p.Name, p.NameEn, p.Mrn, p.Phone, p.PhotoPath };
			var rows = await q.OrderBy(x => x.r.DueDate).Take(500).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var ids = rows.Select(x => x.r.PatientId).ToList();
			// the next chair visit of each patient (booked, today or later)
			var next = await (from v in Visits(ctx) join a in Appts(ctx) on v.AppointmentId equals a.ID
							  where ids.Contains(a.PatientId) && a.AppointmentDate >= today.Date && a.Status == HospitalAppointmentStatus.Booked
							  select new { a.PatientId, At = a.AppointmentDate.AddMinutes(a.StartMinute) }).ToListAsync(ct);
			var list = rows.Select(x =>
			{
				DateTime? n = next.Where(y => y.PatientId == x.r.PatientId).Select(y => (DateTime?)y.At).Min();
				return new HospitalRecallRow(x.r, mask.Name(x.r.PatientId, x.Name), mask.NameEn(x.r.PatientId, x.NameEn!), x.Mrn, mask.Detail(x.r.PatientId, x.Phone), mask.Detail(x.r.PatientId, x.PhotoPath), n, HospitalDentalPracticeRules.RecallState(x.r.DueDate, n, today));
			}).ToList();
			var dueSoon = list.Where(x => x.Recall.DueDate <= today.AddMonths(1)).ToList();
			int failed = await Cycles(ctx).CountAsync(c => c.Biological == HospitalIndicator.Fail || c.Chemical == HospitalIndicator.Fail || c.PhysicalOk == false || c.RecalledAt != null, ct);
			return (list, new HospitalRecallStats(dueSoon.Count == 0 ? null : (int)Math.Round(dueSoon.Count(x => x.State == "Booked") * 100m / dueSoon.Count),
				list.Count(x => x.Recall.DueDate.Year == today.Year && x.Recall.DueDate.Month == today.Month), list.Count(x => x.State == "Overdue"), failed));
		}

		public async Task<HospitalResult> RecallContactAsync(BusinessContext ctx, int id, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Book, ct)) return HospitalResult.Fail("forbidden");
			int n = await Recalls(ctx).Where(r => r.ID == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Attempts, r => (byte)(r.Attempts + 1)).SetProperty(r => r.LastContactAt, nowUtc).SetProperty(r => r.UpdatedAt, nowUtc), ct);
			return n == 1 ? HospitalResult.Success(id) : HospitalResult.Fail("not_found");
		}

		public async Task<IReadOnlyList<HospitalSterilRow>> CyclesAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			// H193: the dental unit's cycles — those that run kits (a load), not the central unit's tracked sets
			var cycles = await Cycles(ctx).AsNoTracking().Where(c => c.Load != null).OrderByDescending(c => c.StartedAt).Take(60).ToListAsync(ct);
			var ids = cycles.Select(c => c.ID).ToList();
			var uses = await (from u in _db.Set<HospitalSterilUse>().AsNoTracking() join p in _db.HospitalPatients.AsNoTracking() on u.PatientId equals p.ID
							  where ids.Contains(u.CycleId) select new { u.CycleId, PatientId = p.ID, p.Name, p.NameEn, p.Mrn }).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var emps = cycles.Where(c => c.StartedByEmployeeId != null).Select(c => c.StartedByEmployeeId!.Value)
				.Concat(cycles.Where(c => c.ReleasedByEmployeeId != null).Select(c => c.ReleasedByEmployeeId!.Value)).Distinct().ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => emps.Contains(e.ID)).Select(e => new { e.ID, Name = e.FullName, NameEn = e.FullNameEn }).ToListAsync(ct);
			var photos = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(_db, ctx, emps, ct);
			return cycles.Select(c => new HospitalSterilRow(c, uses.Count(u => u.CycleId == c.ID), names.FirstOrDefault(n => n.ID == c.StartedByEmployeeId) is { } op ? DisplayName.Of(op.Name, op.NameEn ?? op.Name) : null, names.FirstOrDefault(n => n.ID == c.StartedByEmployeeId)?.NameEn,
				c.StartedByEmployeeId is int e ? photos.GetValueOrDefault(e) : null,
				uses.Where(u => u.CycleId == c.ID).Select(u => DisplayName.Of(mask.Name(u.PatientId, u.Name), mask.NameEn(u.PatientId, u.NameEn!)) + " — " + u.Mrn).ToList(),
				names.FirstOrDefault(n => n.ID == c.ReleasedByEmployeeId) is { } rb ? DisplayName.Of(rb.Name, rb.NameEn ?? rb.Name) : null)).ToList();
		}

		public async Task<HospitalResult> CreateCycleAsync(BusinessContext ctx, HospitalSterilCycleInput input, int? employeeId, DateTime nowUtc, DateTime nowLocal, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var unit = Clip(input.Unit, 60); var load = Clip(input.Load, 300);
			if (unit == null || load == null) return HospitalResult.Fail("Enter the unit and what the load holds");
			var run = input.RunAt ?? nowLocal;
			if (run > nowLocal.AddMinutes(5)) return HospitalResult.Fail("A cycle cannot be recorded before it runs");
			string prefix = "AC-" + run.ToString("yyyy-MMdd") + "-";
			var nos = await Cycles(ctx).Where(c => c.CycleNo.StartsWith(prefix)).Select(c => c.CycleNo).ToListAsync(ct);
			var c = new HospitalSterilisationCycle { CompanyId = ctx.CompanyId, CycleNo = HospitalDentalPracticeRules.NextNo(nos, prefix, 2), Autoclave = unit, Load = load, StartedAt = run, StartedByEmployeeId = employeeId, ImplantLoad = input.ImplantLoad, Result = HospitalCycleResult.Running };
			_db.Add(c);
			return await SaveAsync(ct, null) is { Ok: true } ? HospitalResult.Success(c.ID) : HospitalResult.Fail(ConcurrentChange);
		}

		/// An indicator's result. Only a pending one is recorded: a result is never rewritten. H169: a failure found after
		/// the cycle was released recalls it, and every patient its kits reached is listed for infection control.
		public async Task<HospitalResult> RecordIndicatorAsync(BusinessContext ctx, int id, string kind, string result, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (result is not (HospitalIndicator.Pass or HospitalIndicator.Fail)) return HospitalResult.Fail("Record pass or fail");
			await using var tx = _db.Database.IsRelational() ? await ScopedTx.BeginOrJoinAsync(_db) : null;
			int n = kind switch
			{
				"Chemical" => await Cycles(ctx).Where(c => c.ID == id && c.Chemical == HospitalIndicator.Pending).ExecuteUpdateAsync(u => u.SetProperty(c => c.Chemical, result), ct),
				"Biological" => await Cycles(ctx).Where(c => c.ID == id && c.Biological == HospitalIndicator.Pending).ExecuteUpdateAsync(u => u.SetProperty(c => c.Biological, result), ct),
				_ => -1,
			};
			if (n != 1) return n == -1 ? HospitalResult.Fail("not_found") : HospitalResult.Fail("This indicator is already recorded");
			if (result == HospitalIndicator.Fail)
			{
				await Cycles(ctx).Where(c => c.ID == id && c.Result == HospitalCycleResult.Running).ExecuteUpdateAsync(u => u.SetProperty(c => c.Result, HospitalCycleResult.Failed), ct);   // H193
				var c = await Cycles(ctx).AsNoTracking().FirstAsync(x => x.ID == id, ct);
				if (HospitalDentalPracticeRules.RecallsOnFail(c))
				{
					var r = await RecallInTxAsync(ctx, c, kind == "Biological" ? "Biological indicator failed after release" : "Chemical indicator failed after release", nowUtc, ct);
					if (!r.Ok) return r;
				}
			}
			if (tx != null) await tx.CommitAsync();
			return HospitalResult.Success(id);
		}

		/// H169: the physical record of the run, once, before release. A run that did not meet its programme holds the load.
		public async Task<HospitalResult> RecordPhysicalAsync(BusinessContext ctx, int id, HospitalSterilPhysicalInput input, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var c = await Cycles(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			if (HospitalDentalPracticeRules.PhysicalRefusal(c, input.ExposureMinutes, input.TemperatureC, input.PressureKpa, input.Ok) is string why) return HospitalResult.Fail(why);
			int n = await Cycles(ctx).Where(x => x.ID == id && x.PhysicalOk == null && x.ReleasedAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.ExposureMinutes, input.ExposureMinutes).SetProperty(x => x.TemperatureC, input.TemperatureC)
					.SetProperty(x => x.PressureKpa, input.PressureKpa).SetProperty(x => x.PhysicalOk, input.Ok)
					.SetProperty(x => x.Result, x => input.Ok == false && x.Result == HospitalCycleResult.Running ? HospitalCycleResult.Failed : x.Result), ct);   // H193
			return n == 1 ? HospitalResult.Success(id) : HospitalResult.Fail(ConcurrentChange);
		}

		/// H169: a person releases the cycle once the run is proven (physical, chemical, and biological for an implant load).
		public async Task<HospitalResult> ReleaseAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var c = await Cycles(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			if (HospitalDentalPracticeRules.ReleaseRefusal(c) is string why) return HospitalResult.Fail(why);
			// the same conditions again in the write: a result recorded meanwhile wins
			int n = await Cycles(ctx).Where(x => x.ID == id && x.ReleasedAt == null && x.RecalledAt == null && x.PhysicalOk == true && x.Chemical == HospitalIndicator.Pass
					&& x.Biological != HospitalIndicator.Fail && (!x.ImplantLoad || x.Biological == HospitalIndicator.Pass))
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReleasedAt, nowUtc).SetProperty(x => x.ReleasedByEmployeeId, employeeId)
					.SetProperty(x => x.Result, HospitalCycleResult.Passed).SetProperty(x => x.EndedAt, x => x.EndedAt ?? nowUtc).SetProperty(x => x.EndedByEmployeeId, x => x.EndedByEmployeeId ?? employeeId), ct);   // H193: the register's result
			return n == 1 ? HospitalResult.Success(id) : HospitalResult.Fail(ConcurrentChange);
		}

		/// H169: a cycle recalled by hand (a wet pack, a fault found in the unit's log): its kits are held from now, and the
		/// patients they already reached are listed for infection control.
		public async Task<HospitalResult> RecallCycleAsync(BusinessContext ctx, int id, string? reason, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var why = Clip(reason, 300);
			if (why == null) return HospitalResult.Fail("Enter the reason for the recall");
			var c = await Cycles(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			if (c.RecalledAt != null) return HospitalResult.Fail("This cycle was recalled");
			await using var tx = _db.Database.IsRelational() ? await ScopedTx.BeginOrJoinAsync(_db) : null;
			var r = await RecallInTxAsync(ctx, c, why, nowUtc, ct);
			if (r.Ok && tx != null) await tx.CommitAsync();
			return r.Ok ? HospitalResult.Success(id) : r;
		}

		private async Task<HospitalResult> RecallInTxAsync(BusinessContext ctx, HospitalSterilisationCycle c, string reason, DateTime nowUtc, CancellationToken ct)
		{
			int n = await Cycles(ctx).Where(x => x.ID == c.ID && x.RecalledAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.RecalledAt, nowUtc).SetProperty(x => x.RecallReason, reason), ct);
			if (n != 1) return HospitalResult.Fail(ConcurrentChange);
			var uses = await _db.Set<HospitalSterilUse>().AsNoTracking().Where(u => u.CompanyId == ctx.CompanyId && u.CycleId == c.ID).ToListAsync(ct);
			foreach (var u in uses)
				_db.Add(new HospitalSterilRecall { CompanyId = ctx.CompanyId, CycleId = c.ID, PatientId = u.PatientId, UseId = u.ID, CreatedAt = nowUtc });
			return await SaveAsync(ct, c.ID);
		}

		/// H169: the recall follow-up — every patient still open, and those closed in the last 30 days.
		public async Task<IReadOnlyList<HospitalSterilRecallRow>> SterilRecallsAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)
		{
			var since = nowUtc.AddDays(-30);
			var rows = await (from r in _db.Set<HospitalSterilRecall>().AsNoTracking()
							  join c in Cycles(ctx).AsNoTracking() on r.CycleId equals c.ID
							  join u in _db.Set<HospitalSterilUse>().AsNoTracking() on r.UseId equals u.ID
							  join p in _db.HospitalPatients.AsNoTracking() on r.PatientId equals p.ID
							  where r.CompanyId == ctx.CompanyId && (r.ClosedAt == null || r.ClosedAt >= since)
							  orderby r.ClosedAt != null, r.CreatedAt descending
							  select new { r, c.CycleNo, c.RecallReason, p.Name, p.NameEn, p.Mrn, p.Phone, p.PhotoPath, u.UsedAt }).Take(200).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			return rows.Select(x => new HospitalSterilRecallRow(x.r, x.CycleNo, x.RecallReason, mask.Name(x.r.PatientId, x.Name), mask.NameEn(x.r.PatientId, x.NameEn ?? x.Name), x.Mrn,
				mask.Detail(x.r.PatientId, x.Phone), mask.Detail(x.r.PatientId, x.PhotoPath), x.UsedAt)).ToList();
		}

		/// H169: the patient was told.
		public async Task<HospitalResult> SterilRecallNotifyAsync(BusinessContext ctx, int id, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			int n = await _db.Set<HospitalSterilRecall>().Where(r => r.CompanyId == ctx.CompanyId && r.ID == id && r.NotifiedAt == null && r.ClosedAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(r => r.NotifiedAt, nowUtc).SetProperty(r => r.NotifiedByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(id) : HospitalResult.Fail("This patient is already recorded as told");
		}

		/// H169: closed with its outcome, once the patient was told.
		public async Task<HospitalResult> SterilRecallCloseAsync(BusinessContext ctx, int id, string? outcome, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var o = Clip(outcome, 300);
			if (o == null) return HospitalResult.Fail("Enter the outcome of the follow-up");
			var r0 = await _db.Set<HospitalSterilRecall>().AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == ctx.CompanyId && r.ID == id, ct);
			if (r0 == null) return HospitalResult.Fail("not_found");
			if (r0.ClosedAt != null) return HospitalResult.Fail("This follow-up is already closed");
			if (r0.NotifiedAt == null) return HospitalResult.Fail("Record that the patient was told first");
			int n = await _db.Set<HospitalSterilRecall>().Where(r => r.CompanyId == ctx.CompanyId && r.ID == id && r.ClosedAt == null && r.NotifiedAt != null)
				.ExecuteUpdateAsync(u => u.SetProperty(r => r.Outcome, o).SetProperty(r => r.ClosedAt, nowUtc).SetProperty(r => r.ClosedByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(id) : HospitalResult.Fail(ConcurrentChange);
		}

		/// A kit from a cycle, used on a patient: only from a released cycle, not held or recalled, and from a pack checked
		/// intact just before it is opened (H169).
		public async Task<HospitalResult> UseKitAsync(BusinessContext ctx, int cycleId, int patientId, int? appointmentId, bool packIntact, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var c = await Cycles(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == cycleId, ct);
			if (c == null || !await _db.HospitalPatients.AnyAsync(p => p.ID == patientId && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			var why = HospitalDentalPracticeRules.UseRefusal(c, packIntact);
			if (why != null) return HospitalResult.Fail(why);
			_db.Add(new HospitalSterilUse { CompanyId = ctx.CompanyId, CycleId = cycleId, PatientId = patientId, AppointmentId = appointmentId, UsedAt = nowUtc, UsedByEmployeeId = employeeId, PackIntact = true });
			return await SaveAsync(ct, cycleId);
		}
	}
}
