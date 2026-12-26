using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg32 — THE EARLY-WARNING RESPONSE: a worsening patient, and an alert nobody answered.
	//   · TREND (TrendOn): a set whose score rose by TrendRise or more over the lowest set on the SAME scale in the last
	//     TrendHours raises an urgent task even though no threshold was crossed (1 → 3 → 4 in eight hours). A set that
	//     already escalates is the threshold's alert, not a trend's; a change of scale is never a rise; and no trend is
	//     raised while the patient still has an open early-warning task on that scale. MEOWS has no total: its trend is
	//     the count of yellow triggers (a red one already escalates).
	//   · RESPONSE (TrackResponse): each alert carries the time it must be answered by (per risk). An answer is a
	//     clinical act with a note: the nurse closes the task saying what was done, or a doctor records a review. Nobody
	//     answering by then sends it to the attending doctor, and OnCallAfterMinutes later to the on-call doctor of that
	//     doctor's department — the same chain the device alarms use (HospitalEscalationChain), each step claimed in the
	//     database before anyone is told, so it is told once.
	// Both switches default off: with no settings row the hospital works exactly as it did.
	// ==========================================================================================
	public sealed class HospitalEwsSettingsInput
	{
		public bool TrackResponse { get; set; }
		public bool TrendOn { get; set; }
		public int? TrendRise { get; set; }
		public int? TrendHours { get; set; }
		public int? MinutesHigh { get; set; }
		public int? MinutesMedium { get; set; }
		public int? MinutesLow { get; set; }
		public int? MinutesTrend { get; set; }
		public int? OnCallAfterMinutes { get; set; }
	}

	public sealed class HospitalEwsAnswerInput
	{
		public string? Kind { get; set; }
		public string? Note { get; set; }
	}

	public sealed record HospitalEwsAlertRow(HospitalEwsAlert Alert, string Patient, string PatientEn, string Mrn, string? AnsweredBy, string? EscalatedTo, string? OnCallTo);

	public static class HospitalEwsRules
	{
		public const string Attending = "attending";
		public const string OnCall = "oncall";
		public const int NoteMax = 500;

		/// The field each refusal belongs under (the settings card shows it in red there).
		public const string BadRise = "Enter a rise of 1 to 10 points";
		public const string BadHours = "Enter 1 to 48 hours";
		public const string BadMinutes = "Enter 5 to 240 minutes";
		public const string NoteNeeded = "Write what was done for this alert";
		public const string NoteTooLong = "The note is too long (500 characters at most)";
		public const string DoctorsOnly = "Only a doctor records a review";
		public const string AlreadyAnswered = "This alert is already answered";

		/// Each field's refusal, in the order the card shows them; empty when the settings may be saved.
		public static IReadOnlyList<(string Field, string Error)> Validate(HospitalEwsSettingsInput i)
		{
			var list = new List<(string, string)>();
			if (i.TrendRise is not (>= 1 and <= 10)) list.Add(("trendRise", BadRise));
			if (i.TrendHours is not (>= 1 and <= 48)) list.Add(("trendHours", BadHours));
			foreach (var (f, v) in new[] { ("minutesHigh", i.MinutesHigh), ("minutesMedium", i.MinutesMedium), ("minutesLow", i.MinutesLow), ("minutesTrend", i.MinutesTrend), ("onCallAfterMinutes", i.OnCallAfterMinutes) })
				if (v is not (>= 5 and <= 240)) list.Add((f, BadMinutes));
			return list;
		}

		/// The score a set is compared on: NEWS2 and PEWS their total, MEOWS its yellow triggers.
		public static int? Value(string? scale, int? total, int? meowsYellow) => (scale ?? HospitalEwsScale.News2) == HospitalEwsScale.Meows ? meowsYellow : total;

		/// (lowest, now) when the set rose by at least `rise` over the lowest earlier set on the SAME scale within `hours`
		/// before it; null otherwise (no earlier set, another scale, or not enough of a rise).
		public static (int From, int To)? Rise(string scale, int? now, DateTime takenAt, IEnumerable<(DateTime TakenAt, string? Scale, int? Value)> earlier, int rise, int hours)
		{
			if (now is not int to) return null;
			var from = takenAt.AddHours(-hours);
			var lows = earlier.Where(e => (e.Scale ?? HospitalEwsScale.News2) == scale && e.TakenAt >= from && e.TakenAt < takenAt && e.Value is int).Select(e => e.Value!.Value).ToList();
			if (lows.Count == 0) return null;
			int low = lows.Min();
			return to - low >= rise ? (low, to) : null;
		}

		/// The minutes an alert may wait for its answer.
		public static int Minutes(HospitalEwsSettings s, string kind, string? risk) => kind == HospitalEwsAlertKind.Trend ? s.MinutesTrend
			: risk == HospitalNews2Risk.High ? s.MinutesHigh : risk == HospitalNews2Risk.Medium ? s.MinutesMedium : s.MinutesLow;

		/// The steps now due for an unanswered alert: the attending doctor at its due time, the on-call doctor `onCallAfter`
		/// minutes later. An answered alert has none.
		public static IReadOnlyList<string> Due(HospitalEwsAlert a, DateTime nowUtc, int onCallAfter)
		{
			var list = new List<string>();
			if (a.AnsweredAt != null || nowUtc < a.ResponseDueAt) return list;
			if (a.EscalatedAt == null) list.Add(Attending);
			if (a.OnCallAt == null && nowUtc >= a.ResponseDueAt.AddMinutes(onCallAfter)) list.Add(OnCall);
			return list;
		}

		public const string BadDepartment = "Choose an active department";

		/// sg33: overdue and sent to no one - no attending doctor and no on-call doctor to take it (the screen shows it in
		/// red). Only while tracking is on: with it off nothing is sent by design.
		public static bool NobodyToTell(HospitalEwsAlert a, DateTime nowUtc, bool tracking) =>
			tracking && a.AnsweredAt == null && nowUtc >= a.ResponseDueAt && a.EscalatedAt == null && a.OnCallAt == null;

		/// sg33: the attending step was passed with no attending doctor and the on-call doctor was told straight away.
		public static bool WentStraightToOnCall(HospitalEwsAlert a) => a.EscalatedAt != null && a.EscalatedToEmployeeId == null && a.OnCallEmployeeId != null;

		/// A trend task's code: "TREND|NEWS2|1-4" (the scale, the lowest and the new score).
		public static string TrendTitle(string scale, int from, int to) => $"TREND|{scale}|{from}-{to}";

		/// Whether a nursing task is an early-warning one on this scale (a threshold's or a trend's): the code it carries.
		public static bool IsEwsTask(string title, string scale) => title.StartsWith(scale + "|", StringComparison.Ordinal) || title.StartsWith("TREND|" + scale + "|", StringComparison.Ordinal);

		public static string? CleanNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();
	}

	public sealed class HospitalEwsResponseService
	{
		public const string NoTable = "The early-warning response tables are not created yet (hospital_ews_response.sql).";
		public const string NotificationType = "hospital_ews_alert";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly INotificationService _notify;
		public HospitalEwsResponseService(CrossDbContext db, IHospitalAccessService access, INotificationService notify) { _db = db; _access = access; _notify = notify; }

		private static bool Missing(Exception e) => e is Microsoft.Data.SqlClient.SqlException s && s.Number is 207 or 208;
		private IQueryable<HospitalEwsAlert> Alerts(BusinessContext ctx) => _db.Set<HospitalEwsAlert>().Where(x => x.CompanyId == ctx.CompanyId);

		/// The company's settings; null when it has none or the slice is not installed (= both switches off).
		public static async Task<HospitalEwsSettings?> SettingsRowAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			try { return await db.Set<HospitalEwsSettings>().AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == companyId, ct); }
			catch (Exception e) when (Missing(e)) { return null; }
		}

		/// After a set is saved (HospitalObservationService.RecordAsync): the threshold task it raised becomes a tracked
		/// alert, or a set that rose without crossing a threshold raises the trend task. Nothing when both are off.
		/// Returns the trend task, if one was raised.
		public static async Task<HospitalNursingTask?> AfterSetAsync(CrossDbContext db, int companyId, HospitalObservation set, HospitalNursingTask? thresholdTask, DateTime nowUtc, CancellationToken ct)
		{
			// sg91: an emergency department set has no admission. With a null AdmissionId every lookup below would compare
			// null with null, which EF turns into IS NULL - every emergency set of every patient. Such a set never escalates here.
			if (set.AdmissionId is not int adm) return null;
			var s = await SettingsRowAsync(db, companyId, ct);
			if (s == null || (!s.TrackResponse && !s.TrendOn)) return null;
			string scale = set.Scale ?? HospitalEwsScale.News2;
			int? now = HospitalEwsRules.Value(scale, set.News2, set.MeowsYellow);
			if (thresholdTask != null)
			{
				// one open alert per patient and scale: a repeat set while it is still unanswered keeps chasing that one
				if (s.TrackResponse && !await db.Set<HospitalEwsAlert>().AnyAsync(a => a.CompanyId == companyId && a.AdmissionId == adm && a.Scale == scale && a.AnsweredAt == null, ct))
					db.Add(Alert(s, set, scale, HospitalEwsAlertKind.Threshold, null, now, thresholdTask.ID, nowUtc));
				await db.SaveChangesAsync(ct);
				return null;
			}
			if (!s.TrendOn) return null;
			var earlier = await db.Set<HospitalObservation>().AsNoTracking()
				.Where(o => o.CompanyId == companyId && o.AdmissionId == adm && o.ID != set.ID && o.TakenAt >= set.TakenAt.AddHours(-s.TrendHours) && o.TakenAt < set.TakenAt)
				.Select(o => new { o.TakenAt, o.Scale, o.News2, o.MeowsYellow }).ToListAsync(ct);
			if (HospitalEwsRules.Rise(scale, now, set.TakenAt, earlier.Select(e => (e.TakenAt, e.Scale, HospitalEwsRules.Value(e.Scale, e.News2, e.MeowsYellow))), s.TrendRise, s.TrendHours) is not var (from, to))
				return null;
			// no second alert while one on this scale is open: an unticked early-warning task, or an unanswered alert
			var open = await db.Set<HospitalNursingTask>().AsNoTracking().Where(t => t.CompanyId == companyId && t.AdmissionId == adm && t.DoneAt == null).Select(t => t.Title).ToListAsync(ct);
			if (open.Any(t => HospitalEwsRules.IsEwsTask(t, scale))) return null;
			if (s.TrackResponse && await db.Set<HospitalEwsAlert>().AnyAsync(a => a.CompanyId == companyId && a.AdmissionId == adm && a.Scale == scale && a.AnsweredAt == null, ct)) return null;
			var task = new HospitalNursingTask
			{
				CompanyId = companyId, AdmissionId = adm, PatientId = set.PatientId, Title = HospitalEwsRules.TrendTitle(scale, from, to),
				DueAt = nowUtc, CreatedAt = nowUtc, CreatedByEmployeeId = set.RecordedByEmployeeId,
			};
			db.Add(task);
			await db.SaveChangesAsync(ct);
			if (s.TrackResponse)
			{
				db.Add(Alert(s, set, scale, HospitalEwsAlertKind.Trend, from, to, task.ID, nowUtc));
				await db.SaveChangesAsync(ct);
			}
			return task;
		}

		private static HospitalEwsAlert Alert(HospitalEwsSettings s, HospitalObservation set, string scale, string kind, int? from, int? to, int taskId, DateTime nowUtc) => new()
		{
			CompanyId = set.CompanyId, AdmissionId = set.AdmissionId!.Value, PatientId = set.PatientId, ObservationId = set.ID, TaskId = taskId,
			Scale = scale, Kind = kind, Risk = set.News2Risk, FromScore = from, ToScore = to, RaisedAt = nowUtc,
			ResponseDueAt = nowUtc.AddMinutes(HospitalEwsRules.Minutes(s, kind, set.News2Risk)),
		};

		/// The board's tick (HospitalNursingService.DoneTaskAsync) on a task that carries an open tracked alert: the note is
		/// the answer. Null when the task carries none (or tracking is off), so the tick works as it always has.
		public static async Task<int?> TrackedAlertAsync(CrossDbContext db, int companyId, int taskId, CancellationToken ct)
		{
			var s = await SettingsRowAsync(db, companyId, ct);
			if (s?.TrackResponse != true) return null;
			try { return await db.Set<HospitalEwsAlert>().AsNoTracking().Where(a => a.CompanyId == companyId && a.TaskId == taskId && a.AnsweredAt == null).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct); }
			catch (Exception e) when (Missing(e)) { return null; }
		}

		/// The board's task ids whose tick asks for a note.
		public static async Task<IReadOnlyCollection<int>> TrackedTasksAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> taskIds, CancellationToken ct)
		{
			if (taskIds.Count == 0) return Array.Empty<int>();
			var s = await SettingsRowAsync(db, companyId, ct);
			if (s?.TrackResponse != true) return Array.Empty<int>();
			try { return await db.Set<HospitalEwsAlert>().AsNoTracking().Where(a => a.CompanyId == companyId && a.TaskId != null && taskIds.Contains(a.TaskId.Value) && a.AnsweredAt == null).Select(a => a.TaskId!.Value).ToListAsync(ct); }
			catch (Exception e) when (Missing(e)) { return Array.Empty<int>(); }
		}

		/// Marks an alert answered, once: the claim lands for one read only.
		public static async Task<bool> ClaimAnswerAsync(CrossDbContext db, int companyId, int alertId, string kind, string note, int? employeeId, DateTime nowUtc, CancellationToken ct) =>
			await db.Set<HospitalEwsAlert>().Where(a => a.CompanyId == companyId && a.ID == alertId && a.AnsweredAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(a => a.AnsweredAt, nowUtc).SetProperty(a => a.AnsweredByEmployeeId, employeeId)
					.SetProperty(a => a.AnswerKind, kind).SetProperty(a => a.AnswerNote, note), ct) == 1;

		public const string TaskAlreadyDone = "This task is already done";

		/// The nurse's answer: the task ticked and the alert answered in ONE transaction - both land, or neither (a task
		/// someone already ticked leaves the alert unanswered, never an answered alert on a task still open).
		public static async Task<HospitalResult> TickAndAnswerAsync(CrossDbContext db, int companyId, int taskId, int alertId, string note, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(db);
			int n = await db.Set<HospitalNursingTask>().Where(x => x.CompanyId == companyId && x.ID == taskId && x.DoneAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.DoneAt, nowUtc).SetProperty(x => x.DoneByEmployeeId, employeeId), ct);
			if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(TaskAlreadyDone); }
			if (!await ClaimAnswerAsync(db, companyId, alertId, HospitalEwsAnswerKind.NurseResponse, note, employeeId, nowUtc, ct)) { await tx.RollbackAsync(); return HospitalResult.Fail(HospitalEwsRules.AlreadyAnswered); }
			await tx.CommitAsync();
			return HospitalResult.Success(taskId);
		}

		/// An answer from the alerts screen: the nurse's (the task closes with it) or a doctor's review.
		public async Task<HospitalResult> AnswerAsync(BusinessContext ctx, int alertId, HospitalEwsAnswerInput? input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			string kind = input?.Kind ?? "";
			if (!HospitalEwsAnswerKind.All.Contains(kind)) return HospitalResult.Fail("not_found");
			var note = HospitalEwsRules.CleanNote(input?.Note);
			if (note == null) return HospitalResult.Fail(HospitalEwsRules.NoteNeeded);
			if (note.Length > HospitalEwsRules.NoteMax) return HospitalResult.Fail(HospitalEwsRules.NoteTooLong);
			try
			{
				var a = await Alerts(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == alertId, ct);
				if (a == null) return HospitalResult.Fail("not_found");
				if (a.AnsweredAt != null) return HospitalResult.Fail(HospitalEwsRules.AlreadyAnswered);
				if (kind == HospitalEwsAnswerKind.DoctorReview
					&& !(employeeId is int e && await _db.HospitalPractitioners.AsNoTracking().AnyAsync(p => p.CompanyId == ctx.CompanyId && p.EmployeeId == e && p.IsActive, ct)))
					return HospitalResult.Fail(HospitalEwsRules.DoctorsOnly);
				// the nurse's answer is the task done, both in one transaction; a doctor's review leaves the task to the nurse
				// (so does a task someone already ticked before tracking was on: then only the answer is recorded)
				if (kind == HospitalEwsAnswerKind.NurseResponse && a.TaskId is int t
					&& await _db.Set<HospitalNursingTask>().AsNoTracking().AnyAsync(x => x.CompanyId == ctx.CompanyId && x.ID == t && x.DoneAt == null, ct))
				{
					var r = await TickAndAnswerAsync(_db, ctx.CompanyId, t, a.ID, note, employeeId, nowUtc, ct);
					return r.Ok ? HospitalResult.Success(a.ID) : r;
				}
				if (!await ClaimAnswerAsync(_db, ctx.CompanyId, a.ID, kind, note, employeeId, nowUtc, ct)) return HospitalResult.Fail(HospitalEwsRules.AlreadyAnswered);
				return HospitalResult.Success(a.ID);
			}
			catch (Exception e) when (Missing(e)) { return HospitalResult.Fail(NoTable); }
		}

		/// The alerts, newest first: open (unanswered), answered, or all; a name search; restricted files masked.
		public async Task<(IReadOnlyList<HospitalEwsAlertRow> Rows, int Total, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? status, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var query = from a in Alerts(ctx).AsNoTracking()
							join p in _db.HospitalPatients.AsNoTracking() on a.PatientId equals p.ID
							where p.CompanyId == ctx.CompanyId
							select new { a, p.Name, p.NameEn, p.Mrn };
				if (status == "open") query = query.Where(x => x.a.AnsweredAt == null);
				else if (status == "answered") query = query.Where(x => x.a.AnsweredAt != null);
				if (!string.IsNullOrWhiteSpace(q))
				{
					var t = q.Trim();
					query = query.Where(x => x.Mrn.Contains(t) || (!mask.Hidden.Contains(x.a.PatientId) && (x.Name.Contains(t) || x.NameEn.Contains(t))));
				}
				int total = await query.CountAsync(ct);
				var list = await query.OrderBy(x => x.a.AnsweredAt != null).ThenByDescending(x => x.a.RaisedAt).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
				var eids = list.SelectMany(x => new[] { x.a.AnsweredByEmployeeId, x.a.EscalatedToEmployeeId, x.a.OnCallEmployeeId }).OfType<int>().Distinct().ToList();
				var people = eids.Count == 0 ? new Dictionary<int, string>() : await _db.Employee.AsNoTracking().Where(e => eids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
					.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
				string? Who(int? id) => id is int i && people.TryGetValue(i, out var n) ? n : null;
				return (list.Select(x => new HospitalEwsAlertRow(x.a, mask.Name(x.a.PatientId, x.Name), mask.NameEn(x.a.PatientId, x.NameEn), x.Mrn,
					Who(x.a.AnsweredByEmployeeId), Who(x.a.EscalatedToEmployeeId), Who(x.a.OnCallEmployeeId))).ToList(), total, true);
			}
			catch (Exception e) when (Missing(e)) { return (Array.Empty<HospitalEwsAlertRow>(), 0, false); }
		}

		/// The settings card: the row (or the defaults, both off) and whether the slice is installed.
		public async Task<(HospitalEwsSettings Settings, bool Ready)> SettingsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return (await _db.Set<HospitalEwsSettings>().AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct) ?? new HospitalEwsSettings { CompanyId = ctx.CompanyId }, true); }
			catch (Exception e) when (Missing(e)) { return (new HospitalEwsSettings { CompanyId = ctx.CompanyId }, false); }
		}

		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, HospitalEwsSettingsInput? input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (input == null) return HospitalResult.Fail("not_found");
			if (HospitalEwsRules.Validate(input) is { Count: > 0 } bad) return HospitalResult.Fail(bad[0].Error);
			try
			{
				var row = await _db.Set<HospitalEwsSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
				if (row == null) _db.Add(row = new HospitalEwsSettings { CompanyId = ctx.CompanyId });
				row.TrackResponse = input.TrackResponse; row.TrendOn = input.TrendOn;
				row.TrendRise = input.TrendRise!.Value; row.TrendHours = input.TrendHours!.Value;
				row.MinutesHigh = input.MinutesHigh!.Value; row.MinutesMedium = input.MinutesMedium!.Value; row.MinutesLow = input.MinutesLow!.Value;
				row.MinutesTrend = input.MinutesTrend!.Value; row.OnCallAfterMinutes = input.OnCallAfterMinutes!.Value;
				row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Exception e) when (Missing(e)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoTable); }
		}

		/// sg33 — the escalation fallback, shared with the device alarms: whose on-call doctor takes a patient with no
		/// attending doctor. Ready = the slice is installed.
		public async Task<(int? DepartmentId, bool Ready)> EscalationAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return (await _db.Set<HospitalEscalationSettings>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.NoAttendingDepartmentId).FirstOrDefaultAsync(ct), true); }
			catch (Exception e) when (Missing(e)) { return (null, false); }
		}

		/// Managers only. No department = nobody (the screens then show such an alarm or alert in red).
		public async Task<HospitalResult> SaveEscalationAsync(BusinessContext ctx, int? departmentId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (departmentId is int d && !await _db.HospitalDepartments.AsNoTracking().AnyAsync(x => x.CompanyId == ctx.CompanyId && x.ID == d && x.IsActive, ct))
				return HospitalResult.Fail(HospitalEwsRules.BadDepartment);
			try
			{
				var row = await _db.Set<HospitalEscalationSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
				if (row == null) _db.Add(row = new HospitalEscalationSettings { CompanyId = ctx.CompanyId });
				row.NoAttendingDepartmentId = departmentId; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				HospitalEscalationBackoff.Shared.Changed();
				return HospitalResult.Success();
			}
			catch (Exception e) when (Missing(e)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoEscalationTable); }
		}

		public const string BackoffKind = "ews";

		public const string NoEscalationTable = "The escalation fallback table is not created yet (hospital_escalation_fallback.sql).";

		/// Sends the unanswered alerts up the line; the count of people told. Runs from the background loop
		/// (HospitalDeviceAlarmEscalatorService) and when the alerts screen is read.
		public async Task<int> MaintainAsync(BusinessContext ctx, DateTime nowUtc, DateTime wardTime, CancellationToken ct = default)
		{
			var s = await SettingsRowAsync(_db, ctx.CompanyId, ct);
			if (s?.TrackResponse != true) return 0;
			int told = 0;
			List<HospitalEwsAlert> due;
			try
			{
				var aside = HospitalEscalationBackoff.Shared.SetAside(BackoffKind, ctx.CompanyId, nowUtc);   // sg33: no starving
				due = await Alerts(ctx).AsNoTracking().Where(a => a.AnsweredAt == null && (a.EscalatedAt == null || a.OnCallAt == null) && a.ResponseDueAt <= nowUtc && !aside.Contains(a.ID))
					.OrderBy(a => a.ResponseDueAt).ThenBy(a => a.ID).Take(50).ToListAsync(ct);
			}
			catch (Exception e) when (Missing(e)) { return 0; }
			foreach (var a in due)
			{
				var steps = HospitalEwsRules.Due(a, nowUtc, s.OnCallAfterMinutes);
				if (steps.Count == 0) continue;
				var adm = await _db.HospitalAdmissions.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.ID == a.AdmissionId).Select(x => new { x.AttendingEmployeeId, x.DischargedAt }).FirstOrDefaultAsync(ct);
				var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.ID == a.PatientId).Select(x => new { x.Name, x.NameEn, x.Mrn }).FirstOrDefaultAsync(ct);
				if (adm == null || p == null || adm.DischargedAt != null) continue;
				int minutes = (int)Math.Floor((nowUtc - a.RaisedAt).TotalMinutes);
				async Task Tell(int to, string level)
				{
					told++;
					string what = a.Kind == HospitalEwsAlertKind.Trend ? $"{a.Scale} {a.FromScore}→{a.ToScore}" : $"{a.Scale} {a.ToScore}";
					await _notify.NotifyAsync(to,
						"إنذار مبكر لم يُجَب عنه: " + p.Name, "Early warning not answered: " + DisplayName.Of(p.NameEn ?? "", p.Name),
						$"{p.Mrn} · {what} · منذ {minutes} دقيقة", $"{p.Mrn} · {what} · {minutes} min",
						NotificationType, a.ID, "/Hospital/Wards/EarlyWarning?status=open", ctx.CompanyId, null,
						priority: "Critical", category: "hospital", dedupKey: $"hosp-ews:{a.ID}:{level}", icon: "ki-heart-circle");
				}
				// sg33: the shared plan; with no attending doctor it goes straight to the (fallback) on-call doctor, and with
				// nobody at all it claims nothing - the list shows it in red and the next pass tries again
				bool attDue = steps.Contains(HospitalEwsRules.Attending), ocDue = steps.Contains(HospitalEwsRules.OnCall);
				int? onCall = ocDue || adm.AttendingEmployeeId == null ? await HospitalEscalationChain.OnCallAsync(_db, ctx.CompanyId, adm.AttendingEmployeeId, wardTime, ct) : null;
				var plan = HospitalEscalationChain.Plan(attDue, ocDue, adm.AttendingEmployeeId, onCall);
				if (HospitalEscalationChain.Waits(plan, ocDue)) HospitalEscalationBackoff.Shared.Waiting(BackoffKind, ctx.CompanyId, a.ID, nowUtc);
				else HospitalEscalationBackoff.Shared.Done(BackoffKind, ctx.CompanyId, a.ID);
				if (plan.TellAttending is int doc
					&& await Alerts(ctx).Where(x => x.ID == a.ID && x.EscalatedAt == null && x.AnsweredAt == null)
						.ExecuteUpdateAsync(u => u.SetProperty(x => x.EscalatedAt, nowUtc).SetProperty(x => x.EscalatedToEmployeeId, doc), ct) == 1)
					await Tell(doc, HospitalEwsRules.Attending);
				// the on-call claim also closes the attending step when it was skipped (no attending: EscalatedTo stays empty)
				if (plan.TellOnCall is int oc
					&& await Alerts(ctx).Where(x => x.ID == a.ID && x.OnCallAt == null && x.AnsweredAt == null)
						.ExecuteUpdateAsync(u => u.SetProperty(x => x.OnCallAt, nowUtc).SetProperty(x => x.OnCallEmployeeId, oc)
							.SetProperty(x => x.EscalatedAt, x => x.EscalatedAt ?? nowUtc), ct) == 1)
					await Tell(oc, HospitalEwsRules.OnCall);
			}
			return told;
		}
	}

	/// sg32 — the chain an unanswered alarm or alert climbs, shared by the device alarms (SQL-142) and the early-warning
	/// response: after the attending doctor, the on-call doctor of that doctor's department (H68) — the first shift on
	/// call now whose doctor is active and has an employee to tell.
	///
	/// sg33: a patient with no attending doctor no longer reaches nobody. The chain goes straight to the on-call doctor
	/// of the company's fallback department (HospitalEscalationSettings) at the attending step's time; with no one at
	/// all it tells nobody and claims nothing, so the screens show it in red and the next pass tries again (a shift may
	/// have started).
	public sealed record HospitalEscalationPlan(int? TellAttending, int? TellOnCall, bool Nobody);

	/// sg33 — keeps the sweeps from starving. A row whose due step found no one to tell (no attending and no on-call
	/// doctor, or an on-call step with nobody on the rota) stays open, so each sweep would pick it again and, past 50
	/// such rows, newer ones would wait. Such a row is set aside until something changes - an attending is named, the
	/// fallback department or the rota is saved (Changed) - or RetryMinutes pass (a shift may simply have started).
	/// In memory: one app instance; a restart just retries everything once.
	public sealed class HospitalEscalationBackoff
	{
		public const int RetryMinutes = 10;
		public static readonly HospitalEscalationBackoff Shared = new();
		private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Kind, int CompanyId, int Id), (DateTime At, long Epoch)> _waiting = new();
		private long _epoch;

		/// An attending, the fallback department or the rota changed: every set-aside row is tried again.
		public void Changed() => Interlocked.Increment(ref _epoch);
		public void Waiting(string kind, int companyId, int id, DateTime nowUtc) => _waiting[(kind, companyId, id)] = (nowUtc, Interlocked.Read(ref _epoch));
		public void Done(string kind, int companyId, int id) => _waiting.TryRemove((kind, companyId, id), out _);

		/// The rows of this kind and company the next sweep leaves out.
		public List<int> SetAside(string kind, int companyId, DateTime nowUtc)
		{
			long epoch = Interlocked.Read(ref _epoch);
			var list = new List<int>();
			foreach (var (k, v) in _waiting)
			{
				if (k.Kind != kind || k.CompanyId != companyId) continue;
				if (v.Epoch != epoch || nowUtc - v.At >= TimeSpan.FromMinutes(RetryMinutes)) _waiting.TryRemove(k, out _);
				else list.Add(k.Id);
			}
			return list;
		}
	}

	public static class HospitalEscalationChain
	{
		/// Who is told now. With an attending doctor: the attending at their step, the on-call doctor at theirs. Without
		/// one: the on-call doctor as soon as either step is due; nobody (red) when there is no on-call doctor either.
		public static HospitalEscalationPlan Plan(bool attendingDue, bool onCallDue, int? attending, int? onCall)
		{
			if (!attendingDue && !onCallDue) return new(null, null, false);
			if (attending is int a) return new(attendingDue ? a : null, onCallDue ? onCall : null, false);
			return onCall is int oc ? new(null, oc, false) : new(null, null, true);
		}

		/// A due step found no one: nobody at all, or an on-call step with no one on the rota (the attending was told).
		public static bool Waits(HospitalEscalationPlan plan, bool onCallDue) => plan.Nobody || (onCallDue && plan.TellOnCall == null);

		/// The department a patient with no attending doctor is sent to; null when none is set or the slice is not
		/// installed.
		public static async Task<int?> FallbackDepartmentAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			try { return await db.Set<HospitalEscalationSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => s.NoAttendingDepartmentId).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { return null; }
		}

		/// The on-call doctor for this patient now: of the attending doctor's department, or, with no attending doctor
		/// (or one with no department), of the company's fallback department.
		public static async Task<int?> OnCallAsync(CrossDbContext db, int companyId, int? attendingEmployeeId, DateTime wardTime, CancellationToken ct)
		{
			int? dept = attendingEmployeeId is int att
				? await db.HospitalPractitioners.AsNoTracking().Where(x => x.CompanyId == companyId && x.EmployeeId == att && x.DepartmentId != null).Select(x => x.DepartmentId).FirstOrDefaultAsync(ct)
				: null;
			dept ??= await FallbackDepartmentAsync(db, companyId, ct);
			if (dept is not int d) return null;
			foreach (var shift in await HospitalOnCallService.OnCallAtAsync(db, companyId, d, wardTime, ct))
			{
				var emp = await db.HospitalPractitioners.AsNoTracking().Where(x => x.CompanyId == companyId && x.ID == shift.PractitionerId && x.IsActive && x.EmployeeId != null).Select(x => x.EmployeeId).FirstOrDefaultAsync(ct);
				if (emp is int oc) return oc;
			}
			return null;
		}
	}
}
