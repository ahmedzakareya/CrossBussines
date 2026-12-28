using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL D1 — the code status. A doctor records it on the patient's file; each decision is written once and the
	// latest is the patient's code status. A change needs a reason; Limited needs its limits. The screens show it in the
	// theme's colours: no resuscitation in danger, limited in info, full or not recorded in grey.
	// ==========================================================================================
	public sealed class HospitalCodeStatusInput
	{
		public string? Status { get; set; }
		public string? Limits { get; set; }
		public string? DecidedWith { get; set; }
		public string? Reason { get; set; }
	}

	public sealed class HospitalCodeStatusSettingsInput
	{
		public int? ReviewDays { get; set; }
		public bool NotRecordedShows { get; set; }
		public bool ReasonOnFirst { get; set; }
	}

	/// The patient's code status now: the latest decision, by whom, and whether it is due for review.
	public sealed record HospitalCodeStatusNow(string Status, string? Limits, string DecidedWith, DateTime SetAt, string? By, string? ByEn, bool ReviewDue);

	public sealed record HospitalCodeStatusRow(int Id, string Status, string? Limits, string DecidedWith, string? Reason, DateTime SetAt, string? By, string? ByEn);

	public sealed record HospitalCodeStatusPolicy(int ReviewDays, bool NotRecordedShows, bool ReasonOnFirst);

	public static class HospitalCodeStatusRules
	{
		public const int LimitsMax = 500, ReasonMax = 500, MaxReviewDays = 365;
		public static readonly HospitalCodeStatusPolicy Defaults = new(0, true, false);

		public const string NeedStatus = "Choose the code status";
		public const string NeedLimits = "Write what is done and what is not";
		public const string LimitsTooLong = "The limits are at most {0} characters";
		public const string NeedDecidedWith = "Choose who the decision was made with";
		public const string NeedReason = "Write why the code status changes";
		public const string NeedFirstReason = "Write the reason for this decision";
		public const string ReasonTooLong = "The reason is at most {0} characters";
		public const string Unchanged = "This is already the patient's code status";
		public const string DoctorsOnly = "Only a doctor records a code status";
		public const string Deceased = "The patient has died";
		public const string ReviewRange = "The review is between 0 and {0} days";
		public const string NoTable = "The code status is not set up on this database yet";

		/// The status's label key (HospitalResources). Not recorded is null.
		public static string Label(string? status) => status switch
		{
			HospitalCodeStatusCode.Full => "Full resuscitation",
			HospitalCodeStatusCode.Dnr => "Do not resuscitate",
			HospitalCodeStatusCode.Dni => "Do not intubate",
			HospitalCodeStatusCode.DnrDni => "Do not resuscitate or intubate",
			HospitalCodeStatusCode.Limited => "Limited measures",
			_ => "Code status not recorded",
		};

		/// The short label for a badge or a narrow column.
		public static string Short(string? status) => status switch
		{
			HospitalCodeStatusCode.Full => "Full code",
			HospitalCodeStatusCode.Dnr => "DNR",
			HospitalCodeStatusCode.Dni => "DNI",
			HospitalCodeStatusCode.DnrDni => "DNR/DNI",
			HospitalCodeStatusCode.Limited => "Limited",
			_ => "Not recorded",
		};

		public static string DecidedWithLabel(string? who) => who switch
		{
			HospitalCodeStatusDecidedWith.Patient => "With the patient",
			HospitalCodeStatusDecidedWith.Family => "With the family",
			HospitalCodeStatusDecidedWith.Proxy => "With the patient's representative",
			HospitalCodeStatusDecidedWith.Team => "By the care team",
			_ => "—",
		};

		/// The theme's tone: no resuscitation is danger, limited is info, full and not recorded are grey. Never green or amber.
		public static string Tone(string? status) => status switch
		{
			HospitalCodeStatusCode.Dnr or HospitalCodeStatusCode.Dni or HospitalCodeStatusCode.DnrDni => "danger",
			HospitalCodeStatusCode.Limited => "info",
			_ => "secondary",
		};

		/// The first refusal, under its field. `current` is the latest decision (null when none).
		public static HospitalResult? Refusal(HospitalCodeStatusInput i, HospitalCodeStatus? current, bool reasonOnFirst)
		{
			var status = i.Status?.Trim();
			if (string.IsNullOrEmpty(status) || !HospitalCodeStatusCode.All.Contains(status)) return HospitalResult.FailAt("status", NeedStatus);
			var limits = i.Limits?.Trim();
			if (status == HospitalCodeStatusCode.Limited && string.IsNullOrEmpty(limits)) return HospitalResult.FailAt("limits", NeedLimits);
			if (status == HospitalCodeStatusCode.Limited && limits!.Length > LimitsMax) return HospitalResult.FailAt("limits", LimitsTooLong, LimitsMax);
			if (string.IsNullOrWhiteSpace(i.DecidedWith) || !HospitalCodeStatusDecidedWith.All.Contains(i.DecidedWith.Trim())) return HospitalResult.FailAt("decidedWith", NeedDecidedWith);
			var reason = i.Reason?.Trim();
			if (current != null && current.Status == status && (status != HospitalCodeStatusCode.Limited || current.Limits == limits))
				return HospitalResult.FailAt("status", Unchanged);
			if (string.IsNullOrEmpty(reason) && current != null) return HospitalResult.FailAt("reason", NeedReason);
			if (string.IsNullOrEmpty(reason) && reasonOnFirst) return HospitalResult.FailAt("reason", NeedFirstReason);
			if (reason?.Length > ReasonMax) return HospitalResult.FailAt("reason", ReasonTooLong, ReasonMax);
			return null;
		}

		/// The downtime paper's line (Report Studio sources write both languages themselves): the status, its limits, and
		/// who it was decided with; "not recorded" when there is none and the company shows it, else nothing.
		public static string? Paper(HospitalCodeStatusNow? now, bool notRecordedShows, bool ar)
		{
			if (now == null) return notRecordedShows ? (ar ? "حالة الإنعاش غير مسجّلة" : "Code status not recorded") : null;
			string label = now.Status switch
			{
				HospitalCodeStatusCode.Full => ar ? "إنعاش كامل" : "Full resuscitation",
				HospitalCodeStatusCode.Dnr => ar ? "لا يُنعَش (DNR)" : "Do not resuscitate (DNR)",
				HospitalCodeStatusCode.Dni => ar ? "لا يُنبَّب (DNI)" : "Do not intubate (DNI)",
				HospitalCodeStatusCode.DnrDni => ar ? "لا يُنعَش ولا يُنبَّب (DNR/DNI)" : "Do not resuscitate or intubate (DNR/DNI)",
				HospitalCodeStatusCode.Limited => ar ? "إجراءات محدودة" : "Limited measures",
				_ => now.Status,
			};
			return (ar ? "حالة الإنعاش: " : "Code status: ") + label + (now.Limits is string l ? " — " + l : "");
		}

		public static HospitalResult? ReviewRefusal(int? days) =>
			days is >= 0 and <= MaxReviewDays ? null : HospitalResult.FailAt("reviewDays", ReviewRange, MaxReviewDays);

		/// Due for review when the company reviews (days > 0) and the decision is older than that.
		public static bool ReviewDue(DateTime setAtUtc, int reviewDays, DateTime nowUtc) => reviewDays > 0 && (nowUtc - setAtUtc).TotalDays > reviewDays;
	}

	public sealed class HospitalCodeStatusService
	{
		private readonly CrossDbContext _db;
		public HospitalCodeStatusService(CrossDbContext db) { _db = db; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalCodeStatus> Rows(int co) => _db.Set<HospitalCodeStatus>().Where(x => x.CompanyId == co);

		public async Task<HospitalCodeStatusPolicy> PolicyAsync(int companyId, CancellationToken ct = default)
		{
			try
			{
				return await _db.Set<HospitalCodeStatusSettings>().AsNoTracking().Where(s => s.CompanyId == companyId)
					.Select(s => new HospitalCodeStatusPolicy(s.ReviewDays, s.NotRecordedShows, s.ReasonOnFirst)).FirstOrDefaultAsync(ct) ?? HospitalCodeStatusRules.Defaults;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalCodeStatusRules.Defaults; }
		}

		/// The code status now of each patient that has one (a patient with none is absent). No table yet = none.
		public async Task<Dictionary<int, HospitalCodeStatusNow>> CurrentAsync(int companyId, IEnumerable<int> patientIds, DateTime nowUtc, CancellationToken ct = default)
		{
			var ids = patientIds.Distinct().ToList();
			if (ids.Count == 0) return new();
			var policy = await PolicyAsync(companyId, ct);
			try
			{
				var latest = Rows(companyId).AsNoTracking().Where(x => ids.Contains(x.PatientId))
					.Where(x => !Rows(companyId).Any(y => y.PatientId == x.PatientId && (y.SetAt > x.SetAt || (y.SetAt == x.SetAt && y.ID > x.ID))));
				var rows = await (from s in latest
								  join e in _db.Employee.AsNoTracking() on s.SetByEmployeeId equals e.ID into ee
								  from e in ee.DefaultIfEmpty()
								  select new { s, e.FullName, e.FullNameEn }).ToListAsync(ct);
				return rows.ToDictionary(r => r.s.PatientId, r => new HospitalCodeStatusNow(r.s.Status, r.s.Limits, r.s.DecidedWith, r.s.SetAt, r.FullName, r.FullNameEn,
					HospitalCodeStatusRules.ReviewDue(r.s.SetAt, policy.ReviewDays, nowUtc)));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		/// Every decision on the patient, newest first.
		public async Task<List<HospitalCodeStatusRow>> HistoryAsync(int companyId, int patientId, CancellationToken ct = default)
		{
			try
			{
				var rows = await (from s in Rows(companyId).AsNoTracking().Where(x => x.PatientId == patientId)
								  join e in _db.Employee.AsNoTracking() on s.SetByEmployeeId equals e.ID into ee
								  from e in ee.DefaultIfEmpty()
								  orderby s.SetAt descending, s.ID descending
								  select new { s, e.FullName, e.FullNameEn }).Take(50).ToListAsync(ct);
				return rows.Select(r => new HospitalCodeStatusRow(r.s.ID, r.s.Status, r.s.Limits, r.s.DecidedWith, r.s.Reason, r.s.SetAt, r.FullName, r.FullNameEn)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		/// A doctor is an active practitioner of this company who is this employee — through the one employee-to-practitioner
		/// helper (sg104), like every other such lookup.
		public Task<bool> IsDoctorAsync(int companyId, int? employeeId, CancellationToken ct = default) =>
			_db.HospitalPractitioners.AsNoTracking().OfEmployee(companyId, employeeId, activeOnly: true).AnyAsync(ct);

		/// Records a decision. Doctors only; the patient's file must be this company's, open and alive.
		public async Task<HospitalResult> SetAsync(BusinessContext ctx, int patientId, HospitalCodeStatusInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			int c = ctx.CompanyId;
			if (employeeId is not int me || !await IsDoctorAsync(c, me, ct)) return HospitalResult.Fail(HospitalCodeStatusRules.DoctorsOnly);
			var patient = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == patientId && p.CompanyId == c && p.IsActive)
				.Select(p => new { p.ID, p.DeceasedAt }).FirstOrDefaultAsync(ct);
			if (patient == null) return HospitalResult.Fail("not_found");
			if (patient.DeceasedAt != null) return HospitalResult.Fail(HospitalCodeStatusRules.Deceased);
			var policy = await PolicyAsync(c, ct);
			try
			{
				var current = await Rows(c).AsNoTracking().Where(x => x.PatientId == patientId).OrderByDescending(x => x.SetAt).ThenByDescending(x => x.ID).FirstOrDefaultAsync(ct);
				if (HospitalCodeStatusRules.Refusal(input, current, policy.ReasonOnFirst) is { } bad) return bad;
				var status = input.Status!.Trim();
				var reason = input.Reason?.Trim();
				var row = new HospitalCodeStatus
				{
					CompanyId = c, PatientId = patientId, Status = status,
					Limits = status == HospitalCodeStatusCode.Limited ? input.Limits!.Trim() : null,
					DecidedWith = input.DecidedWith!.Trim(), Reason = string.IsNullOrEmpty(reason) ? null : reason,
					SetByEmployeeId = me, SetAt = nowUtc,
				};
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalCodeStatusRules.NoTable); }
		}

		public async Task<HospitalResult> SavePolicyAsync(BusinessContext ctx, HospitalCodeStatusSettingsInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (HospitalCodeStatusRules.ReviewRefusal(input.ReviewDays) is { } bad) return bad;
			try
			{
				var row = await _db.Set<HospitalCodeStatusSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
				if (row == null) { row = new HospitalCodeStatusSettings { CompanyId = ctx.CompanyId }; _db.Add(row); }
				row.ReviewDays = input.ReviewDays!.Value; row.NotRecordedShows = input.NotRecordedShows; row.ReasonOnFirst = input.ReasonOnFirst;
				row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalCodeStatusRules.NoTable); }
		}
	}
}
