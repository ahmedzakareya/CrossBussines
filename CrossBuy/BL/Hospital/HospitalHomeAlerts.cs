using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL p137 — HOME READINGS, stage 3: alert limits (SQL-193).
	//
	//   · THE LIMITS: a doctor sets one patient's limits on the patient's vital-sign trend; without them the company's
	//     defaults (HospitalPortalSettings.HomeAlert*) apply. A reading strictly outside them is out of range.
	//   · THE ALERT: an out-of-range home reading creates ONE task a day per patient for the care team, through the Tasks
	//     system (TaskAutoLogs "HospHome:{patient}:{yyyyMMdd}", the ward's day it arrived). The patient is told
	//     «أُبلغ فريقك الطبي». It is never a NEWS2 score and never leaves the system.
	//   · WHO GETS IT (Primary 2026-12-27), the first that applies, and the step is written on the task:
	//       1. the attending doctor of an open admission;
	//       2. the patient's registered primary doctor — the patient file has no such field yet, so this step never fires;
	//       3. the doctor of the patient's latest finished visit;
	//       4. the member of the clinical staff the portal settings name (p137b, Primary 2026-12-27: an unassigned task shares
	//          a queue with HR's follow-ups, so a clinical alert must not wait there). Clinical staff = a current clinical
	//          hospital role; while the Hospital scope is bootstrap-open (no role configured, p137c) also an active
	//          practitioner linked to the employee - never just any employee, so never a hypermarket cashier;
	//       5. nobody named, or the one named no longer qualifies: unassigned, the task says so, and the
	//          settings card says so in red.
	//   · PRIVACY: tasks are read more widely than clinical records. The task and its notification carry the file number,
	//     «قراءة منزلية خارج الحدود» and the link, never a value, a field or a diagnosis. The values stay on the trend,
	//     behind the record's own gate, so whoever holds the task later still needs access to the file to see them.
	// ==========================================================================================

	/// The doctor's form on the trend. The patient comes from the route (the screen's record gate), never from here.
	public sealed class HospitalHomeLimitsInput
	{
		public int SysLow { get; set; }
		public int SysHigh { get; set; }
		public int DiaLow { get; set; }
		public int DiaHigh { get; set; }
		public int PulseLow { get; set; }
		public int PulseHigh { get; set; }
		public int GlucoseLow { get; set; }
		public int GlucoseHigh { get; set; }
		/// back to the company's defaults (the patient's own limits are removed)
		public bool Reset { get; set; }
	}

	/// The limits a patient's home readings are held to, and whether they are the patient's own (else the company's).
	public sealed record HospitalHomeLimits(int SysLow, int SysHigh, int DiaLow, int DiaHigh, int PulseLow, int PulseHigh, int GlucoseLow, int GlucoseHigh,
		bool Own, DateTime? SetAt = null);

	/// Why a task went to whom it went to.
	public static class HospitalHomeAlertAssign
	{
		public const string Attending = "attending";
		public const string PrimaryDoctor = "primary-doctor";
		public const string LastVisit = "last-visit";
		/// p137b: the person the portal settings name, when no doctor is known
		public const string Settings = "settings";
		/// nobody named, or the one named no longer qualifies: unassigned
		public const string Desk = "desk";
		public static readonly IReadOnlyList<string> All = new[] { Attending, PrimaryDoctor, LastVisit, Settings, Desk };
	}

	public static class HospitalHomeAlertRules
	{
		public const string KeyPrefix = "HospHome:";
		public const string Told = "Your medical team has been told";
		public const string TitleAr = "قراءة منزلية خارج الحدود";
		public const string TitleEn = "Home reading out of range";
		public const string NotificationType = "hospital_home_alert";

		/// The one task a patient gets in a day: the ward's day the reading arrived on.
		public static string Key(int patientId, DateTime wardDay) =>
			KeyPrefix + patientId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + wardDay.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

		/// The trend in the patient's file: the link the task and the notification carry.
		public static string Link(int patientId) => "/Hospital/Patient/" + patientId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "#pfVitals";

		public static HospitalHomeLimits Defaults(HospitalPortalSettings s) =>
			new(s.HomeAlertSysLow, s.HomeAlertSysHigh, s.HomeAlertDiaLow, s.HomeAlertDiaHigh, s.HomeAlertPulseLow, s.HomeAlertPulseHigh, s.HomeAlertGlucoseLow, s.HomeAlertGlucoseHigh, false);

		/// The patient's own limits where a doctor set them, else the company's.
		public static HospitalHomeLimits Effective(HospitalPortalSettings s, HospitalHomeReadingLimit? own) =>
			own == null ? Defaults(s)
			: new(own.SysLow, own.SysHigh, own.DiaLow, own.DiaHigh, own.PulseLow, own.PulseHigh, own.GlucoseLow, own.GlucoseHigh, true, own.SetAt);

		/// What of this reading is outside the limits ("sys", "dia", "pulse", "glucose"); empty when it is within them.
		public static IReadOnlyList<string> Outside(HospitalHomeLimits l, HospitalHomeReading r)
		{
			var o = new List<string>();
			static bool Out(int? v, int lo, int hi) => v is int x && (x < lo || x > hi);
			if (Out(r.Systolic, l.SysLow, l.SysHigh)) o.Add("sys");
			if (Out(r.Diastolic, l.DiaLow, l.DiaHigh)) o.Add("dia");
			if (Out(r.Pulse, l.PulseLow, l.PulseHigh)) o.Add("pulse");
			if (Out(r.GlucoseMgDl, l.GlucoseLow, l.GlucoseHigh)) o.Add("glucose");
			return o;
		}

		/// Why these limits cannot be saved (the field it is about), or null. `prefix` names the form's fields: "" on the
		/// doctor's trend (sysLow …), "homeAlert" on the portal settings (homeAlertSysLow …).
		public static HospitalResult? Refusal(int sysLow, int sysHigh, int diaLow, int diaHigh, int pulseLow, int pulseHigh, int gluLow, int gluHigh, string prefix = "")
		{
			string F(string name) => prefix.Length == 0 ? char.ToLowerInvariant(name[0]) + name[1..] : prefix + name;
			return Pair(F("SysLow"), F("SysHigh"), sysLow, sysHigh, HospitalHomeReadingRules.SysFloor, HospitalHomeReadingRules.SysCeiling)
				?? Pair(F("DiaLow"), F("DiaHigh"), diaLow, diaHigh, HospitalHomeReadingRules.DiaFloor, HospitalHomeReadingRules.DiaCeiling)
				?? Pair(F("PulseLow"), F("PulseHigh"), pulseLow, pulseHigh, HospitalHomeReadingRules.PulseFloor, HospitalHomeReadingRules.PulseCeiling)
				?? Pair(F("GlucoseLow"), F("GlucoseHigh"), gluLow, gluHigh, HospitalHomeReadingRules.GlucoseFloor, HospitalHomeReadingRules.GlucoseCeiling);

			static HospitalResult? Pair(string lowField, string highField, int low, int high, int floor, int ceiling)
			{
				if (low < floor || low > ceiling) return HospitalResult.FailAt(lowField, "An alert limit is {0} to {1}", floor, ceiling);
				if (high < floor || high > ceiling) return HospitalResult.FailAt(highField, "An alert limit is {0} to {1}", floor, ceiling);
				if (low >= high) return HospitalResult.FailAt(highField, "The upper limit must be above the lower one");
				return null;
			}
		}

		public static HospitalResult? Refusal(HospitalHomeLimitsInput i) =>
			Refusal(i.SysLow, i.SysHigh, i.DiaLow, i.DiaHigh, i.PulseLow, i.PulseHigh, i.GlucoseLow, i.GlucoseHigh);

		public static HospitalResult? SettingsRefusal(HospitalPortalSettings s) =>
			Refusal(s.HomeAlertSysLow, s.HomeAlertSysHigh, s.HomeAlertDiaLow, s.HomeAlertDiaHigh, s.HomeAlertPulseLow, s.HomeAlertPulseHigh, s.HomeAlertGlucoseLow, s.HomeAlertGlucoseHigh, "homeAlert");

		/// Who gets the task, and why: the first of the steps that applies (an employee id of 0 = unassigned). `named` is the
		/// portal settings' person, already checked to hold a clinical hospital role today (null when not).
		public static (int EmployeeId, string Why) Assignee(int? attending, int? primaryDoctor, int? lastVisitDoctor, int? named = null) =>
			attending is int a and > 0 ? (a, HospitalHomeAlertAssign.Attending)
			: primaryDoctor is int p and > 0 ? (p, HospitalHomeAlertAssign.PrimaryDoctor)
			: lastVisitDoctor is int v and > 0 ? (v, HospitalHomeAlertAssign.LastVisit)
			: named is int n and > 0 ? (n, HospitalHomeAlertAssign.Settings)
			: (0, HospitalHomeAlertAssign.Desk);

		/// p137b: the hospital roles that read the clinical file (HospitalAccessService's `clinical`): reception and the
		/// cashier read the administrative file only, so an alert about values never goes to them.
		public static readonly IReadOnlyList<string> ClinicalRoles = HospitalRoles.All
			.Where(r => r != HospitalRoles.HospitalReception && r != HospitalRoles.HospitalCashier && r != HospitalRoles.HospitalCashSupervisor).ToList();

		public const string OwnerField = "homeAlertEmployeeId";
		public const string OwnerRefused = "Choose a member of the hospital's clinical staff";

		/// p137c: who may be named for the alert. An active employee of the company with a current clinical hospital role;
		/// or, only while the Hospital scope is bootstrap-open (no role configured or required, so the module lets everyone
		/// in), an active employee linked to an active practitioner record. Never "any employee": a cashier is refused.
		public static bool Qualifies(bool activeEmployee, bool clinicalRole, bool hospitalOpen, bool activePractitioner) =>
			activeEmployee && (clinicalRole || (hospitalOpen && activePractitioner));

		public static (string Ar, string En) Why(string why) => why switch
		{
			HospitalHomeAlertAssign.Attending => ("الطبيب المعالج في إقامة المريض الحالية", "the attending doctor of the patient's open admission"),
			HospitalHomeAlertAssign.PrimaryDoctor => ("الطبيب المسجَّل للمريض", "the patient's registered doctor"),
			HospitalHomeAlertAssign.LastVisit => ("طبيب آخر زيارة أنهاها المريض", "the doctor of the patient's latest finished visit"),
			HospitalHomeAlertAssign.Settings => ("لا طبيب معالج ولا زيارة؛ المسؤول المحدد في الإعدادات", "no attending doctor and no visit; the person named in the settings"),
			_ => ("لا طبيب معالج ولا زيارة، ولم يُحدَّد في الإعدادات مسؤول لتنبيهات القراءات المنزلية", "no attending doctor and no visit, and the settings name no one for home-reading alerts"),
		};

		/// The task's words: the file number, the fixed line and the link. No value, no field, no diagnosis, no name.
		public static (string TitleAr, string TitleEn, string Description) TaskText(string mrn, int patientId, string why)
		{
			var (ar, en) = Why(why);
			string link = Link(patientId);
			string head = why == HospitalHomeAlertAssign.Desk
				? $"لم تُسند لأحد لأن: {ar}.\nNot assigned to anyone, because: {en}."
				: $"أُسندت لأن: {ar}.\nAssigned because: {en}.";
			return ($"{mrn} · {TitleAr}", $"{mrn} · {TitleEn}",
				$"{head}\nالقراءات في ملف المريض / The readings are on the patient's file: {link}");
		}
	}

	/// The doctor's limits and the alert a home reading raises.
	public sealed class HospitalHomeAlertService
	{
		private readonly CrossDbContext _db;
		private readonly INotificationService? _notify;
		private readonly IPlatformRoleDirectory? _roles;
		/// `roles` reads whether the Hospital scope is bootstrap-open (p137c). Without it nobody qualifies through a
		/// practitioner record: the alert falls to unassigned, never to someone the module would not let in.
		public HospitalHomeAlertService(CrossDbContext db, INotificationService? notify = null, IPlatformRoleDirectory? roles = null) { _db = db; _notify = notify; _roles = roles; }

		/// The limits this patient's readings are held to, or null where home readings are off or not set up.
		public static async Task<HospitalHomeLimits?> LimitsAsync(CrossDbContext db, int companyId, int patientId, CancellationToken ct = default)
		{
			try
			{
				var s = await db.Set<HospitalPortalSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId, ct);
				if (s == null || !s.HomeReadings) return null;
				var own = await db.Set<HospitalHomeReadingLimit>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId && x.PatientId == patientId, ct);
				return HospitalHomeAlertRules.Effective(s, own);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }   // the slice not applied
		}

		/// The doctor sets (or, with Reset, removes) one patient's limits. The screen's gate has already checked the
		/// doctor's right and the record; the patient must still be this company's.
		public async Task<HospitalResult> SaveLimitsAsync(BusinessContext ctx, int patientId, HospitalHomeLimitsInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _db.HospitalPatients.AsNoTracking().AnyAsync(p => p.ID == patientId && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (!input.Reset && HospitalHomeAlertRules.Refusal(input) is { } why) return why;
			try
			{
				var row = await _db.Set<HospitalHomeReadingLimit>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.PatientId == patientId, ct);
				if (input.Reset)
				{
					if (row != null) { _db.Remove(row); await _db.SaveChangesAsync(ct); }
					return HospitalResult.Success(patientId);
				}
				if (row == null) { row = new HospitalHomeReadingLimit { CompanyId = ctx.CompanyId, PatientId = patientId }; _db.Add(row); }
				row.SysLow = input.SysLow; row.SysHigh = input.SysHigh; row.DiaLow = input.DiaLow; row.DiaHigh = input.DiaHigh;
				row.PulseLow = input.PulseLow; row.PulseHigh = input.PulseHigh; row.GlucoseLow = input.GlucoseLow; row.GlucoseHigh = input.GlucoseHigh;
				row.SetByEmployeeId = employeeId; row.SetAt = nowUtc;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(patientId);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalHomeReadingRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
		}

		/// After a new home reading is saved: when it is outside the patient's limits, the care team's one task of the day
		/// (made now, or already made earlier today). True when the team has been told. Never throws: the reading stands
		/// whatever the alert does.
		public async Task<bool> RaiseAsync(int companyId, HospitalPortalSettings s, HospitalHomeReading reading, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!s.HomeReadings || !s.HomeAlerts) return false;
			try
			{
				var own = await _db.Set<HospitalHomeReadingLimit>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId && x.PatientId == reading.PatientId, ct);
				if (HospitalHomeAlertRules.Outside(HospitalHomeAlertRules.Effective(s, own), reading).Count == 0) return false;
				var day = HospitalNursingService.UtcToWard(nowUtc).Date;
				var key = HospitalHomeAlertRules.Key(reading.PatientId, day);
				if (await _db.TaskAutoLogs.AsNoTracking().AnyAsync(l => l.CompanyId == companyId && l.RuleKey == key, ct)) return true;   // told earlier today
				var mrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == reading.PatientId && p.CompanyId == companyId).Select(p => p.Mrn).FirstOrDefaultAsync(ct);
				if (mrn == null) return false;
				var (emp, why) = HospitalHomeAlertRules.Assignee(await AttendingAsync(companyId, reading.PatientId, ct), null /* no primary-doctor field on the file yet */,
					await LastVisitDoctorAsync(companyId, reading.PatientId, ct),
					s.HomeAlertEmployeeId is int named && await QualifiesAsync(_db, _roles, companyId, named, nowUtc, ct) ? named : null);   // p137b/c, step 4
				var (titleAr, titleEn, description) = HospitalHomeAlertRules.TaskText(mrn, reading.PatientId, why);
				var task = new TaskItem
				{
					CompanyId = companyId, Title = titleAr, TitleEn = titleEn, Description = description,
					AssigneeEmployeeId = emp,   // 0 = unassigned: no doctor, and the settings name no one who qualifies
					CreatedByEmployeeId = 0, Priority = "High", DueDate = day, Status = "New", ActualHours = 0m,
					EntityType = EntityRegistry.HospitalPatient, EntityId = reading.PatientId,   // its Open goes through the file's own gate
					CreatedAt = nowUtc, Origin = TaskOrigins.Rule,
				};
				await using (var tx = await _db.Database.BeginTransactionAsync(ct))
				{
					_db.TaskItems.Add(task);
					await _db.SaveChangesAsync(ct);
					_db.TaskAutoLogs.Add(new TaskAutoLog { CompanyId = companyId, RuleKey = key, TaskId = task.ID, CreatedAt = nowUtc });
					await _db.SaveChangesAsync(ct);
					await tx.CommitAsync(ct);
				}
				if (emp > 0 && _notify != null)
				{
					try
					{
						await _notify.NotifyAsync(emp, titleAr, titleEn, "افتح القراءات في ملف المريض.", "Open the readings on the patient's file.",
							HospitalHomeAlertRules.NotificationType, task.ID, HospitalHomeAlertRules.Link(reading.PatientId), companyId, dedupKey: key);
					}
					catch (Exception ex) when (ex is not OperationCanceledException) { }   // the task is made: a notice that fails does not undo it
				}
				return true;
			}
			catch (DbUpdateException)
			{
				// another reading of the same patient made the day's task a moment ago (the key is unique per company)
				_db.ChangeTracker.Clear();
				return await _db.TaskAutoLogs.AsNoTracking().AnyAsync(l => l.CompanyId == companyId && l.RuleKey == HospitalHomeAlertRules.Key(reading.PatientId, HospitalNursingService.UtcToWard(nowUtc).Date), ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { _db.ChangeTracker.Clear(); return false; }   // the slice not applied
		}

		/// p137c: whether the Hospital scope is bootstrap-open for the company: the platform role directory's own answer,
		/// the same two reads ModuleAccessServiceBase makes. No directory = not open (fail closed).
		public static async Task<bool> HospitalOpenAsync(IPlatformRoleDirectory? roles, int companyId, CancellationToken ct = default) =>
			roles != null && !await roles.AnyConfiguredAsync(companyId, EntityRegistry.ScopeHospital, ct) && !await roles.EnforcedAsync(companyId, EntityRegistry.ScopeHospital, ct);

		/// p137b/c: whether this employee may be named for the alert today (HospitalHomeAlertRules.Qualifies).
		public static async Task<bool> QualifiesAsync(CrossDbContext db, IPlatformRoleDirectory? roles, int companyId, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			bool active = await db.Employee.AsNoTracking().AnyAsync(e => e.ID == employeeId && e.EmpCompanyID == companyId && e.IsActive, ct);
			if (!active) return false;
			bool clinical = await ClinicalStaff(db, companyId, nowUtc).AnyAsync(id => id == employeeId, ct);
			bool open = !clinical && await HospitalOpenAsync(roles, companyId, ct);
			bool practitioner = open && await db.HospitalPractitioners.AsNoTracking().OfEmployee(companyId, employeeId, activeOnly: true).AnyAsync(ct);   // the sg104 link
			return HospitalHomeAlertRules.Qualifies(active, clinical, open, practitioner);
		}

		/// p137c: everyone who may be named, for the settings picker: the clinical-role holders, and while the Hospital scope
		/// is bootstrap-open the active employees linked to an active practitioner (OfEmployee's link, read for all at once).
		public static async Task<IReadOnlyList<int>> NamableAsync(CrossDbContext db, IPlatformRoleDirectory? roles, int companyId, DateTime nowUtc, CancellationToken ct = default)
		{
			var ids = await ClinicalStaff(db, companyId, nowUtc).ToListAsync(ct);
			if (await HospitalOpenAsync(roles, companyId, ct))
				ids.AddRange(await (from p in db.HospitalPractitioners.AsNoTracking()
									join e in db.Employee.AsNoTracking() on p.EmployeeId equals (int?)e.ID
									where p.CompanyId == companyId && p.IsActive && e.EmpCompanyID == companyId && e.IsActive
									select e.ID).ToListAsync(ct));
			return ids.Distinct().ToList();
		}

		/// p137b: the people the settings may name - active employees of the company with a current clinical hospital role.
		public static IQueryable<int> ClinicalStaff(CrossDbContext db, int companyId, DateTime nowUtc)
		{
			var roles = HospitalHomeAlertRules.ClinicalRoles.ToList();
			return from e in db.Employee.AsNoTracking()
				   where e.EmpCompanyID == companyId && e.IsActive
					  && db.Set<PlatformRoleAssignment>().Any(a => a.PrincipalId == e.ID && a.CompanyID == companyId && a.Scope == EntityRegistry.ScopeHospital
						  && a.PrincipalType == PlatformPrincipalTypes.Employee && a.IsActive && (a.ValidTo == null || a.ValidTo > nowUtc) && roles.Contains(a.Role))
				   select e.ID;
		}

		/// Step 1: the attending doctor of the patient's open admission, if they still work here.
		private Task<int?> AttendingAsync(int companyId, int patientId, CancellationToken ct) =>
			(from a in _db.HospitalAdmissions.AsNoTracking()
			 join e in _db.Employee.AsNoTracking() on a.AttendingEmployeeId equals (int?)e.ID
			 where a.CompanyId == companyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active && e.EmpCompanyID == companyId && e.IsActive
			 orderby a.AdmittedAt descending
			 select (int?)e.ID).FirstOrDefaultAsync(ct);

		/// Step 3: the doctor of the patient's latest finished visit, if they still work here.
		private Task<int?> LastVisitDoctorAsync(int companyId, int patientId, CancellationToken ct) =>
			(from a in _db.HospitalAppointments.AsNoTracking()
			 join d in _db.HospitalPractitioners.AsNoTracking() on a.PractitionerId equals d.ID
			 join e in _db.Employee.AsNoTracking() on d.EmployeeId equals (int?)e.ID
			 where a.CompanyId == companyId && a.PatientId == patientId && a.Status == HospitalAppointmentStatus.Done && e.EmpCompanyID == companyId && e.IsActive
			 orderby a.AppointmentDate descending, a.StartMinute descending, a.ID descending
			 select (int?)e.ID).FirstOrDefaultAsync(ct);
	}
}
