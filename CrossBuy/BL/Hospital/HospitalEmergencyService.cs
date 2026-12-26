using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H13 — the emergency department.
	//
	//   · Arrival (`admit`, the desk's work): a known patient, or an unknown one by a label, with how they came
	//     and the complaint. One open visit per known patient.
	//   · Triage (`admit`): the ESI level with its vital signs (HospitalEmergencyRules.TriageRefusal); the danger-zone
	//     vitals are flagged, the nurse decides. Re-triage is allowed while the visit is open.
	//   · The board (`admit`): the bay (one of the department's own bays — never a facility bed, those are admission's; one open visit per bay), the doctor (H4), and
	//     the moves along the lanes (HospitalEmergencyRules.CanMove). Taking a patient into treatment with a doctor
	//     stamps SeenAt, the end of door-to-doctor.
	//   · Closing (`consult` — the doctor's decision; `admit` for a patient who left without being seen):
	//     the outcome and its note. Admission itself stays H3's (the accommodation window).
	//   · Batch 2b — the visit note and the bill: the first time a doctor has a KNOWN patient past the waiting room
	//     (HospitalEmergencyRules.OpensEncounter), the visit gets an appointment (InRoom, at the doctor's first free
	//     minute) and its draft encounter, in the move's own transaction. The doctor writes and signs that note on the
	//     consultation screen; signing bills the visit (the Emergency consultation fee, HospitalBillingService). A visit
	//     with a note closes only once it is signed; a patient admitted from here carries that bill into the stay.
	//     Nothing is posted here and no job runs. The entity reaches the model through HospitalEmergencyModel.Configure
	//     (wired in CrossDbContext).
	// ==========================================================================================

	public sealed class HospitalErArrivalInput
	{
		public int? PatientId { get; set; }
		public string? UnknownLabel { get; set; }
		public string ArrivalMode { get; set; } = HospitalErArrival.WalkIn;
		public string Complaint { get; set; } = "";
		public int? Esi { get; set; }
	}

	public sealed class HospitalErTriageInput
	{
		public int Esi { get; set; }
		public int? BpSystolic { get; set; }
		public int? BpDiastolic { get; set; }
		public int? HeartRate { get; set; }
		public int? RespRate { get; set; }
		public decimal? TemperatureC { get; set; }
		public int? SpO2 { get; set; }
		public int? PainScore { get; set; }
		public string? Note { get; set; }
	}

	public sealed record HospitalErRow(HospitalErVisit Visit, string? PatientName, string? PatientNameEn, string? Mrn, string? Photo, string? Sex, DateTime? BirthDate, string? Allergies,
		string? Bay, string? Doctor, string? DoctorEn, string? DoctorPhoto, int WaitMinutes, bool DangerZone, int? EncounterId = null, bool NoteSigned = false,
		HospitalObservation? LastSet = null);   // sg91: the visit's latest observation set (its score shows on the card)

	public sealed record HospitalErBayRow(HospitalErBay Bay, int? VisitId);

	public sealed class HospitalErBayInput
	{
		public int? Id { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string Zone { get; set; } = HospitalErZone.Acute;
		public int SortOrder { get; set; }
		public bool IsActive { get; set; } = true;
	}

	public sealed record HospitalErStats(int InDepartment, int Capacity, int? DoorToDoctorToday, int? LongestWaitMinutes, int? LongestWaitEsi, decimal? LeftWithoutBeingSeenRate30d);

	public sealed class HospitalEmergencyService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;

		public HospitalEmergencyService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		public const string ConcurrentChange = HospitalInsuranceService.ConcurrentChange;
		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalErVisit> Visits(BusinessContext ctx) => _db.Set<HospitalErVisit>().Where(v => v.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];
		private HospitalObservationService? _obs;
		/// sg91: the observation service on this same context, so a triage's set is saved in the triage's own SaveChanges.
		private HospitalObservationService Obs => _obs ??= new HospitalObservationService(_db, _access);
		/// The visit's triage vital signs as an observation set (no consciousness, no oxygen: triage does not take them).
		public static HospitalObservationInput TriageSet(HospitalErVisit v) => new()
		{
			RespRate = v.RespRate, SpO2 = v.SpO2, SystolicBp = v.BpSystolic, DiastolicBp = v.BpDiastolic, HeartRate = v.HeartRate,
			TempC = v.TemperatureC, PainScore = v.PainScore, Note = v.TriageNote is string n ? (n.Length > 300 ? n[..300] : n) : null,
		};

		private IQueryable<HospitalErBay> Bays(BusinessContext ctx) => _db.Set<HospitalErBay>().Where(b => b.CompanyId == ctx.CompanyId);

		/// The department's bays (active only, or all for the setup), with the open visit in each.
		public async Task<IReadOnlyList<HospitalErBayRow>> BaysAsync(BusinessContext ctx, bool activeOnly = true, CancellationToken ct = default)
		{
			var bays = await Bays(ctx).AsNoTracking().Where(b => !activeOnly || b.IsActive).OrderBy(b => b.SortOrder).ThenBy(b => b.Code).ToListAsync(ct);
			var used = await Visits(ctx).AsNoTracking().Where(v => v.Stage != HospitalErStage.Closed && v.BayId != null).Select(v => new { v.BayId, v.ID }).ToListAsync(ct);
			return bays.Select(b => new HospitalErBayRow(b, used.FirstOrDefault(u => u.BayId == b.ID)?.ID)).ToList();
		}

		public async Task<HospitalResult> SaveBayAsync(BusinessContext ctx, HospitalErBayInput input, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			var code = (input.Code ?? "").Trim().ToUpperInvariant();
			if (code.Length is 0 or > 20) return HospitalResult.Fail("Enter a code of up to 20 characters");
			if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.NameEn)) return HospitalResult.Fail("Enter the name in both languages");
			if (!HospitalErZone.All.Contains(input.Zone)) return HospitalResult.Fail("Choose the zone");
			int self = input.Id ?? 0;
			if (await Bays(ctx).AnyAsync(b => b.Code == code && b.ID != self, ct)) return HospitalResult.Fail("Another bay uses this code");
			HospitalErBay? bay;
			if (input.Id is int id)
			{
				bay = await Bays(ctx).FirstOrDefaultAsync(b => b.ID == id, ct);
				if (bay == null) return HospitalResult.Fail("not_found");
				if (!input.IsActive && bay.IsActive && await Visits(ctx).AnyAsync(v => v.BayId == id && v.Stage != HospitalErStage.Closed, ct))
					return HospitalResult.Fail("A patient is in this bay; move them before closing it");
			}
			else { bay = new HospitalErBay { CompanyId = ctx.CompanyId }; _db.Set<HospitalErBay>().Add(bay); }
			bay.Code = code; bay.Name = input.Name.Trim(); bay.NameEn = input.NameEn.Trim(); bay.Zone = input.Zone; bay.SortOrder = input.SortOrder; bay.IsActive = input.IsActive;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(bay.ID);
		}

		public async Task<IReadOnlyList<HospitalErRow>> BoardAsync(BusinessContext ctx, DateTime nowUtc, int? onlyId = null, CancellationToken ct = default)
		{
			var q = from v in Visits(ctx).AsNoTracking()
					join p0 in _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId) on v.PatientId equals p0.ID into ps
					from p in ps.DefaultIfEmpty()
					join b0 in Bays(ctx).AsNoTracking() on v.BayId equals b0.ID into bs
					from b in bs.DefaultIfEmpty()
					join d0 in _db.HospitalPractitioners.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId) on v.PractitionerId equals d0.ID into ds
					from d in ds.DefaultIfEmpty()
					join e0 in _db.HospitalEncounters.AsNoTracking().Where(e => e.CompanyId == ctx.CompanyId) on v.AppointmentId equals (int?)e0.AppointmentId into es
					from e in es.DefaultIfEmpty()
					where onlyId != null ? v.ID == onlyId : v.Stage != HospitalErStage.Closed
					select new { v, p, Bay = b == null ? null : b.Code, d, EncounterId = e == null ? (int?)null : e.ID, Signed = e != null && e.Status == HospitalEncounterStatus.Signed };
			var rows = await q.Take(300).ToListAsync(ct);
			var emps = rows.Where(x => x.d?.EmployeeId != null).Select(x => x.d!.EmployeeId!.Value).Distinct().ToList();
			var photos = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(_db, ctx, emps, ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // step 3: a restricted file the caller may not open shows by its number only
			// sg91: each visit's latest set (none before the slice is installed)
			var vids = rows.Select(x => x.v.ID).ToList();
			var lastSet = new Dictionary<int, HospitalObservation>();
			try
			{
				lastSet = (await _db.Set<HospitalObservation>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.ErVisitId != null && vids.Contains(o.ErVisitId.Value))
					.GroupBy(o => o.ErVisitId).Select(g => g.OrderByDescending(o => o.TakenAt).ThenByDescending(o => o.ID).First()).ToListAsync(ct))
					.ToDictionary(o => o.ErVisitId!.Value);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
			var list = rows.Select(x => new HospitalErRow(x.v, x.p == null ? null : mask.Name(x.p.ID, x.p.Name), x.p == null ? null : mask.NameEn(x.p.ID, x.p.NameEn), x.p?.Mrn, mask.Detail(x.p?.ID, x.p?.PhotoPath), x.p?.Sex, x.p?.BirthDate, x.p?.Allergies, x.Bay,
				x.d?.Name, x.d?.NameEn, x.d?.EmployeeId is int e ? photos.GetValueOrDefault(e) : null,
				HospitalEmergencyRules.WaitMinutes(x.v.ArrivedAt, x.v.SeenAt, x.v.ClosedAt ?? nowUtc),
				HospitalEmergencyRules.DangerZone(new HospitalErVitals(x.v.BpSystolic, x.v.HeartRate, x.v.RespRate, x.v.SpO2, x.v.TemperatureC)), x.EncounterId, x.Signed,
				lastSet.GetValueOrDefault(x.v.ID)));
			return HospitalEmergencyRules.BoardOrder(list, r => r.Visit.Esi, r => r.Visit.ArrivedAt).ToList();
		}

		public async Task<HospitalErStats> StatsAsync(BusinessContext ctx, DateTime dayStartUtc, DateTime nowUtc, CancellationToken ct = default)
		{
			var open = await Visits(ctx).AsNoTracking().Where(v => v.Stage != HospitalErStage.Closed).Select(v => new { v.ArrivedAt, v.SeenAt, v.Esi, v.Stage }).ToListAsync(ct);
			int capacity = (await BaysAsync(ctx, true, ct)).Count;
			var today = await Visits(ctx).AsNoTracking().Where(v => v.ArrivedAt >= dayStartUtc).Select(v => new HospitalErTimes(v.ArrivedAt, v.SeenAt, v.Stage, v.Outcome)).ToListAsync(ct);
			var month = await Visits(ctx).AsNoTracking().Where(v => v.ArrivedAt >= nowUtc.AddDays(-30)).Select(v => new HospitalErTimes(v.ArrivedAt, v.SeenAt, v.Stage, v.Outcome)).ToListAsync(ct);
			var waiting = open.Where(v => v.SeenAt == null).OrderBy(v => v.ArrivedAt).FirstOrDefault();
			return new HospitalErStats(open.Count, capacity, HospitalEmergencyRules.DoorToDoctor(today),
				waiting == null ? null : HospitalEmergencyRules.WaitMinutes(waiting.ArrivedAt, null, nowUtc), waiting?.Esi, HospitalEmergencyRules.LeftWithoutBeingSeenRate(month));
		}

		private async Task<string> NextNoAsync(BusinessContext ctx, CancellationToken ct)
		{
			var nos = await Visits(ctx).Where(v => v.VisitNo.StartsWith("ER-")).Select(v => v.VisitNo).ToListAsync(ct);
			int n = 0;
			foreach (var no in nos) if (int.TryParse(no.AsSpan(3), out var x) && x > n) n = x;
			return "ER-" + (n + 1).ToString("000000");
		}

		public async Task<HospitalResult> ArriveAsync(BusinessContext ctx, HospitalErArrivalInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			if (!HospitalErArrival.All.Contains(input.ArrivalMode)) return HospitalResult.Fail("Choose how the patient arrived");
			if (string.IsNullOrWhiteSpace(input.Complaint)) return HospitalResult.Fail("Enter the presenting complaint");
			if (input.Esi is < 1 or > 5) return HospitalResult.Fail("The triage level is 1 to 5");
			if (input.PatientId is int pid)
			{
				if (!await _db.HospitalPatients.AnyAsync(p => p.ID == pid && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
				if (await Visits(ctx).AnyAsync(v => v.PatientId == pid && v.Stage != HospitalErStage.Closed, ct)) return HospitalResult.Fail("This patient is already in the department");
			}
			else if (string.IsNullOrWhiteSpace(input.UnknownLabel)) return HospitalResult.Fail("Choose the patient, or describe the unknown patient");
			var v = new HospitalErVisit
			{
				CompanyId = ctx.CompanyId, VisitNo = await NextNoAsync(ctx, ct), PatientId = input.PatientId, UnknownLabel = input.PatientId == null ? Clip(input.UnknownLabel, 100) : null,
				ArrivalMode = input.ArrivalMode, Complaint = Clip(input.Complaint, 300)!, ArrivedAt = nowUtc, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId,
			};
			// ESI 1 is triaged on sight at the door: the arrival is the triage
			if (input.Esi == 1) { v.Esi = 1; v.TriagedAt = nowUtc; v.TriagedByEmployeeId = employeeId; v.Stage = HospitalErStage.Waiting; }
			_db.Set<HospitalErVisit>().Add(v);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.Entry(v).State = EntityState.Detached; return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(v.ID);
		}

		public async Task<HospitalResult> TriageAsync(BusinessContext ctx, int id, HospitalErTriageInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var v = await Visits(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			if (v.Stage == HospitalErStage.Closed) return HospitalResult.Fail("This visit is already closed");
			var vitals = new HospitalErVitals(input.BpSystolic, input.HeartRate, input.RespRate, input.SpO2, input.TemperatureC);
			var refusal = HospitalEmergencyRules.TriageRefusal(input.Esi, vitals);
			if (refusal != null) return HospitalResult.Fail(refusal);
			if (input.PainScore is < 0 or > 10) return HospitalResult.Fail("The pain score is 0 to 10");
			v.Esi = input.Esi; v.BpSystolic = input.BpSystolic; v.BpDiastolic = input.BpDiastolic; v.HeartRate = input.HeartRate; v.RespRate = input.RespRate;
			v.TemperatureC = input.TemperatureC; v.SpO2 = input.SpO2; v.PainScore = input.PainScore; v.TriageNote = Clip(input.Note, 500);
			v.TriagedAt = nowUtc; v.TriagedByEmployeeId = employeeId;
			if (v.Stage == HospitalErStage.Triage) v.Stage = HospitalErStage.Waiting;   // triaged: now waiting for the doctor
			// sg91: the triage's vital signs are also a set in the visit's series, saved with it in this one SaveChanges, so a
			// re-triage no longer erases them. An unknown patient's set waits for his file (IdentifyAsync).
			if (v.PatientId is int pid) await Obs.AddTriageSetAsync(ctx, v.ID, pid, TriageSet(v), employeeId, nowUtc, nowUtc, ct);
			await _db.SaveChangesAsync(ct); return HospitalResult.Success(v.ID);
		}

		/// Puts the patient in one of the department's bays, or takes them out of it (null).
		public async Task<HospitalResult> BayAsync(BusinessContext ctx, int id, int? bayId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var v = await Visits(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			if (v.Stage == HospitalErStage.Closed) return HospitalResult.Fail("This visit is already closed");
			if (bayId is int bid)
			{
				if (!await Bays(ctx).AnyAsync(b => b.ID == bid && b.IsActive, ct)) return HospitalResult.Fail("not_found");
				if (await Visits(ctx).AnyAsync(x => x.BayId == bid && x.ID != id && x.Stage != HospitalErStage.Closed, ct)) return HospitalResult.Fail("Another patient is in this bay");
			}
			v.BayId = bayId;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail("Another patient is in this bay"); }
			return HospitalResult.Success(v.ID);
		}

		/// Moves the visit along the board. Into treatment it needs its doctor; the first time a doctor takes
		/// the patient, SeenAt is stamped (door-to-doctor ends).
		public async Task<HospitalResult> MoveAsync(BusinessContext ctx, int id, string stage, int? practitionerId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var v = await Visits(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			if (!HospitalErStage.Board.Contains(stage)) return HospitalResult.Fail("Choose where the patient goes");
			if (v.Stage == HospitalErStage.Triage && v.Esi == null) return HospitalResult.Fail("Triage the patient first");
			if (practitionerId is int did)
			{
				if (!await _db.HospitalPractitioners.AnyAsync(d => d.ID == did && d.CompanyId == ctx.CompanyId && d.IsActive, ct)) return HospitalResult.Fail("not_found");
				v.PractitionerId = did;
			}
			if (stage == HospitalErStage.Treatment && v.PractitionerId == null) return HospitalResult.Fail("Choose the doctor who takes the patient");
			if (!HospitalEmergencyRules.CanMove(v.Stage, stage, v.SeenAt != null || stage == HospitalErStage.Treatment)) return HospitalResult.Fail("The patient cannot go there from this lane");
			if (stage == HospitalErStage.Treatment && v.SeenAt == null) v.SeenAt = nowUtc;
			string from = v.Stage; int? readAppt = v.AppointmentId;
			v.Stage = stage;
			// the guarded update below is the visit's only write: nothing tracked may ride along on the encounter's save
			_db.Entry(v).State = EntityState.Detached;
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			if (HospitalEmergencyRules.OpensEncounter(v.Stage, v.PractitionerId, v.PatientId, v.AppointmentId))
			{
				var opened = await OpenEncounterAsync(ctx, v, nowUtc, ct);
				if (opened == null) { await tx.RollbackAsync(); return HospitalResult.Fail(NoFreeMinute); }
				v.AppointmentId = opened;
			}
			// guarded on the lane and the note it was read with: two people moving one patient at once cannot both win,
			// and the loser's appointment and encounter roll back with it
			int n = await Visits(ctx).Where(x => x.ID == id && x.Stage == from && x.AppointmentId == readAppt).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Stage, v.Stage).SetProperty(x => x.PractitionerId, v.PractitionerId).SetProperty(x => x.SeenAt, v.SeenAt)
				.SetProperty(x => x.AppointmentId, v.AppointmentId), ct);
			if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
			await tx.CommitAsync();
			return HospitalResult.Success(id);
		}

		public const string NoFreeMinute = "The doctor has no free minute left today";

		/// Batch 2b: the visit's appointment and its draft encounter (saved; the caller's transaction owns the commit).
		/// The appointment is today's on the ward clock, InRoom (no check-in, no clinic room), at the doctor's first free
		/// minute from now; its note says which ER visit it is. Null when the doctor's day has no free minute.
		private async Task<int?> OpenEncounterAsync(BusinessContext ctx, HospitalErVisit v, DateTime nowUtc, CancellationToken ct)
		{
			var local = HospitalNursingService.UtcToWard(nowUtc);
			var day = local.Date; int doc = v.PractitionerId!.Value;
			var taken = await _db.HospitalAppointments.AsNoTracking()
				.Where(a => a.CompanyId == ctx.CompanyId && a.PractitionerId == doc && a.AppointmentDate == day && a.Status != HospitalAppointmentStatus.Cancelled)
				.Select(a => a.StartMinute).ToListAsync(ct);
			if (HospitalEmergencyRules.FreeMinute(local.Hour * 60 + local.Minute, taken.ToHashSet()) is not int minute) return null;
			var appt = new HospitalAppointment
			{
				CompanyId = ctx.CompanyId, PatientId = v.PatientId!.Value, PractitionerId = doc, AppointmentDate = day, StartMinute = minute, DurationMinutes = 15,
				VisitType = HospitalVisitTypes.New, Status = HospitalAppointmentStatus.InRoom, Note = v.VisitNo, ArrivedAt = v.ArrivedAt, StartedAt = nowUtc,
				CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = ctx.EmployeeId,
			};
			_db.HospitalAppointments.Add(appt);
			await _db.SaveChangesAsync(ct);
			_db.HospitalEncounters.Add(HospitalConsultationService.NewDraft(appt, ctx.EmployeeId, nowUtc));
			await _db.SaveChangesAsync(ct);
			return appt.ID;
		}

		/// Closes the visit with its outcome: the doctor's decision, or — before any doctor — a patient who left.
		public async Task<HospitalResult> CloseAsync(BusinessContext ctx, int id, string outcome, string? note, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var v = await Visits(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			string action = outcome == HospitalErOutcome.LeftWithoutBeingSeen ? HospitalActions.Admit : HospitalActions.Consult;
			if (!await Can(ctx, action, ct)) return HospitalResult.Fail("forbidden");
			var refusal = HospitalEmergencyRules.CloseRefusal(v.Stage, v.SeenAt != null, outcome);
			if (refusal != null) return HospitalResult.Fail(refusal);
			if (v.AppointmentId is int appt)
			{
				// batch 2b: the visit note is signed before the visit closes — signing is what bills it
				var noteStatus = await _db.HospitalEncounters.AsNoTracking().Where(e => e.CompanyId == ctx.CompanyId && e.AppointmentId == appt).Select(e => e.Status).FirstOrDefaultAsync(ct);
				var unsigned = HospitalEmergencyRules.NoteRefusal(noteStatus != null, noteStatus == HospitalEncounterStatus.Signed);
				if (unsigned != null) return HospitalResult.Fail(unsigned);
			}
			string? why = Clip(note, 500);
			// batch 2a: the visit and its pathways close together — a pathway left open after the visit closed was
			// hidden from the board and never closed (ER-000009's sepsis pathway)
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			int n = await Visits(ctx).Where(x => x.ID == id && x.Stage == v.Stage).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Stage, HospitalErStage.Closed).SetProperty(x => x.Outcome, outcome).SetProperty(x => x.OutcomeNote, why)
				.SetProperty(x => x.ClosedAt, nowUtc).SetProperty(x => x.ClosedByEmployeeId, employeeId).SetProperty(x => x.BayId, (int?)null), ct);
			if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
			string pathwayNote = HospitalEmergencyRules.PathwayClosedWithVisit(outcome);
			await _db.Set<HospitalErPathway>().Where(p => p.CompanyId == ctx.CompanyId && p.ErVisitId == id && p.ClosedAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.ClosedAt, nowUtc).SetProperty(p => p.Note, p => p.Note ?? pathwayNote), ct);
			// sg93: an emergency dose still active is never given after the visit: closing stops it, in the same transaction
			// (a delivery on its way is then refused at the bedside and charges nothing; the pharmacy cancels it and the stock returns)
			await new HospitalErMedicationService(_db, _access).StopActiveAsync(ctx, id, employeeId, nowUtc, ct);
			await tx.CommitAsync();
			return HospitalResult.Success(id);
		}

		/// Links an unknown patient's visit to the patient file once they are identified (H2 registers them).
		public async Task<HospitalResult> IdentifyAsync(BusinessContext ctx, int id, int patientId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Register, ct)) return HospitalResult.Fail("forbidden");
			var v = await Visits(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null || !await _db.HospitalPatients.AnyAsync(p => p.ID == patientId && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (v.PatientId != null) return HospitalResult.Fail("This visit already has its patient");
			if (v.Stage != HospitalErStage.Closed && await Visits(ctx).AnyAsync(x => x.PatientId == patientId && x.ID != id && x.Stage != HospitalErStage.Closed, ct))
				return HospitalResult.Fail("This patient is already in the department");
			v.PatientId = patientId;
			// sg91: triaged while unknown — the triage's set joins the series now, at the time it was taken
			if (v.TriagedAt is DateTime tAt && v.Esi != null && !await _db.Set<HospitalObservation>().AnyAsync(o => o.CompanyId == ctx.CompanyId && o.ErVisitId == v.ID, ct))
				await Obs.AddTriageSetAsync(ctx, v.ID, patientId, TriageSet(v), v.TriagedByEmployeeId, DateTime.UtcNow, tAt, ct);
			// batch 2b: identified while a doctor already has them past the waiting room — the visit note opens now
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				if (HospitalEmergencyRules.OpensEncounter(v.Stage, v.PractitionerId, v.PatientId, v.AppointmentId)
					&& await OpenEncounterAsync(ctx, v, DateTime.UtcNow, ct) is int opened)
					v.AppointmentId = opened;
				await _db.SaveChangesAsync(ct);
			}
			catch (DbUpdateException) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			await tx.CommitAsync();
			return HospitalResult.Success(v.ID);
		}
	}
}
