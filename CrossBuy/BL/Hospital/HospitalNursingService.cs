using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H14 — the nursing station of a ward.
	//
	//   · Who is on the ward: the patients whose open bed stay (H3) is in one of the ward's rooms.
	//   · Medication orders (`consult`, the doctor's): drug, dose, route, the ward-clock hours or "as needed",
	//     controlled or not (HospitalNursingRules.OrderRefusal). Stopping one ends its future doses.
	//   · The MAR (`admit`, the ward desk's — nurses work on it): one answer per scheduled dose, given / held /
	//     missed, the reason when not given, a witness for a controlled drug (HospitalNursingRules.RecordRefusal).
	//     The unique dose index lets only one answer land.
	//   · Nursing tasks and the shift handover (`admit`).
	//   · Nothing leaves the stock or reaches a bill here: dispensing is H10's, and charging inpatient doses is
	//     an integration of its own. No job runs. The entities reach the model through HospitalNursingModel.Configure.
	// ==========================================================================================

	/// SQL-131: one patient's structured handover, as the outgoing nurse writes it.
	public sealed class HospitalPatientHandoverInput
	{
		public int AdmissionId { get; set; }
		public string? Severity { get; set; }
		public string? Summary { get; set; }
		public string? Actions { get; set; }
		public string? Contingency { get; set; }
	}

	public sealed class HospitalMedOrderInput
	{
		public int AdmissionId { get; set; }
		public string Drug { get; set; } = "";
		public int? ItemId { get; set; }
		public string Dose { get; set; } = "";
		public string Route { get; set; } = HospitalMedRoute.Oral;
		public string? Hours { get; set; }
		public bool AsNeeded { get; set; }
		public bool Controlled { get; set; }
		public string? Note { get; set; }
		/// H73: why the order is still right past a stopping alert (an interaction or a dose above its limit).
		public string? OverrideReason { get; set; }
		/// sg110: the doctor's tick that the cautions to be read were read (HospitalDrugAlert.Acknowledge); kept with the order.
		public bool Acknowledged { get; set; }
		/// SQL-148: a continuous infusion (intravenous, on a pump): its rate and unit, the dosing weight (mcg/kg/min), the bag's
		/// strength (a dose rate), the volume to be infused and the duration. Ignored unless Infusion is set; the pump rate in
		/// mL/h is worked out by the server, never taken from the screen.
		public bool Infusion { get; set; }
		public decimal? Rate { get; set; }
		public string? RateUnit { get; set; }
		public decimal? WeightKg { get; set; }
		public decimal? ConcAmount { get; set; }
		public string? ConcUnit { get; set; }
		public decimal? ConcVolumeMl { get; set; }
		public decimal? VtbiMl { get; set; }
		public int? DurationMin { get; set; }
		public HospitalIvRateInput Iv() => new(Rate, RateUnit?.Trim(), WeightKg, ConcAmount, ConcUnit?.Trim(), ConcVolumeMl, VtbiMl, DurationMin);
		/// SQL-129: a verbal or telephone order taken by a nurse (Verbal, Phone; null = the doctor writes it), the doctor
		/// who gave it, and the nurse's tick that she read it back and the doctor confirmed it.
		public string? Mode { get; set; }
		public int? PrescriberEmployeeId { get; set; }
		public bool ReadBack { get; set; }
	}

	public sealed class HospitalMarInput
	{
		public int OrderId { get; set; }
		/// The scheduled dose (UTC, as the board sent it); null for an as-needed dose.
		public DateTime? DueAt { get; set; }
		public string Status { get; set; } = HospitalMarStatus.Given;
		public string? Reason { get; set; }
		public int? WitnessEmployeeId { get; set; }
		/// H205: what the nurse scanned at the bedside — the patient's wristband and the medicine's pack — or, when that
		/// cannot be done, why (the dose is then an override that counts against the ward's scanning compliance).
		public string? Wristband { get; set; }
		public string? Pack { get; set; }
		public string? ScanOverride { get; set; }
		/// SQL-200 (D2): the ward-clock time a scheduled dose was really given during an outage, entered afterwards; null = now.
		public DateTime? GivenAt { get; set; }
	}

	/// SQL-149: the nurse's end of a continuous infusion. EndAt is the ward's clock (null = now); the volume is optional.
	/// SQL-150: the nurse pauses a running infusion with its reason's code.
	public sealed class HospitalInfusionPauseInput
	{
		public int OrderId { get; set; }
		public string? Reason { get; set; }
	}

	/// SQL-150: the nurse resumes it at the bedside - the wristband, or why it could not be scanned.
	public sealed class HospitalInfusionResumeInput
	{
		public int OrderId { get; set; }
		public string? Wristband { get; set; }
		public string? ScanOverride { get; set; }
	}

	/// The station's «ask for the next bag» of a continuous infusion.
	public sealed class HospitalNextBagInput
	{
		public int OrderId { get; set; }
	}

	public sealed class HospitalInfusionEndInput
	{
		public int OrderId { get; set; }
		public string? Reason { get; set; }
		public DateTime? EndAt { get; set; }
		public decimal? VolumeMl { get; set; }
		public string? Wristband { get; set; }
		public string? ScanOverride { get; set; }
	}

	public sealed record HospitalWardOption(int Id, string Code, string Name, string? NameEn);

	public sealed record HospitalMarDose(DateTime DueAt, int Hour, string State, HospitalMarEntry? Entry);

	/// Pump bag reading: BagLeft, what is left in the running bag (the pump's fresh reading, or the clock). AskedBag/AskedStage: the oldest bag of this infusion asked of the pharmacy and not yet received on the ward. SQL-151: WaitingBag, the number of the oldest bag of a continuous infusion received on the ward and not yet started
	/// (a Start takes it, and charges it); StartNotCharged, the running bag was started from ward stock, not the pharmacy.
	public sealed record HospitalMarLine(HospitalMedOrder Order, IReadOnlyList<HospitalMarDose> Doses, IReadOnlyList<HospitalMarEntry> AsNeededGiven, HospitalInfusionNow? Infusion = null,
		string? WaitingBag = null, bool StartNotCharged = false, HospitalBagLeft? BagLeft = null, string? AskedBag = null, byte? AskedStage = null);

	public sealed record HospitalWardPatient(int AdmissionId, int PatientId, string Name, string NameEn, string Mrn, string? Photo, string Bed, string? Allergies,
		IReadOnlyList<HospitalMarLine> Lines, IReadOnlyList<HospitalNursingTask> Tasks,
		HospitalPatientHandover? HandoverOut = null, HospitalPatientHandover? HandoverIn = null,   // SQL-131: this shift's handover, and the one it takes over
		decimal? WeightKg = null, DateTime? WeightOn = null);   // SQL-148: the latest recorded weight, the infusion's dosing weight by default

	/// VerbalOrders, VerbalSignHours (SQL-129): whether nurses take verbal orders here, and the doctor's signing window.
	public sealed record HospitalNursingBoard(HospitalWardOption Ward, IReadOnlyList<HospitalWardPatient> Patients, IReadOnlyList<int> Hours,
		int DueNow, int Overdue, int TasksDue, string Shift, DateTime ShiftDate, HospitalShiftHandover? Handover, IReadOnlyDictionary<int, string> People,
		bool VerbalOrders = false, int VerbalSignHours = 24, int? LateReasonMinutes = null,   // SQL-135: null = no reason asked for a late dose
		int BagHangHours = HospitalInfusionRules.DefaultHangHours,   // SQL-150: the hours a bag may hang before the station warns
		IReadOnlyCollection<int>? EwsTasks = null);   // sg32: the early-warning tasks whose tick is answered with a note

	public sealed class HospitalNursingService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IServiceProvider? _services;

		/// The services build the delivery path a continuous infusion's Start goes through when a bag from the pharmacy
		/// waits (SQL-151). Without them that Start is refused, never recorded uncharged.
		public HospitalNursingService(CrossDbContext db, IHospitalAccessService access, IServiceProvider? services = null) { _db = db; _access = access; _services = services; }

		public const string ConcurrentChange = HospitalInsuranceService.ConcurrentChange;
		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalMedOrder> Orders(BusinessContext ctx) => _db.Set<HospitalMedOrder>().Where(o => o.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalMarEntry> Mar(BusinessContext ctx) => _db.Set<HospitalMarEntry>().Where(m => m.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalNursingTask> Tasks(BusinessContext ctx) => _db.Set<HospitalNursingTask>().Where(t => t.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];

		/// SQL-129: whether nurses take verbal orders, and the doctor's signing window; a database without the slice: none.
		public async Task<(bool Allowed, int Hours)> VerbalPolicyAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try
			{
				var p = await _db.HospitalPharmacySettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => new { s.VerbalOrders, s.VerbalSignHours }).FirstOrDefaultAsync(ct);
				return p == null ? (false, 24) : (p.VerbalOrders, p.VerbalSignHours);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (false, 24); }
		}

		/// SQL-135: after how many minutes a late dose needs its reason; null (the default, or a database without the slice): never.
		/// SQL-150: the hours a continuous infusion's bag may hang (the pharmacy settings; 24 when unset or not installed).
		public async Task<int> BagHangHoursAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return await _db.HospitalPharmacySettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.BagHangHours).FirstOrDefaultAsync(ct) ?? HospitalInfusionRules.DefaultHangHours; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return HospitalInfusionRules.DefaultHangHours; }
		}

		public async Task<int?> LateReasonMinutesAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return await _db.HospitalPharmacySettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.LateReasonMinutes).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }
		}

		/// SQL-129: the doctors a verbal order can come from — the hospital's practitioners who have an employee account.
		public async Task<IReadOnlyList<(int EmployeeId, string Name, string? NameEn)>> PrescribersAsync(BusinessContext ctx, CancellationToken ct = default)
			=> (await _db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.IsActive && p.EmployeeId != null).OrderBy(p => p.Name)
				.Select(p => new { p.EmployeeId, p.Name, p.NameEn }).ToListAsync(ct)).GroupBy(p => p.EmployeeId!.Value).Select(g => (g.Key, g.First().Name, g.First().NameEn)).ToList();

		/// Ward clock → UTC. The ward runs on the server's zone, as every hospital screen's "today" does.
		public static DateTime WardToUtc(DateTime wardTime) => DateTime.SpecifyKind(wardTime, DateTimeKind.Local).ToUniversalTime();
		public static DateTime UtcToWard(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

		public async Task<IReadOnlyList<HospitalWardOption>> WardsAsync(BusinessContext ctx, CancellationToken ct = default)
			=> await _db.HospitalWards.AsNoTracking().Where(w => w.CompanyId == ctx.CompanyId && w.IsActive).OrderBy(w => w.Code)
				.Select(w => new HospitalWardOption(w.ID, w.Code, w.Name, w.NameEn)).ToListAsync(ct);

		/// The active admission of a ward patient, checked against the company (the doctor's and the nurse's writes start here).
		private Task<HospitalAdmission?> AdmissionAsync(BusinessContext ctx, int admissionId, CancellationToken ct)
			=> _db.HospitalAdmissions.FirstOrDefaultAsync(a => a.ID == admissionId && a.CompanyId == ctx.CompanyId && a.Status == HospitalAdmissionStatus.Active, ct)!;

		public async Task<HospitalNursingBoard?> BoardAsync(BusinessContext ctx, int wardId, DateTime nowUtc, CancellationToken ct = default)
		{
			var ward = await _db.HospitalWards.AsNoTracking().Where(w => w.ID == wardId && w.CompanyId == ctx.CompanyId).Select(w => new HospitalWardOption(w.ID, w.Code, w.Name, w.NameEn)).FirstOrDefaultAsync(ct);
			if (ward == null) return null;
			var wardNow = UtcToWard(nowUtc);
			var day = wardNow.Date;
			DateTime dayStartUtc = WardToUtc(day), dayEndUtc = WardToUtc(day.AddDays(1));
			var here = await (from s in _db.HospitalBedStays.AsNoTracking()
							  join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
							  join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							  join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
							  join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							  where s.CompanyId == ctx.CompanyId && s.EndedAt == null && r.WardId == wardId && a.Status == HospitalAdmissionStatus.Active && p.CompanyId == ctx.CompanyId
							  orderby b.Code
							  select new { s.AdmissionId, p.ID, p.Name, p.NameEn, p.Mrn, p.PhotoPath, p.Allergies, Bed = b.Code }).ToListAsync(ct);
			var admissions = here.Select(h => h.AdmissionId).ToList();
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // the ward board: a restricted file keeps its bed, number and allergies
			// SQL-129: a stopped verbal order the doctor has not signed stays on the board until it is signed
			var orders = await Orders(ctx).AsNoTracking().Where(o => o.AdmissionId != null && admissions.Contains(o.AdmissionId.Value) && (o.Status == HospitalMedOrderStatus.Active || o.StoppedAt >= dayStartUtc
					|| (o.OrderMode != null && o.SignedAt == null)))
				.OrderBy(o => o.CreatedAt).ToListAsync(ct);
			var orderIds = orders.Select(o => o.ID).ToList();
			var entries = await Mar(ctx).AsNoTracking().Where(m => orderIds.Contains(m.OrderId) && ((m.DueAt >= dayStartUtc && m.DueAt < dayEndUtc) || (m.DueAt == null && m.RecordedAt >= dayStartUtc))).ToListAsync(ct);
			var tasks = await Tasks(ctx).AsNoTracking().Where(t => admissions.Contains(t.AdmissionId) && (t.DoneAt == null || t.DoneAt >= dayStartUtc)).OrderBy(t => t.DueAt).ToListAsync(ct);
			// SQL-148: each continuous infusion's last start, whenever it was (a bag started yesterday may still run)
			var contIds = orders.Where(HospitalInfusionRules.IsContinuous).Select(o => o.ID).ToList();
			// SQL-149/150: each one's last recorded end, and its pauses and resumes (each bag's own are picked by its start)
			var (starts, ends, pauses) = await InfusionHistoryAsync(ctx, contIds, ct);
			// SQL-151: the oldest bag from the pharmacy received on the ward and not yet started, per infusion
			var waiting = contIds.Count == 0 ? new Dictionary<int, string>() : (await _db.Set<HospitalMedDelivery>().AsNoTracking()
					.Where(d => d.CompanyId == ctx.CompanyId && contIds.Contains(d.MedOrderId) && d.CancelledAt == null && d.Stage == HospitalMedStage.Received)
					.Select(d => new { d.MedOrderId, d.ReceivedAt, d.ID, d.DeliveryNo }).ToListAsync(ct))
				.GroupBy(d => d.MedOrderId).ToDictionary(g => g.Key, g => g.OrderBy(d => d.ReceivedAt).ThenBy(d => d.ID).First().DeliveryNo);
			// the oldest bag asked of the pharmacy and not yet on the ward (asked for, verified, prepared or on its way)
			var asked = contIds.Count == 0 ? new Dictionary<int, (string No, byte Stage)>() : (await _db.Set<HospitalMedDelivery>().AsNoTracking()
					.Where(d => d.CompanyId == ctx.CompanyId && contIds.Contains(d.MedOrderId) && d.CancelledAt == null && d.Stage < HospitalMedStage.Received)
					.Select(d => new { d.MedOrderId, d.ID, d.DeliveryNo, d.Stage }).ToListAsync(ct))
				.GroupBy(d => d.MedOrderId).ToDictionary(g => g.Key, g => g.OrderBy(d => d.ID).Select(d => (No: d.DeliveryNo, d.Stage)).First());
			int hangHours = contIds.Count == 0 ? HospitalInfusionRules.DefaultHangHours : await BagHangHoursAsync(ctx, ct);
			// Pump bag reading: the pump's own reading of each running bag (its programme sent for this bag, read after its start)
			var pumpBags = await PumpBagReadingsAsync(ctx, starts.ToDictionary(kv => kv.Key, kv => kv.Value.At), ct);

			// SQL-131: each patient's structured handover - the one this shift writes, and the one it takes over
			string shift = HospitalNursingRules.ShiftOf(wardNow);
			var shiftDate = HospitalNursingRules.ShiftDate(wardNow);
			var prev = HospitalHandoverRules.Previous(shiftDate, shift);
			var patientHandovers = await PatientHandoversAsync(ctx, admissions, shiftDate, shift, prev, ct);

			var weights = await HospitalFluidService.LatestWeightsAsync(_db, ctx.CompanyId, here.Select(h => h.ID).Distinct().ToList(), ct);   // SQL-148

			int dueNow = 0, overdue = 0;
			var hoursUsed = new SortedSet<int>();
			var patients = here.Select(h =>
			{
				var lines = orders.Where(o => o.AdmissionId == h.AdmissionId).Select(o =>
				{
					var hours = HospitalNursingRules.DoseHours(o);
					var doses = HospitalNursingRules.DosesOn(day, hours, o.StartAt, o.StoppedAt, WardToUtc).Select(t =>
					{
						var entry = entries.FirstOrDefault(m => m.OrderId == o.ID && m.DueAt == t);
						string state = entry?.Status ?? HospitalNursingRules.DoseState(t, nowUtc);
						if (entry == null && state == HospitalNursingRules.Due) dueNow++;
						if (entry == null && state == HospitalNursingRules.Overdue) overdue++;
						int hour = UtcToWard(t).Hour; hoursUsed.Add(hour);
						return new HospitalMarDose(t, hour, state, entry);
					}).ToList();
					var inf = HospitalInfusionRules.IsContinuous(o) ? Hang(HospitalInfusionRules.Now(o, starts.TryGetValue(o.ID, out var st) ? st.At : null, nowUtc, ends.GetValueOrDefault(o.ID), pauses.GetValueOrDefault(o.ID)), nowUtc, hangHours) : null;
					return new HospitalMarLine(o, doses, entries.Where(m => m.OrderId == o.ID && m.DueAt == null && HospitalMarStatus.All.Contains(m.Status)).OrderBy(m => m.RecordedAt).ToList(),
						inf, waiting.GetValueOrDefault(o.ID), starts.TryGetValue(o.ID, out var st2) && st2.Reason == HospitalInfusionRules.NotFromPharmacy,
						inf == null ? null : HospitalBagLeftRules.Left(inf, HospitalIvRateRules.PumpRate(o).Rate, HospitalCartFillRules.BagMl(o), pumpBags.GetValueOrDefault(o.ID), waiting.ContainsKey(o.ID), nowUtc),
						asked.TryGetValue(o.ID, out var ab) ? ab.No : null, asked.TryGetValue(o.ID, out var ab2) ? ab2.Stage : null);
				}).ToList();
				return new HospitalWardPatient(h.AdmissionId, h.ID, mask.Name(h.ID, h.Name), mask.NameEn(h.ID, h.NameEn!), h.Mrn, mask.Detail(h.ID, h.PhotoPath), h.Bed, h.Allergies, lines, tasks.Where(t => t.AdmissionId == h.AdmissionId).ToList(),
					patientHandovers.FirstOrDefault(x => x.AdmissionId == h.AdmissionId && x.ShiftDate == shiftDate && x.Shift == shift),
					patientHandovers.FirstOrDefault(x => x.AdmissionId == h.AdmissionId && x.ShiftDate == prev.Date && x.Shift == prev.Shift),
					weights.GetValueOrDefault(h.ID).Kg, weights.GetValueOrDefault(h.ID).On);
			}).ToList();
			int tasksDue = tasks.Count(t => t.DoneAt == null && t.DueAt <= nowUtc.AddHours(1));
			var handover = await _db.Set<HospitalShiftHandover>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.WardId == wardId && x.ShiftDate == shiftDate && x.Shift == shift, ct);
			var ids = entries.SelectMany(m => new[] { m.RecordedByEmployeeId, m.WitnessEmployeeId }).Concat(tasks.Select(t => t.DoneByEmployeeId)).Append(handover?.UpdatedByEmployeeId)
				.Concat(orders.Where(o => o.OrderMode != null).SelectMany(o => new[] { o.OrderedByEmployeeId, o.ReceivedByEmployeeId, o.SignedByEmployeeId }))   // SQL-129
				.Concat(patientHandovers.SelectMany(x => new[] { x.GivenByEmployeeId, x.AcceptedByEmployeeId }))   // SQL-131
				.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
			var people = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
			var (verbal, signHours) = await VerbalPolicyAsync(ctx, ct);
			return new HospitalNursingBoard(ward, patients, hoursUsed.ToList(), dueNow, overdue, tasksDue, shift, shiftDate, handover, people, verbal, signHours, await LateReasonMinutesAsync(ctx, ct), hangHours,
				await HospitalEwsResponseService.TrackedTasksAsync(_db, ctx.CompanyId, tasks.Where(t => t.DoneAt == null).Select(t => t.ID).ToList(), ct));
		}

		/// The colleagues who can witness a controlled drug: the company's active employees, the recorder excluded on save.
		public async Task<IReadOnlyList<(int Id, string Name, string? Photo, string? NameEn)>> StaffAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var rows = await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == ctx.CompanyId && e.IsActive).OrderBy(e => e.FullName).Take(500)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct);
			// the witness is chosen by face (the owner's rule)
			var photos = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(_db, ctx, rows.Select(e => e.ID), ct);
			return rows.Select(e => (e.ID, DisplayName.Of(e.FullName ?? "", e.FullNameEn), photos.GetValueOrDefault(e.ID), e.FullNameEn ?? e.FullName)).ToList();
		}

		/// `erVisitId` (sg93): the order is an emergency visit's - one dose, now (HospitalErMedicationRules); the visit must be
		/// open and its patient identified, and the input names no admission.
		public async Task<HospitalResult> AddOrderAsync(BusinessContext ctx, HospitalMedOrderInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default, int? erVisitId = null)
		{
			// SQL-129: the doctor writes an order (`consult`); a nurse takes a verbal one (`admit`) where the hospital allows it
			bool verbal = input.Mode != null;
			if (!await Can(ctx, verbal ? HospitalActions.Admit : HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (erVisitId != null)
			{
				if (input.AdmissionId != 0) return HospitalResult.Fail("not_found");   // an emergency order belongs to its visit only
				if (HospitalErMedicationRules.OrderRefusal(input.Infusion, input.AsNeeded, input.Hours, input.Controlled) is string erWhy) return HospitalResult.Fail(erWhy);
			}
			// an emergency dose has no hours: only the drug, the dose and the route are asked (the rule's no-schedule arm)
			var refusal = erVisitId != null ? HospitalNursingRules.OrderRefusal(input.Drug, input.Dose, input.Route, null, false, continuous: true)
				: HospitalNursingRules.OrderRefusal(input.Drug, input.Dose, input.Route, input.Hours, input.AsNeeded, input.Infusion);
			if (refusal != null) return HospitalResult.Fail(refusal);
			// SQL-148: a continuous infusion is checked here and its pump rate worked out here, whatever the screen showed
			var iv = input.Infusion ? input.Iv() : null;
			if (iv != null && HospitalIvRateRules.Refusal(iv, input.Route, input.AsNeeded) is HospitalIvRateRefusal ivWhy) return HospitalResult.Fail(ivWhy.Error, ivWhy.Args);
			if (verbal)
			{
				var (allowed, _) = await VerbalPolicyAsync(ctx, ct);
				bool doctor = input.PrescriberEmployeeId is int pe && await _db.HospitalPractitioners.OfEmployee(ctx.CompanyId, pe, activeOnly: true).AnyAsync(ct);
				if (HospitalVerbalOrderRules.Refusal(allowed, input.Mode, input.PrescriberEmployeeId, doctor, employeeId, input.ReadBack) is string vr) return HospitalResult.Fail(vr);
			}
			int? admissionId = null; int patientId;
			if (erVisitId is int ev)
			{
				var (why, pid) = await new HospitalErMedicationService(_db, _access).OpenAsync(ctx, ev, ct);
				if (why != null) return HospitalResult.Fail(why);
				patientId = pid;
			}
			else
			{
				var adm = await AdmissionAsync(ctx, input.AdmissionId, ct);
				if (adm == null) return HospitalResult.Fail("not_found");
				admissionId = adm.ID; patientId = adm.PatientId;
			}
			if (input.ItemId is int item && !await _db.Items.AnyAsync(i => i.ID == item && i.CompanyID == ctx.CompanyId, ct))
				return HospitalResult.Fail("not_found");
			var o = new HospitalMedOrder
			{
				CompanyId = ctx.CompanyId, AdmissionId = admissionId, ErVisitId = erVisitId, PatientId = patientId, Drug = Clip(input.Drug, 200)!, ItemId = input.ItemId, Dose = Clip(input.Dose, 60)!,
				Route = input.Route, Hours = erVisitId != null || input.AsNeeded || input.Infusion ? null : HospitalNursingRules.FormatHours(HospitalNursingRules.ParseHours(input.Hours)!),
				AsNeeded = erVisitId == null && input.AsNeeded,
				Controlled = input.Controlled, Note = Clip(input.Note, 300), StartAt = nowUtc, OrderedByEmployeeId = employeeId, CreatedAt = nowUtc,
			};
			if (verbal)
			{
				// the order is the doctor's; the nurse took it and read it back
				o.OrderMode = input.Mode; o.OrderedByEmployeeId = input.PrescriberEmployeeId; o.ReceivedByEmployeeId = employeeId; o.ReadBackAt = nowUtc;
			}
			// GAP-2: the dose kept as numbers too ("٥٠٠ مجم" → 500 mg); the text stays as the doctor wrote it
			if (HospitalDrugSafetyRules.ParseDose(input.Dose) is var (amount, unit)) { o.DoseAmount = amount; o.DoseUnit = unit; }
			if (iv != null)
			{
				// what each unit needs, and nothing else: the weight only for mcg/kg/min, the strength only for a dose rate
				bool doseRate = iv.Unit != HospitalIvRateUnit.MlH;
				o.RateValue = Math.Round(iv.Rate!.Value, 3, MidpointRounding.AwayFromZero); o.RateUnit = iv.Unit;
				o.WeightKg = iv.Unit == HospitalIvRateUnit.McgKgMin ? Math.Round(iv.WeightKg!.Value, 2, MidpointRounding.AwayFromZero) : null;
				o.ConcAmount = doseRate ? Math.Round(iv.ConcAmount!.Value, 4, MidpointRounding.AwayFromZero) : null;
				o.ConcUnit = doseRate ? iv.ConcUnit : null;
				o.ConcVolumeMl = doseRate ? Math.Round(iv.ConcVolumeMl!.Value, 2, MidpointRounding.AwayFromZero) : null;
				o.RateMlH = HospitalIvRateRules.MlH(o.RateValue, o.RateUnit, o.WeightKg, o.ConcAmount, o.ConcUnit, o.ConcVolumeMl);
				o.VtbiMl = iv.VtbiMl is decimal t ? Math.Round(t, 2, MidpointRounding.AwayFromZero) : null;
				o.DurationMin = iv.DurationMin;
			}
			_db.Set<HospitalMedOrder>().Add(o);
			await _db.SaveChangesAsync(ct); return HospitalResult.Success(o.ID);
		}

		/// SQL-129: the doctor who gave a verbal order signs it (once).
		public async Task<HospitalResult> SignOrderAsync(BusinessContext ctx, int orderId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var o = await Orders(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == orderId, ct);
			if (o == null) return HospitalResult.Fail("not_found");
			if (HospitalVerbalOrderRules.SignRefusal(o, employeeId) is string why) return HospitalResult.Fail(why);
			int n = await Orders(ctx).Where(x => x.ID == orderId && x.OrderMode != null && x.SignedAt == null && x.OrderedByEmployeeId == employeeId)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.SignedAt, (DateTime?)nowUtc).SetProperty(x => x.SignedByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(orderId) : HospitalResult.Fail(HospitalVerbalOrderRules.AlreadySigned);
		}

		public async Task<HospitalResult> StopOrderAsync(BusinessContext ctx, int orderId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (!await Orders(ctx).AnyAsync(o => o.ID == orderId, ct)) return HospitalResult.Fail("not_found");
			int n = await Orders(ctx).Where(o => o.ID == orderId && o.Status == HospitalMedOrderStatus.Active).ExecuteUpdateAsync(u => u
				.SetProperty(o => o.Status, HospitalMedOrderStatus.Stopped).SetProperty(o => o.StoppedAt, nowUtc).SetProperty(o => o.StoppedByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(orderId) : HospitalResult.Fail("This order is already stopped");
		}

		/// Records what happened to one dose - the station's door. SQL-151: the Start of a continuous infusion takes the oldest
		/// bag the pharmacy sent and the ward received: it goes through that delivery's Administered step, so the bag is
		/// started and charged once, by the delivery path. With no such bag the Start stands (an emergency bag from ward
		/// stock) but is never silent: the MAR start keeps NotFromPharmacy, the confirm and the line say it is not charged.
		/// The delivery path itself records through RecordCoreAsync, the other door (HospitalInfusionFillTests pins both).
		public async Task<HospitalResult> RecordAsync(BusinessContext ctx, HospitalMarInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			// sg101: a dose whose delivery is on its way is given FROM that delivery (its step 5 charges it once): the chart
			// refuses it and names the delivery. An emergency dose the department received keeps its own door below (sg93),
			// and a continuous infusion its bag rule (SQL-151).
			if (input.Status == HospitalMarStatus.Given && await Orders(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == input.OrderId, ct) is { } og
				&& !HospitalInfusionRules.IsContinuous(og))
			{
				var onItsWay = await _db.Set<HospitalMedDelivery>().AsNoTracking()
					.Where(d => d.CompanyId == ctx.CompanyId && d.MedOrderId == og.ID && d.CancelledAt == null && d.Stage < HospitalMedStage.Administered)
					.OrderBy(d => d.ID).Select(d => new { d.DeliveryNo, d.Stage }).ToListAsync(ct);
				bool erDoor = input.DueAt == null && HospitalErMedicationRules.IsEr(og) && onItsWay.Any(d => d.Stage == HospitalMedStage.Received);
				if (onItsWay.Count > 0 && !erDoor) return HospitalResult.Fail(HospitalMedRoutingRules.OnItsWay, onItsWay[0].DeliveryNo);
			}
			if (input.DueAt == null && input.Status == HospitalMarStatus.Given)
			{
				if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
				var o = await Orders(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == input.OrderId, ct);
				// sg93: an emergency dose the pharmacy sent and the department received is given THROUGH its delivery, the only
				// place a dose is charged; with no such delivery it is the department's own stock - recorded, not charged
				if (o != null && HospitalErMedicationRules.IsEr(o) && !HospitalInfusionRules.IsContinuous(o))
				{
					var sent = await _db.Set<HospitalMedDelivery>().AsNoTracking()
						.Where(d => d.CompanyId == ctx.CompanyId && d.MedOrderId == o.ID && d.CancelledAt == null && d.Stage == HospitalMedStage.Received)
						.OrderBy(d => d.ID).Select(d => (int?)d.ID).FirstOrDefaultAsync(ct);
					if (sent is int sid)
					{
						if (_services == null) return HospitalResult.Fail(HospitalInfusionRules.StartFromItsDelivery);
						var given = await ActivatorUtilities.CreateInstance<HospitalMedRoutingService>(_services).StepAsync(ctx, sid, new HospitalMedStepInput
						{
							Stage = HospitalMedStage.Administered, WitnessEmployeeId = input.WitnessEmployeeId, Wristband = input.Wristband, Pack = input.Pack,
							ScanOverride = input.ScanOverride,
						}, employeeId, null, nowUtc, ct);
						if (!given.Ok) return given;
						var entry = await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.ID == sid).Select(d => d.MarEntryId).FirstOrDefaultAsync(ct);
						return given with { Id = entry ?? sid };   // sg97: the routing's notice (where the charge went) travels with it
					}
				}
				if (o != null && HospitalInfusionRules.IsContinuous(o))
				{
					var bag = await _db.Set<HospitalMedDelivery>().AsNoTracking()
						.Where(d => d.CompanyId == ctx.CompanyId && d.MedOrderId == o.ID && d.CancelledAt == null && d.Stage == HospitalMedStage.Received)
						.OrderBy(d => d.ReceivedAt).ThenBy(d => d.ID).Select(d => (int?)d.ID).FirstOrDefaultAsync(ct);
					if (bag is int id)
					{
						if (_services == null) return HospitalResult.Fail(HospitalInfusionRules.StartFromItsDelivery);
						var done = await ActivatorUtilities.CreateInstance<HospitalMedRoutingService>(_services).StepAsync(ctx, id, new HospitalMedStepInput
						{
							Stage = HospitalMedStage.Administered, WitnessEmployeeId = input.WitnessEmployeeId, Wristband = input.Wristband, Pack = input.Pack,
							ScanOverride = input.ScanOverride,
						}, employeeId, null, nowUtc, ct);
						if (!done.Ok) return done;
						var mar = await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.ID == id).Select(d => d.MarEntryId).FirstOrDefaultAsync(ct);
						return HospitalResult.Success(mar ?? id);
					}
					input.Reason = HospitalInfusionRules.NotFromPharmacy;
				}
			}
			return await RecordCoreAsync(ctx, input, employeeId, nowUtc, ct);
		}

		/// The MAR entry itself. A scheduled dose must be one of the order's own doses; only one answer lands.
		internal async Task<HospitalResult> RecordCoreAsync(BusinessContext ctx, HospitalMarInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var o = await Orders(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == input.OrderId, ct);
			if (o == null) return HospitalResult.Fail("not_found");
			// sg93: an emergency dose needs its visit open; a ward dose its stay
			bool er = HospitalErMedicationRules.IsEr(o);
			if (er) { if ((await new HospitalErMedicationService(_db, _access).OpenAsync(ctx, o.ErVisitId!.Value, ct)).Refusal is string erWhy) return HospitalResult.Fail(erWhy); }
			else if (o.AdmissionId is not int stay || await AdmissionAsync(ctx, stay, ct) == null) return HospitalResult.Fail("The patient is no longer admitted");
			DateTime? due = input.DueAt == null ? null : DateTime.SpecifyKind(input.DueAt.Value, DateTimeKind.Utc);
			if (o.AsNeeded && due != null) return HospitalResult.Fail("An as-needed dose has no scheduled time");
			// an emergency dose is one answer, now: no scheduled time, and only while its order is still active
			if (er && due != null) return HospitalResult.Fail("This is not one of the order's doses");
			if (er && o.Status != HospitalMedOrderStatus.Active) return HospitalResult.Fail(HospitalErMedicationRules.AlreadyGiven);
			// SQL-148: a continuous infusion is STARTED, with no due time and no reason, and not again while it runs
			bool continuous = HospitalInfusionRules.IsContinuous(o);
			if (continuous)
			{
				var (lastStart, lastEnd, lastPauses) = due != null ? (null, null, null) : await InfusionAsync(ctx, o.ID, ct);
				if (HospitalInfusionRules.RecordRefusal(o, due, input.Status, lastStart, nowUtc, lastEnd, lastPauses) is string iw) return HospitalResult.Fail(iw);
			}
			// H270: a scheduled order's dose OUTSIDE its hours (the first dose now, when the order came after today's hour) is
			// given with its reason - the owner's walk-through found no way to give the first dose of a morning order
			if (!er && !o.AsNeeded && !continuous && due == null && (input.Status != HospitalMarStatus.Given || string.IsNullOrWhiteSpace(input.Reason)))
				return HospitalResult.Fail("A dose outside the order's hours is given with its reason");
			if (due is DateTime d)
			{
				var hours = HospitalNursingRules.DoseHours(o);
				var wardDay = UtcToWard(d).Date;
				if (!HospitalNursingRules.DosesOn(wardDay, hours, o.StartAt, o.StoppedAt, WardToUtc).Contains(d)) return HospitalResult.Fail("This is not one of the order's doses");
			}
			else if (o.Status != HospitalMedOrderStatus.Active) return HospitalResult.Fail("This order is stopped");
			// D2: a dose given from the paper copy during an outage is entered afterwards with the time it was really given -
			// a scheduled ward dose only, inside a recorded outage; its timing rules read that time, not the moment of entry
			DateTime? givenUtc = null;
			if (input.GivenAt is DateTime ga)
			{
				givenUtc = WardToUtc(DateTime.SpecifyKind(ga, DateTimeKind.Unspecified));
				if (er || continuous) return HospitalResult.FailAt(HospitalDowntimeRules.FGivenAt, HospitalDowntimeRules.GivenOnlyScheduled);
				var outages = await new HospitalDowntimeReentryService(_db, _access).OutagesAsync(ctx.CompanyId, ct);
				if (HospitalDowntimeRules.GivenAtRefusal(givenUtc.Value, due, input.Status, nowUtc, outages) is string gw) return HospitalResult.FailAt(HospitalDowntimeRules.FGivenAt, gw);
				// no bedside scan was possible on paper: the scan log keeps why
				if (!HospitalBedsideScanRules.Scanned(input.Wristband, input.Pack) && string.IsNullOrWhiteSpace(input.ScanOverride)) input.ScanOverride = HospitalDowntimeRules.PaperScan;
			}
			var refusal = HospitalNursingRules.RecordRefusal(input.Status, input.Reason, o.Controlled, employeeId, input.WitnessEmployeeId, due, givenUtc ?? nowUtc,
				due == null ? null : await LateReasonMinutesAsync(ctx, ct));
			if (refusal != null) return HospitalResult.Fail(refusal);
			if (input.WitnessEmployeeId is int w && !await _db.Employee.AnyAsync(e => e.ID == w && e.EmpCompanyID == ctx.CompanyId && e.IsActive, ct)) return HospitalResult.Fail("not_found");
			// H205: a dose GIVEN is scanned at the bedside (wristband + pack), or given with the reason it could not be
			HospitalBedsideScan? scan = null;
			if (input.Status == HospitalMarStatus.Given)
			{
				if (HospitalBedsideScanRules.Scanned(input.Wristband, input.Pack))
				{
					var mrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == o.PatientId && p.CompanyId == ctx.CompanyId).Select(p => p.Mrn).FirstAsync(ct);
					var (why, args, code) = await HospitalBedsideScanCheck.MedicationAsync(_db, ctx, o, mrn, input.Wristband!, input.Pack!, nowUtc, ct);
					if (why != null && !(why == HospitalBedsideScanRules.NoItem && !string.IsNullOrWhiteSpace(input.ScanOverride)))
					{
						// the scan that stopped the dose is kept: it is the near-miss the safety committee reads
						_db.Add(HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.Medication, o.PatientId, o.AdmissionId, o.ID, input.Wristband, input.Pack, code,
							HospitalBedsideScanOutcome.Refused, HospitalBedsideScanCheck.Pack(why, args), employeeId, nowUtc));
						try { await _db.SaveChangesAsync(ct); } catch (DbUpdateException) { }
						return HospitalResult.Fail(why, args);
					}
					scan = why == null
						? HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.Medication, o.PatientId, o.AdmissionId, o.ID, input.Wristband, input.Pack, code, HospitalBedsideScanOutcome.Matched, null, employeeId, nowUtc)
						: HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.Medication, o.PatientId, o.AdmissionId, o.ID, input.Wristband, input.Pack, code, HospitalBedsideScanOutcome.Override, input.ScanOverride, employeeId, nowUtc);
				}
				else if (string.IsNullOrWhiteSpace(input.ScanOverride)) return HospitalResult.Fail(HospitalBedsideScanRules.ScanOrReason);
				else scan = HospitalBedsideScanCheck.Row(ctx, HospitalBedsideScanKind.Medication, o.PatientId, o.AdmissionId, o.ID, input.Wristband, input.Pack, null,
					HospitalBedsideScanOutcome.Override, input.ScanOverride, employeeId, nowUtc);
			}
			// sg93: an emergency order takes ONE answer - its order stops with it, taken first and conditionally (two hands cannot
			// both answer), in one transaction with the entry (joined when the delivery path is already in one)
			await using var erTx = er ? await ScopedTx.BeginOrJoinAsync(_db) : null;
			if (er)
			{
				int stopped = await Orders(ctx).Where(x => x.ID == o.ID && x.Status == HospitalMedOrderStatus.Active).ExecuteUpdateAsync(u => u
					.SetProperty(x => x.Status, HospitalMedOrderStatus.Stopped).SetProperty(x => x.StoppedAt, nowUtc).SetProperty(x => x.StoppedByEmployeeId, employeeId), ct);
				if (stopped != 1) { await erTx!.RollbackAsync(); return HospitalResult.Fail(HospitalErMedicationRules.AlreadyGiven); }
			}
			var m = new HospitalMarEntry
			{
				CompanyId = ctx.CompanyId, OrderId = o.ID, PatientId = o.PatientId, DueAt = due, Status = input.Status, Reason = Clip(input.Reason, 300),
				RecordedAt = nowUtc, RecordedByEmployeeId = employeeId, WitnessEmployeeId = input.Status == HospitalMarStatus.Given ? input.WitnessEmployeeId : null,
				GivenAt = givenUtc,
			};
			_db.Set<HospitalMarEntry>().Add(m);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				_db.Entry(m).State = EntityState.Detached;
				if (erTx != null) await erTx.RollbackAsync();
				return HospitalResult.Fail("This dose is already recorded");
			}
			if (scan != null)
			{
				scan.DoneId = m.ID;
				_db.Add(scan);
				try { await _db.SaveChangesAsync(ct); }
				catch (Microsoft.Data.SqlClient.SqlException) { _db.Entry(scan).State = EntityState.Detached; }   // the scan log not installed: the dose stands
				catch (DbUpdateException) { _db.Entry(scan).State = EntityState.Detached; }
			}
			if (erTx != null) await erTx.CommitAsync();
			return HospitalResult.Success(m.ID);
		}

		/// SQL-148/149/150: the infusions' last starts (with the start's reason: SQL-151 NotFromPharmacy), last recorded ends,
		/// and pauses and resumes - the board's and the cart fill's one reading.
		private async Task<(Dictionary<int, (DateTime At, string? Reason)> Starts, Dictionary<int, HospitalInfusionEnd> Ends, Dictionary<int, List<HospitalInfusionPause>> Pauses)> InfusionHistoryAsync(
			BusinessContext ctx, List<int> contIds, CancellationToken ct)
		{
			if (contIds.Count == 0) return (new(), new(), new());
			var starts = (await Mar(ctx).AsNoTracking().Where(m => contIds.Contains(m.OrderId) && m.DueAt == null && m.Status == HospitalMarStatus.Given)
					.Select(m => new { m.OrderId, m.RecordedAt, m.Reason }).ToListAsync(ct))
				.GroupBy(m => m.OrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.RecordedAt).Select(m => (m.RecordedAt, m.Reason)).First());
			var ends = (await Mar(ctx).AsNoTracking()
					.Where(m => contIds.Contains(m.OrderId) && m.Status == HospitalMarStatus.Ended && m.EndAt != null)
					.Select(m => new { m.OrderId, m.EndAt, m.Reason, m.VolumeMl }).ToListAsync(ct))
				.GroupBy(m => m.OrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.EndAt).Select(m => new HospitalInfusionEnd(m.EndAt!.Value, m.Reason ?? "", m.VolumeMl)).First());
			var pauses = (await Mar(ctx).AsNoTracking()
					.Where(m => contIds.Contains(m.OrderId) && (m.Status == HospitalMarStatus.Paused || m.Status == HospitalMarStatus.Resumed))
					.Select(m => new { m.OrderId, m.RecordedAt, m.Status, m.Reason }).ToListAsync(ct))
				.GroupBy(m => m.OrderId).ToDictionary(g => g.Key, g => g.Select(m => new HospitalInfusionPause(m.RecordedAt, m.Status == HospitalMarStatus.Paused, m.Reason)).ToList());
			return (starts, ends, pauses);
		}

		/// Pump bag reading (no schema; after SQL-151): for each continuous infusion, the newest reading of its running bag from the pump the order was
		/// programmed on - the order's newest Verified programme sent for this bag, and that pump's newest reading after it
		/// (HospitalBagLeftRules.SameBag checks the bag). None when the pump tables are not created.
		private async Task<Dictionary<int, HospitalPumpBagReading>> PumpBagReadingsAsync(BusinessContext ctx, IReadOnlyDictionary<int, DateTime> bagStarts, CancellationToken ct)
		{
			var result = new Dictionary<int, HospitalPumpBagReading>();
			if (bagStarts.Count == 0) return result;
			try
			{
				var ids = bagStarts.Keys.ToList();
				var from = bagStarts.Values.Min() - HospitalBagLeftRules.ProgramGrace;
				var programmes = (await _db.Set<HospitalPumpProgram>().AsNoTracking()
						.Where(p => p.CompanyId == ctx.CompanyId && ids.Contains(p.OrderId) && p.Status == HospitalPumpProgramStatus.Verified && p.SentAt >= from)
						.Select(p => new { p.OrderId, p.Device, p.AdmissionId, p.SentAt }).ToListAsync(ct))
					.GroupBy(p => p.OrderId).Select(g => g.OrderByDescending(p => p.SentAt).First())
					.Where(p => p.SentAt >= bagStarts[p.OrderId] - HospitalBagLeftRules.ProgramGrace).ToList();
				foreach (var p in programmes)
				{
					// the pump's next programme, for any patient, closes this one's readings
					var next = await _db.Set<HospitalPumpProgram>().AsNoTracking()
						.Where(x => x.CompanyId == ctx.CompanyId && x.Device == p.Device && x.SentAt > p.SentAt && x.Status != HospitalPumpProgramStatus.Rejected && x.Status != HospitalPumpProgramStatus.Failed)
						.OrderBy(x => x.SentAt).Select(x => (DateTime?)x.SentAt).FirstOrDefaultAsync(ct);
					var q = _db.Set<HospitalTherapyReading>().AsNoTracking()
						.Where(x => x.CompanyId == ctx.CompanyId && x.Device == p.Device && x.DeviceKind == HospitalTherapyDeviceKind.Pump && x.Status == HospitalTherapyReadingStatus.Shown
							&& x.AdmissionId == p.AdmissionId && x.ReceivedAt >= p.SentAt);
					if (next is DateTime n) q = q.Where(x => x.ReceivedAt < n);
					var r = await q.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.ID)
						.Select(x => new { x.TakenAt, x.ReceivedAt, x.RateMlH, x.VolumeInfusedMl, x.VtbiMl }).FirstOrDefaultAsync(ct);
					if (r == null) continue;
					// the pump's own time when it is not ahead of the receiver's (a pump clock running fast must not look fresh)
					var readAt = r.TakenAt is DateTime t && t <= r.ReceivedAt ? t : r.ReceivedAt;
					var reading = new HospitalPumpBagReading(p.OrderId, p.SentAt, next, readAt, r.RateMlH, r.VolumeInfusedMl, r.VtbiMl);
					if (HospitalBagLeftRules.SameBag(reading, p.OrderId, bagStarts[p.OrderId])) result[p.OrderId] = reading;
				}
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number == 208) { _db.ChangeTracker.Clear(); }
			return result;
		}

		/// SQL-151: where each continuous infusion among these orders stands now (the cart fill counts its bags from it).
		public async Task<Dictionary<int, HospitalInfusionNow>> InfusionsNowAsync(BusinessContext ctx, IReadOnlyCollection<HospitalMedOrder> orders, DateTime nowUtc, CancellationToken ct = default)
		{
			var cont = orders.Where(HospitalInfusionRules.IsContinuous).ToList();
			var (starts, ends, pauses) = await InfusionHistoryAsync(ctx, cont.Select(o => o.ID).ToList(), ct);
			return cont.ToDictionary(o => o.ID, o => HospitalInfusionRules.Now(o, starts.TryGetValue(o.ID, out var st) ? st.At : null, nowUtc, ends.GetValueOrDefault(o.ID), pauses.GetValueOrDefault(o.ID)));
		}

		/// SQL-148/149/150: a continuous infusion's last start, its last recorded end, and the current bag's pauses and resumes.
		private async Task<(DateTime? Start, HospitalInfusionEnd? End, List<HospitalInfusionPause>? Pauses)> InfusionAsync(BusinessContext ctx, int orderId, CancellationToken ct)
		{
			var start = await Mar(ctx).AsNoTracking().Where(m => m.OrderId == orderId && m.DueAt == null && m.Status == HospitalMarStatus.Given)
				.OrderByDescending(m => m.RecordedAt).Select(m => (DateTime?)m.RecordedAt).FirstOrDefaultAsync(ct);
			var end = await Mar(ctx).AsNoTracking().Where(m => m.OrderId == orderId && m.Status == HospitalMarStatus.Ended && m.EndAt != null)
				.OrderByDescending(m => m.EndAt).Select(m => new { m.EndAt, m.Reason, m.VolumeMl }).FirstOrDefaultAsync(ct);
			var pauses = start is not DateTime s ? null : (await Mar(ctx).AsNoTracking()
					.Where(m => m.OrderId == orderId && m.RecordedAt >= s && (m.Status == HospitalMarStatus.Paused || m.Status == HospitalMarStatus.Resumed))
					.Select(m => new { m.RecordedAt, m.Status, m.Reason }).ToListAsync(ct))
				.Select(m => new HospitalInfusionPause(m.RecordedAt, m.Status == HospitalMarStatus.Paused, m.Reason)).ToList();
			return (start, end == null ? null : new HospitalInfusionEnd(end.EndAt!.Value, end.Reason ?? "", end.VolumeMl), pauses);
		}

		/// SQL-150: the board's line warns of a bag hung past the hospital's hours.
		private static HospitalInfusionNow Hang(HospitalInfusionNow now, DateTime nowUtc, int hangHours) =>
			HospitalInfusionRules.HangsTooLong(now, nowUtc, hangHours) ? now with { LongHang = true } : now;

		/// SQL-150: the order of a continuous infusion on an admitted patient, and where it stands now (null + why = refused).
		private async Task<(HospitalMedOrder? Order, HospitalInfusionNow? Now, string? Refusal)> InfusionOrderAsync(BusinessContext ctx, int orderId, DateTime nowUtc, CancellationToken ct)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return (null, null, "forbidden");
			var o = await Orders(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == orderId, ct);
			if (o == null || !HospitalInfusionRules.IsContinuous(o)) return (null, null, "not_found");
			if (o.AdmissionId is not int stay || await AdmissionAsync(ctx, stay, ct) == null) return (null, null, "The patient is no longer admitted");   // sg93: an infusion is a stay's
			var (start, end, pauses) = await InfusionAsync(ctx, o.ID, ct);
			return (o, HospitalInfusionRules.Now(o, start, nowUtc, end, pauses), null);
		}

		private async Task<HospitalResult> AddInfusionEntryAsync(BusinessContext ctx, HospitalMedOrder o, string status, string reason, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			var m = new HospitalMarEntry { CompanyId = ctx.CompanyId, OrderId = o.ID, PatientId = o.PatientId, DueAt = null, Status = status, Reason = Clip(reason, 300), RecordedAt = nowUtc, RecordedByEmployeeId = employeeId };
			_db.Set<HospitalMarEntry>().Add(m);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.Entry(m).State = EntityState.Detached; return HospitalResult.Fail("The change could not be saved"); }
			return HospitalResult.Success(m.ID);
		}

		/// SQL-150: the nurse pauses a running infusion - the same bag stays up. One MAR entry with the reason's code; the
		/// pump is not commanded (the nurse pauses it by hand), nothing is charged and no stock moves.
		public async Task<HospitalResult> PauseInfusionAsync(BusinessContext ctx, HospitalInfusionPauseInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var (o, now, refused) = await InfusionOrderAsync(ctx, input.OrderId, nowUtc, ct);
			if (refused != null) return HospitalResult.Fail(refused);
			if (HospitalInfusionRules.PauseRefusal(now!, input.Reason) is { } r) return HospitalResult.Fail(r.Error, r.Args);
			return await AddInfusionEntryAsync(ctx, o!, HospitalMarStatus.Paused, input.Reason!, employeeId, nowUtc, ct);
		}

		/// SQL-150: the nurse resumes a paused infusion at the bedside - the wristband, or why it could not be scanned (kept
		/// after a tab). Not a start: no new bag, no charge.
		public async Task<HospitalResult> ResumeInfusionAsync(BusinessContext ctx, HospitalInfusionResumeInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var (o, now, refused) = await InfusionOrderAsync(ctx, input.OrderId, nowUtc, ct);
			if (refused != null) return HospitalResult.Fail(refused);
			if (HospitalInfusionRules.ResumeRefusal(now!) is string rw) return HospitalResult.Fail(rw);
			var (bad, why) = await BedsideWristbandAsync(ctx, o!, input.Wristband, input.ScanOverride, ct);
			if (bad != null) return HospitalResult.Fail(bad);
			return await AddInfusionEntryAsync(ctx, o!, HospitalMarStatus.Resumed, why == null ? HospitalMarStatus.Resumed : HospitalMarStatus.Resumed + "\t" + why, employeeId, nowUtc, ct);
		}

		/// SQL-149/150: the bedside wristband of an infusion's patient, or why it could not be scanned (null + null = scanned).
		private async Task<(string? Refusal, string? Why)> BedsideWristbandAsync(BusinessContext ctx, HospitalMedOrder o, string? wristband, string? scanOverride, CancellationToken ct)
		{
			string? why = Clip(scanOverride, 200);
			if (!string.IsNullOrWhiteSpace(wristband))
			{
				var mrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == o.PatientId && p.CompanyId == ctx.CompanyId).Select(p => p.Mrn).FirstAsync(ct);
				return HospitalBedsideScanRules.WristbandMatches(wristband, mrn) ? (null, null) : (HospitalBedsideScanRules.WrongPatient, null);
			}
			return why == null ? (HospitalInfusionRules.WristOrReason, null) : (null, why);
		}

		/// SQL-149: the nurse records a continuous infusion's actual end - the bag finished, or the line was removed - with
		/// its time and, if measured, the volume infused, at the bedside (the wristband, or why it could not be scanned).
		/// One MAR entry; nothing is charged and no stock moves: the bag was charged when it was delivered.
		public async Task<HospitalResult> EndInfusionAsync(BusinessContext ctx, HospitalInfusionEndInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var (o, now, refused) = await InfusionOrderAsync(ctx, input.OrderId, nowUtc, ct);
			if (refused != null) return HospitalResult.Fail(refused);
			DateTime endUtc = input.EndAt is DateTime w ? WardToUtc(DateTime.SpecifyKind(w, DateTimeKind.Unspecified)) : nowUtc;
			decimal? volume = input.VolumeMl is decimal v ? Math.Round(v, 2, MidpointRounding.AwayFromZero) : null;
			if (HospitalInfusionRules.EndRefusal(now!, input.Reason, endUtc, volume, nowUtc) is { } r) return HospitalResult.Fail(r.Error, r.Args);
			var (bad, why) = await BedsideWristbandAsync(ctx, o!, input.Wristband, input.ScanOverride, ct);
			if (bad != null) return HospitalResult.Fail(bad);
			var m = new HospitalMarEntry
			{
				CompanyId = ctx.CompanyId, OrderId = o!.ID, PatientId = o.PatientId, DueAt = null, Status = HospitalMarStatus.Ended,
				Reason = why == null ? input.Reason : input.Reason + "\t" + why, RecordedAt = nowUtc, RecordedByEmployeeId = employeeId, EndAt = endUtc, VolumeMl = volume,
			};
			_db.Set<HospitalMarEntry>().Add(m);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.Entry(m).State = EntityState.Detached; return HospitalResult.Fail("The change could not be saved"); }
			return HospitalResult.Success(m.ID);
		}

		public async Task<HospitalResult> AddTaskAsync(BusinessContext ctx, int admissionId, string? title, DateTime dueUtc, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			if (string.IsNullOrWhiteSpace(title)) return HospitalResult.Fail("Write the task");
			var adm = await AdmissionAsync(ctx, admissionId, ct);
			if (adm == null) return HospitalResult.Fail("not_found");
			var t = new HospitalNursingTask { CompanyId = ctx.CompanyId, AdmissionId = adm.ID, PatientId = adm.PatientId, Title = Clip(title, 200)!, DueAt = DateTime.SpecifyKind(dueUtc, DateTimeKind.Utc), CreatedAt = nowUtc, CreatedByEmployeeId = employeeId };
			_db.Set<HospitalNursingTask>().Add(t);
			await _db.SaveChangesAsync(ct); return HospitalResult.Success(t.ID);
		}

		public async Task<HospitalResult> DoneTaskAsync(BusinessContext ctx, int taskId, int? employeeId, DateTime nowUtc, CancellationToken ct = default, string? note = null)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			if (!await Tasks(ctx).AnyAsync(t => t.ID == taskId, ct)) return HospitalResult.Fail("not_found");
			// sg32: a task that carries an unanswered early-warning alert is its answer - ticked only with what was done
			if (await HospitalEwsResponseService.TrackedAlertAsync(_db, ctx.CompanyId, taskId, ct) is int alertId)
			{
				var said = HospitalEwsRules.CleanNote(note);
				if (said == null) return HospitalResult.Fail(HospitalEwsRules.NoteNeeded);
				if (said.Length > HospitalEwsRules.NoteMax) return HospitalResult.Fail(HospitalEwsRules.NoteTooLong);
				// the tick and the answer land together, in one transaction, or neither does
				return await HospitalEwsResponseService.TickAndAnswerAsync(_db, ctx.CompanyId, taskId, alertId, said, employeeId, nowUtc, ct);
			}
			int n = await Tasks(ctx).Where(t => t.ID == taskId && t.DoneAt == null).ExecuteUpdateAsync(u => u.SetProperty(t => t.DoneAt, nowUtc).SetProperty(t => t.DoneByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(taskId) : HospitalResult.Fail("This task is already done");
		}

		/// The handover of the current shift: one note per ward, date and shift, rewritten until the shift ends.
		/// SQL-131: the patient handovers of this shift and the one before, for these admissions. Empty until the slice is installed.
		private async Task<List<HospitalPatientHandover>> PatientHandoversAsync(BusinessContext ctx, List<int> admissions, DateTime shiftDate, string shift, (DateTime Date, string Shift) prev, CancellationToken ct)
		{
			if (admissions.Count == 0) return new();
			try
			{
				return await _db.Set<HospitalPatientHandover>().AsNoTracking()
					.Where(x => x.CompanyId == ctx.CompanyId && admissions.Contains(x.AdmissionId)
						&& ((x.ShiftDate == shiftDate && x.Shift == shift) || (x.ShiftDate == prev.Date && x.Shift == prev.Shift)))
					.ToListAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new(); }
		}

		/// SQL-131: the outgoing nurse writes (or corrects, until it is accepted) a patient's handover for the shift that ends.
		public async Task<HospitalResult> SavePatientHandoverAsync(BusinessContext ctx, HospitalPatientHandoverInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalHandoverRules.Refusal(input.Severity, input.Summary, input.Contingency) is string why) return HospitalResult.Fail(why);
			var adm = await AdmissionAsync(ctx, input.AdmissionId, ct);
			if (adm == null) return HospitalResult.Fail("not_found");
			int? wardId = await (from s in _db.HospitalBedStays.AsNoTracking()
								 join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
								 where s.CompanyId == ctx.CompanyId && s.AdmissionId == adm.ID && s.EndedAt == null
								 select (int?)r.WardId).FirstOrDefaultAsync(ct);
			if (wardId == null) return HospitalResult.Fail("not_found");
			var wardNow = UtcToWard(nowUtc);
			string shift = HospitalNursingRules.ShiftOf(wardNow); var date = HospitalNursingRules.ShiftDate(wardNow);
			var h = await _db.Set<HospitalPatientHandover>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.AdmissionId == adm.ID && x.ShiftDate == date && x.Shift == shift, ct);
			if (HospitalHandoverRules.EditRefusal(h) is string locked) return HospitalResult.Fail(locked);
			if (h == null) { h = new HospitalPatientHandover { CompanyId = ctx.CompanyId, AdmissionId = adm.ID, PatientId = adm.PatientId, ShiftDate = date, Shift = shift }; _db.Add(h); }
			h.WardId = wardId.Value; h.Severity = input.Severity!; h.Summary = Clip(input.Summary, 1000)!;
			h.Actions = Clip(input.Actions, 1000); h.Contingency = Clip(input.Contingency, 1000);
			h.GivenAt = nowUtc; h.GivenByEmployeeId = employeeId;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(h.ID);
		}

		/// SQL-131: a nurse of the following shift accepts the handover, saying back what they took over. Once, and never the giver.
		public async Task<HospitalResult> AcceptPatientHandoverAsync(BusinessContext ctx, int handoverId, string? synthesis, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var h = await _db.Set<HospitalPatientHandover>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == handoverId && x.CompanyId == ctx.CompanyId, ct);
			if (h == null) return HospitalResult.Fail("not_found");
			var wardNow = UtcToWard(nowUtc);
			if (HospitalHandoverRules.AcceptRefusal(h, employeeId, synthesis, HospitalNursingRules.ShiftDate(wardNow), HospitalNursingRules.ShiftOf(wardNow)) is string why) return HospitalResult.Fail(why);
			var said = Clip(synthesis, 500);
			int n = await _db.Set<HospitalPatientHandover>().Where(x => x.ID == h.ID && x.CompanyId == ctx.CompanyId && x.AcceptedAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.AcceptedAt, (DateTime?)nowUtc).SetProperty(x => x.AcceptedByEmployeeId, employeeId).SetProperty(x => x.Synthesis, said), ct);
			return n == 1 ? HospitalResult.Success(h.ID) : HospitalResult.Fail(HospitalHandoverRules.Accepted);
		}

		public async Task<HospitalResult> SaveHandoverAsync(BusinessContext ctx, int wardId, string? note, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			if (string.IsNullOrWhiteSpace(note)) return HospitalResult.Fail("Write the handover");
			if (!await _db.HospitalWards.AnyAsync(w => w.ID == wardId && w.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			var wardNow = UtcToWard(nowUtc);
			string shift = HospitalNursingRules.ShiftOf(wardNow); var date = HospitalNursingRules.ShiftDate(wardNow);
			var h = await _db.Set<HospitalShiftHandover>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.WardId == wardId && x.ShiftDate == date && x.Shift == shift, ct);
			if (h == null) { h = new HospitalShiftHandover { CompanyId = ctx.CompanyId, WardId = wardId, ShiftDate = date, Shift = shift }; _db.Set<HospitalShiftHandover>().Add(h); }
			h.Note = Clip(note, 2000)!; h.UpdatedAt = nowUtc; h.UpdatedByEmployeeId = employeeId;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(h.ID);
		}
	}
}
