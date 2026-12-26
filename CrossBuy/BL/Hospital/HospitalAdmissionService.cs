using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL ADMISSION SERVICE — accommodating a patient in a bed, transferring, discharging.
	//
	// The rules a bed must pass before a patient lies in it, enforced HERE (the screen only shows
	// the beds that pass, for speed):
	//   · the bed is Vacant, active, in a room that carries beds, in the caller's company;
	//   · the patient has no open admission;
	//   · a ward for one sex takes only that sex;
	//   · a shared room whose type is "same sex only" takes the sex already in it.
	// The database backs the two a race could break (one open admission per patient, one open
	// stay per bed); a lost race comes back as a refusal, never as two patients in one bed.
	// Every write asks HospitalAccessService for `admit` itself.
	// ==========================================================================================

	public sealed class HospitalAdmitInput
	{
		public int PatientId { get; set; }
		public int BedId { get; set; }
		public string? Diagnosis { get; set; }
	}

	/// The patient lying in a bed, as every plan shows them.
	public sealed record HospitalOccupantView(int PatientId, int AdmissionId, string Mrn, string Name, string NameEn, string Sex,
		DateTime? BirthDate, string? PhotoPath, DateTime AdmittedAt, string? Diagnosis, bool HasAllergy);

	/// A bed the patient may take, and the room it is in.
	public sealed record HospitalBedOption(int BedId, string BedCode, int RoomId, string RoomNumber, string? WardName, string? WardNameEn,
		int? TypeId, string? TypeName, string? TypeNameEn, decimal DailyRate);

	public sealed record HospitalStayView(int AdmissionId, string RoomNumber, string BedCode, DateTime StartedAt, DateTime? EndedAt, string? EndReason, string Status, string? Diagnosis);

	public sealed class HospitalAdmissionService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalBillingService? _billing;

		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;   // Tasks hub §9.31 (optional)
		private readonly IServiceProvider? _services;   // sg101: the routing service, for a discharge that returns a delivery

		public HospitalAdmissionService(CrossDbContext db, IHospitalAccessService access, HospitalBillingService? billing = null, CrossBuy.BL.Platform.IBusinessEventService? events = null,
			IServiceProvider? services = null)
		{ _db = db; _access = access; _billing = billing; _events = events; _services = services; }

		// Tasks hub §9.31: admitting and discharging are each one person's work - one fact, in the step's own transaction.
		private Task RecordStayAsync(int companyId, int admissionId, string eventType, DateTime at, CancellationToken ct) =>
			CrossBuy.BL.Platform.Orchestration.HospitalWorkEvents.RecordAsync(_events, CrossBuy.BL.Platform.EntityRegistry.HospitalAdmission, admissionId, eventType,
				new CrossBuy.BL.Platform.Orchestration.HospitalStayWorkPayload(null, at), companyId, "once", at, ct);

		private Task<bool> CanAdmitAsync(BusinessContext ctx, CancellationToken ct)
			=> _access.CanAsync(ctx, HospitalActions.Admit, null, ct);

		// ====================================================================================
		// READS
		// ====================================================================================

		/// Who lies in which bed, for every open stay in the company: bed id → occupant.
		public async Task<Dictionary<int, HospitalOccupantView>> OccupantsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var rows = await (from s in _db.HospitalBedStays.AsNoTracking()
							  join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
							  join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							  where s.CompanyId == ctx.CompanyId && s.EndedAt == null && a.CompanyId == ctx.CompanyId && p.CompanyId == ctx.CompanyId
							  select new { s.BedId, View = new HospitalOccupantView(p.ID, a.ID, p.Mrn, p.Name, p.NameEn, p.Sex, p.BirthDate, p.PhotoPath, a.AdmittedAt, a.Diagnosis, p.Allergies != null && p.Allergies != "") })
							 .ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // step 3: a restricted file the caller may not open shows by its number only
			return rows.ToDictionary(r => r.BedId, r => mask.Hides(r.View.PatientId)
				? r.View with { Name = HospitalNameMask.Ar, NameEn = HospitalNameMask.En, PhotoPath = null } : r.View);
		}

		/// The patient's open admission and the bed it is in, or null.
		public async Task<(HospitalAdmission Admission, HospitalBedStay Stay, string RoomNumber, string BedCode)?> CurrentAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var row = await (from a in _db.HospitalAdmissions.AsNoTracking()
							 join s in _db.HospitalBedStays.AsNoTracking() on a.ID equals s.AdmissionId
							 join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
							 join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							 where a.CompanyId == ctx.CompanyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active && s.EndedAt == null
							 select new { a, s, r.Number, b.Code }).FirstOrDefaultAsync(ct);
			return row == null ? null : (row.a, row.s, row.Number, row.Code);
		}

		public async Task<IReadOnlyList<HospitalStayView>> StaysAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
			=> await (from s in _db.HospitalBedStays.AsNoTracking()
					  join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
					  join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
					  join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
					  where s.CompanyId == ctx.CompanyId && s.PatientId == patientId
					  orderby s.StartedAt descending, s.ID descending
					  select new HospitalStayView(a.ID, r.Number, b.Code, s.StartedAt, s.EndedAt, s.EndReason, a.Status, a.Diagnosis))
					 .ToListAsync(ct);

		/// Every bed this patient may take now, with its room — the accommodation screen's list.
		public async Task<IReadOnlyList<HospitalBedOption>> SuitableBedsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == patientId && p.CompanyId == ctx.CompanyId && p.IsActive, ct);
			if (patient == null) return Array.Empty<HospitalBedOption>();
			var candidates = await CandidatesAsync(ctx, null, ct);
			var result = new List<HospitalBedOption>();
			foreach (var c in candidates)
				if (await RefusalAsync(ctx, patient, c.Bed, c.Room, c.Ward, c.Type, null, ct) == null)
					result.Add(new HospitalBedOption(c.Bed.ID, c.Bed.Code, c.Room.ID, c.Room.Number, c.Ward?.Name, c.Ward?.NameEn, c.Type?.ID, c.Type?.Name, c.Type?.NameEn, c.Type?.DailyRate ?? 0));
			return result;
		}

		private sealed record Candidate(HospitalBed Bed, HospitalRoom Room, HospitalWard? Ward, HospitalRoomType? Type);

		private async Task<List<Candidate>> CandidatesAsync(BusinessContext ctx, int? bedId, CancellationToken ct)
		{
			var q = from b in _db.HospitalBeds.AsNoTracking()
					join r in _db.HospitalRooms.AsNoTracking() on b.RoomId equals r.ID
					join w0 in _db.HospitalWards.AsNoTracking() on r.WardId equals (int?)w0.ID into ws
					from w in ws.DefaultIfEmpty()
					join t0 in _db.HospitalRoomTypes.AsNoTracking() on r.RoomTypeId equals (int?)t0.ID into ts
					from t in ts.DefaultIfEmpty()
					where b.CompanyId == ctx.CompanyId && r.CompanyId == ctx.CompanyId && b.IsActive && r.IsActive
					select new { b, r, w, t };
			if (bedId is int id) q = q.Where(x => x.b.ID == id);
			var rows = await q.OrderBy(x => x.r.Number).ThenBy(x => x.b.Code).ToListAsync(ct);
			return rows.Select(x => new Candidate(x.b, x.r, x.w, x.t)).ToList();
		}

		/// Why this patient may not take this bed, or null when they may. `movingAdmissionId` is the
		/// admission being transferred, so the patient does not count against their own room.
		private async Task<HospitalResult?> RefusalAsync(BusinessContext ctx, HospitalPatient patient, HospitalBed bed, HospitalRoom room,
			HospitalWard? ward, HospitalRoomType? type, int? movingAdmissionId, CancellationToken ct)
		{
			if (!HospitalRoomKinds.CarriesBeds(room.Kind)) return HospitalResult.Fail("This space carries no beds");
			if (bed.Status != HospitalBedStatus.Vacant) return HospitalResult.Fail("Bed {0} is not vacant", bed.Code);
			if (ward != null && ward.SexPolicy != HospitalSexPolicy.Any && !SameSex(ward.SexPolicy, patient.Sex))
				return HospitalResult.Fail("Ward {0} takes the other sex", ward.Name);
			if (type is { SameSexOnly: true })
			{
				int moving = movingAdmissionId ?? 0;
				var others = await (from s in _db.HospitalBedStays.AsNoTracking()
									join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
									where s.CompanyId == ctx.CompanyId && s.RoomId == room.ID && s.EndedAt == null && s.AdmissionId != moving
									select p.Sex).Distinct().ToListAsync(ct);
				if (others.Any(s => s != patient.Sex)) return HospitalResult.Fail("Room {0} is shared with the other sex", room.Number);
			}
			return null;
		}

		private static bool SameSex(string wardPolicy, string patientSex)
			=> (wardPolicy == HospitalSexPolicy.Male && patientSex == HospitalPatientSex.Male)
			|| (wardPolicy == HospitalSexPolicy.Female && patientSex == HospitalPatientSex.Female);

		// ====================================================================================
		// WRITES
		// ====================================================================================

		public async Task<HospitalResult> AdmitAsync(BusinessContext ctx, HospitalAdmitInput input, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			if (!await CanAdmitAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == input.PatientId && p.CompanyId == ctx.CompanyId && p.IsActive, ct);
			if (patient == null) return HospitalResult.Fail("not_found");
			if (patient.DeceasedAt != null) return HospitalResult.Fail("This patient is deceased");   // H59
			if (await _db.HospitalAdmissions.AnyAsync(a => a.CompanyId == ctx.CompanyId && a.PatientId == patient.ID && a.Status == HospitalAdmissionStatus.Active, ct))
				return HospitalResult.Fail("This patient is already admitted");
			var c = (await CandidatesAsync(ctx, input.BedId, ct)).FirstOrDefault();
			if (c == null) return HospitalResult.Fail("not_found");
			var refusal = await RefusalAsync(ctx, patient, c.Bed, c.Room, c.Ward, c.Type, null, ct);
			if (refusal != null) return refusal;

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			var admission = new HospitalAdmission
			{
				CompanyId = ctx.CompanyId, PatientId = patient.ID, Status = HospitalAdmissionStatus.Active, AdmittedAt = now,
				Diagnosis = Clean(input.Diagnosis, 400), CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = employeeId,
			};
			_db.HospitalAdmissions.Add(admission);
			if (!await TrySaveAsync(ct)) return HospitalResult.Fail("This patient is already admitted");
			_db.HospitalBedStays.Add(new HospitalBedStay { CompanyId = ctx.CompanyId, AdmissionId = admission.ID, PatientId = patient.ID, BedId = c.Bed.ID, RoomId = c.Room.ID, StartedAt = now, CreatedByEmployeeId = employeeId });
			if (!await SetBedAsync(ctx, c.Bed.ID, HospitalBedStatus.Occupied, employeeId, ct) || !await TrySaveAsync(ct))
				return HospitalResult.Fail("Bed {0} is not vacant", c.Bed.Code);   // lost the race for the bed: nothing commits
			await RecordStayAsync(ctx.CompanyId, admission.ID, CrossBuy.BL.Platform.Orchestration.HospitalStayWorkEvents.Admitted, now, ct);
			await tx.CommitAsync(ct);
			// The stay's bill opens with it; accommodation is counted from the bed stays as the nights pass.
			if (_billing != null) await _billing.EnsureAdmissionBillAsync(ctx, admission.ID, employeeId, now, ct);
			return HospitalResult.Success(admission.ID);
		}

		public async Task<HospitalResult> TransferAsync(BusinessContext ctx, int admissionId, int bedId, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			if (!await CanAdmitAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var admission = await _db.HospitalAdmissions.FirstOrDefaultAsync(a => a.ID == admissionId && a.CompanyId == ctx.CompanyId && a.Status == HospitalAdmissionStatus.Active, ct);
			if (admission == null) return HospitalResult.Fail("not_found");
			var stay = await _db.HospitalBedStays.FirstOrDefaultAsync(s => s.AdmissionId == admission.ID && s.CompanyId == ctx.CompanyId && s.EndedAt == null, ct);
			if (stay == null) return HospitalResult.Fail("not_found");
			if (stay.BedId == bedId) return HospitalResult.Fail("The patient is already in this bed");
			var patient = await _db.HospitalPatients.AsNoTracking().FirstAsync(p => p.ID == admission.PatientId && p.CompanyId == ctx.CompanyId, ct);
			var c = (await CandidatesAsync(ctx, bedId, ct)).FirstOrDefault();
			if (c == null) return HospitalResult.Fail("not_found");
			var refusal = await RefusalAsync(ctx, patient, c.Bed, c.Room, c.Ward, c.Type, admission.ID, ct);
			if (refusal != null) return refusal;

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			stay.EndedAt = now; stay.EndReason = HospitalStayEndReasons.Transfer;
			await SetBedAsync(ctx, stay.BedId, HospitalBedStatus.Cleaning, employeeId, ct);
			if (!await TrySaveAsync(ct)) return HospitalResult.Fail("The change could not be saved");
			_db.HospitalBedStays.Add(new HospitalBedStay { CompanyId = ctx.CompanyId, AdmissionId = admission.ID, PatientId = patient.ID, BedId = c.Bed.ID, RoomId = c.Room.ID, StartedAt = now, CreatedByEmployeeId = employeeId });
			if (!await SetBedAsync(ctx, c.Bed.ID, HospitalBedStatus.Occupied, employeeId, ct) || !await TrySaveAsync(ct))
				return HospitalResult.Fail("Bed {0} is not vacant", c.Bed.Code);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(admission.ID);
		}

		// ====================================================================================
		// sg33 — THE ATTENDING DOCTOR. An unanswered device alarm or early warning goes to them first; before sg33 no
		// screen could name one, so every alert climbed to nobody.
		// ====================================================================================
		public const string ChooseAttending = "Choose an active doctor";
		public const string StayEnded = "This stay has ended";

		/// The doctors who may be named: active practitioners with an employee to tell (id → name).
		public async Task<List<KeyValuePair<int, string>>> AttendingChoicesAsync(BusinessContext ctx, CancellationToken ct = default) =>
			(await _db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.IsActive && p.EmployeeId != null)
				.OrderBy(p => p.Name).Select(p => new { p.ID, p.Name, p.NameEn }).ToListAsync(ct))
				.Select(p => new KeyValuePair<int, string>(p.ID, DisplayName.Of(p.Name, p.NameEn))).ToList();

		/// The practitioner whose employee is this stay's attending doctor (for the file's line and its picker), or null.
		public async Task<(int Id, string Name)?> AttendingAsync(BusinessContext ctx, int? attendingEmployeeId, CancellationToken ct = default)
		{
			if (attendingEmployeeId is not int e) return null;
			var p = await _db.HospitalPractitioners.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.EmployeeId == e)
				.OrderByDescending(x => x.IsActive).Select(x => new { x.ID, x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
			return p == null ? null : (p.ID, DisplayName.Of(p.Name, p.NameEn));
		}

		/// Names the attending doctor of an open stay: an active practitioner with an employee.
		public async Task<HospitalResult> SetAttendingAsync(BusinessContext ctx, int admissionId, int? practitionerId, CancellationToken ct = default)
		{
			if (!await CanAdmitAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var admission = await _db.HospitalAdmissions.FirstOrDefaultAsync(a => a.ID == admissionId && a.CompanyId == ctx.CompanyId, ct);
			if (admission == null) return HospitalResult.Fail("not_found");
			if (admission.Status != HospitalAdmissionStatus.Active || admission.DischargedAt != null) return HospitalResult.Fail(StayEnded);
			if (practitionerId is not int pid) return HospitalResult.Fail(ChooseAttending);
			var emp = await _db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.ID == pid && p.IsActive && p.EmployeeId != null)
				.Select(p => p.EmployeeId).FirstOrDefaultAsync(ct);
			if (emp is not int e) return HospitalResult.Fail(ChooseAttending);
			admission.AttendingEmployeeId = e;
			if (!await TrySaveAsync(ct)) return HospitalResult.Fail("The change could not be saved");
			HospitalEscalationBackoff.Shared.Changed();   // a set-aside alarm or alert of this patient now has someone to reach
			return HospitalResult.Success(admission.ID);
		}

		public async Task<HospitalResult> DischargeAsync(BusinessContext ctx, int admissionId, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			if (!await CanAdmitAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var admission = await _db.HospitalAdmissions.FirstOrDefaultAsync(a => a.ID == admissionId && a.CompanyId == ctx.CompanyId && a.Status == HospitalAdmissionStatus.Active, ct);
			if (admission == null) return HospitalResult.Fail("not_found");
			// sg101: a medicine delivery of the stay not yet given is never left behind (MR-000018 stayed "received" for ever):
			// the discharge refuses and names it, or - where the hospital chose so - cancels it, the dose back to the pharmacy
			var open = await _db.Set<HospitalMedDelivery>().AsNoTracking()
				.Where(d => d.CompanyId == ctx.CompanyId && d.AdmissionId == admission.ID && d.CancelledAt == null && d.Stage < HospitalMedStage.Administered)
				.OrderBy(d => d.ID).Select(d => new { d.ID, d.DeliveryNo }).ToListAsync(ct);
			bool returns = open.Count > 0 && _services != null && await _db.Set<HospitalPharmacySettings>().AsNoTracking()
				.Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.DischargeReturnsDeliveries).FirstOrDefaultAsync(ct) == true;
			if (open.Count > 0 && !returns) return HospitalResult.Fail(HospitalMedRoutingRules.DischargeOpenDelivery, string.Join(", ", open.Select(d => d.DeliveryNo)));
			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			if (returns)
			{
				var routing = ActivatorUtilities.CreateInstance<HospitalMedRoutingService>(_services!);
				foreach (var d in open)
				{
					var back = await routing.CancelCoreAsync(ctx, d.ID, HospitalMedRoutingRules.ReturnedAtDischarge, employeeId, ctx.UserId, now, ct);
					if (!back.Ok) { await tx.RollbackAsync(ct); _db.ChangeTracker.Clear(); return back; }
				}
			}
			var stay = await _db.HospitalBedStays.FirstOrDefaultAsync(s => s.AdmissionId == admission.ID && s.CompanyId == ctx.CompanyId && s.EndedAt == null, ct);
			if (stay != null)
			{
				stay.EndedAt = now; stay.EndReason = HospitalStayEndReasons.Discharge;
				await SetBedAsync(ctx, stay.BedId, HospitalBedStatus.Cleaning, employeeId, ct);   // housekeeping turns it back to Vacant
			}
			admission.Status = HospitalAdmissionStatus.Discharged; admission.DischargedAt = now; admission.DischargedByEmployeeId = employeeId;
			// H271: the stay's medication orders end with it (the owner's walk-through found two still active after the
			// patient left: a ward chart, a dispensing queue and a dose alert would go on for a patient who is gone)
			foreach (var o in await _db.Set<HospitalMedOrder>().Where(o => o.CompanyId == ctx.CompanyId && o.AdmissionId == admission.ID && o.Status == HospitalMedOrderStatus.Active).ToListAsync(ct))
			{ o.Status = HospitalMedOrderStatus.Stopped; o.StoppedAt = now; o.StoppedByEmployeeId = employeeId; }
			await _db.SaveChangesAsync(ct);
			await RecordStayAsync(ctx.CompanyId, admission.ID, CrossBuy.BL.Platform.Orchestration.HospitalStayWorkEvents.Discharged, now, ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(admission.ID);
		}

		/// Batch 2b (item 13): the doctor changes the stay's working diagnosis on the ward. The admission row keeps the
		/// current one; HospitalAdmissionDiagnosisChanges keeps every change (before, after, why, who, when). Guarded on
		/// the diagnosis as it was read: two doctors editing at once cannot silently overwrite each other.
		public async Task<HospitalResult> ChangeDiagnosisAsync(BusinessContext ctx, int admissionId, string? diagnosis, string? reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return HospitalResult.Fail("forbidden");
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return HospitalResult.Fail("not_found");
			if (a.Status != HospitalAdmissionStatus.Active) return HospitalResult.Fail("This stay has ended");
			var refusal = HospitalDiagnosisRules.ChangeRefusal(a.Diagnosis, diagnosis, reason);
			if (refusal != null) return HospitalResult.Fail(refusal);
			string? before = Clean(a.Diagnosis, 400), after = Clean(diagnosis, 400), why = Clean(reason, 300);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			string? read = a.Diagnosis;
			int n = await _db.HospitalAdmissions.Where(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId && x.Status == HospitalAdmissionStatus.Active && x.Diagnosis == read)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.Diagnosis, after), ct);
			if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
			_db.Set<HospitalAdmissionDiagnosisChange>().Add(new HospitalAdmissionDiagnosisChange
			{
				CompanyId = ctx.CompanyId, AdmissionId = admissionId, OldDiagnosis = before, NewDiagnosis = after!, Reason = why, ChangedAt = nowUtc, ChangedByEmployeeId = employeeId,
			});
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return HospitalResult.Success(admissionId);
		}

		public sealed record DiagnosisChangeRow(string? Before, string? After, string? Reason, DateTime ChangedAt, string? Who);

		public sealed record DiagnosisPanel(string? Current, bool Active, IReadOnlyList<DiagnosisChangeRow> Changes);

		/// The stay's working diagnosis and its changes, newest first, with who made each (the edit window). Null for a
		/// stay of another company.
		public async Task<DiagnosisPanel?> DiagnosisPanelAsync(BusinessContext ctx, int admissionId, CancellationToken ct = default)
		{
			var a = await _db.HospitalAdmissions.AsNoTracking().Where(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId).Select(x => new { x.Diagnosis, x.Status }).FirstOrDefaultAsync(ct);
			if (a == null) return null;
			var rows = await _db.Set<HospitalAdmissionDiagnosisChange>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.AdmissionId == admissionId)
				.OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.ID).Take(50).ToListAsync(ct);
			var ids = rows.Where(r => r.ChangedByEmployeeId != null).Select(r => r.ChangedByEmployeeId!.Value).Distinct().ToList();
			var people = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
			return new DiagnosisPanel(a.Diagnosis, a.Status == HospitalAdmissionStatus.Active, rows.Select(r => new DiagnosisChangeRow(r.OldDiagnosis, r.NewDiagnosis, r.Reason, r.ChangedAt,
				r.ChangedByEmployeeId is int i ? people.GetValueOrDefault(i) : null)).ToList());
		}

		private async Task<bool> SetBedAsync(BusinessContext ctx, int bedId, string status, int? employeeId, CancellationToken ct)
		{
			var bed = await _db.HospitalBeds.FirstOrDefaultAsync(b => b.ID == bedId && b.CompanyId == ctx.CompanyId, ct);
			if (bed == null) return false;
			if (status == HospitalBedStatus.Occupied && bed.Status != HospitalBedStatus.Vacant) return false;
			bed.Status = status; bed.UpdatedAt = DateTime.UtcNow; bed.UpdatedByEmployeeId = employeeId;
			// H67: a bed left to be cleaned opens its terminal-cleaning job on the support desk, saved with this change
			if (status == HospitalBedStatus.Cleaning) await HospitalSupportDeskService.OpenTurnoverAsync(_db, ctx, bed, employeeId, DateTime.UtcNow, ct);
			return true;
		}

		private async Task<bool> TrySaveAsync(CancellationToken ct)
		{
			try { await _db.SaveChangesAsync(ct); return true; }
			catch (DbUpdateException) { return false; }
		}

		private static string? Clean(string? s, int max)
		{
			var v = (s ?? "").Trim();
			return v.Length == 0 ? null : v.Length > max ? v[..max] : v;
		}
	}
}

namespace CrossBuy.BL.Hospital
{
	/// The occupant as a room plan draws them (JSON for hospital-plan.js): name, photo or initials, the
	/// link to their file. One shape for the board, the room page, the room types and the designer.
	public static class HospitalPlanPatient
	{
		public static object? Of(IReadOnlyDictionary<int, HospitalOccupantView> occupants, int bedId)
		{
			if (!occupants.TryGetValue(bedId, out var o)) return null;
			var parts = o.NameEn.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			return new
			{
				id = o.PatientId, admissionId = o.AdmissionId, mrn = o.Mrn, name = DisplayName.Of(o.Name, o.NameEn),
				first = DisplayName.Of(o.Name, o.NameEn).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "",
				initials = ((parts.Length > 0 ? parts[0][..1] : "") + (parts.Length > 1 ? parts[1][..1] : "")).ToUpperInvariant(),
				photo = o.PhotoPath, sex = o.Sex, age = HospitalPatientService.AgeOn(o.BirthDate, DateTime.UtcNow),
				since = o.AdmittedAt.ToString("o"), diagnosis = o.Diagnosis, allergy = o.HasAllergy,
			};
		}
	}

	/// Batch 2b (item 13): the diagnosis edit's rules, pure (CrossBuy.Tests/HospitalErEncounterRulesTests, database-free).
	public static class HospitalDiagnosisRules
	{
		public const string Unchanged = "The diagnosis is unchanged";
		public const string ReasonNeeded = "Say why the diagnosis changes";

		/// Why the change cannot be saved (null = it can). A diagnosis is required and at most 400 characters; saving the
		/// same text is not a change; replacing an existing diagnosis needs a reason (the first one does not).
		public static string? ChangeRefusal(string? before, string? after, string? reason)
		{
			string? b = Norm(before), a = Norm(after);
			if (a == null) return "Enter the diagnosis";
			if (a.Length > 400) return "The diagnosis is up to 400 characters";
			if (string.Equals(a, b, StringComparison.Ordinal)) return Unchanged;
			if (b != null && Norm(reason) == null) return ReasonNeeded;
			if (Norm(reason) is string r && r.Length > 300) return "The reason is up to 300 characters";
			return null;
		}

		private static string? Norm(string? s) { var v = (s ?? "").Trim(); return v.Length == 0 ? null : v; }
	}
}
