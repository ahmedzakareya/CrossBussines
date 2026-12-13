using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// DURATION STATISTICS AND CAPACITY — docs/CrossBuy_Tasks_Hub_Design.md sections 5 and 5b.
	//
	// Deterministic arithmetic, no model. The AI tab receives these RAW numbers and phrases them
	// (PageSay owns Arabic durations); nothing here formats a sentence.
	//
	// ONE BASIS ON BOTH SIDES (ExcludingHold, 2026-12-13): a finished task counts CompletedAt − (StartedAt ??
	// CreatedAt), an open task now − (StartedAt ?? CreatedAt), and BOTH subtract the time the task spent ON HOLD
	// (TaskHoldTime: Task.HoldApproved → Task.HoldResumed, from BusinessEvents). An approved hold stops the
	// clock, so it must not make a person look slow nor a baseline look long. Before this the basis was
	// WallClock, with holds inside both sides; the two sides switched together, never one alone.
	// ==========================================================================================

	public static class TaskBaselines
	{
		public const string Assignee = "Assignee";
		public const string Team = "Team";
		public const string Company = "Company";
		public const string ManualTarget = "ManualTarget";
		public const string None = "None";
	}

	public static class TaskBaselineReasons
	{
		public const string NoTaskType = "NoTaskType";                 // SampleSize always 0
		public const string TypeNeverCompleted = "TypeNeverCompleted"; // SampleSize always 0
		public const string TooFewSamples = "TooFewSamples";           // SampleSize 1..9
	}

	/// What a task of this type usually takes. All minutes are whole minutes.
	public sealed record TaskDurationBaseline
	{
		public string DurationBasis { get; init; } = TaskHoldTime.Basis;
		/// Null when Baseline is None. For ManualTarget all three equal the manager's target.
		public int? MedianMinutes { get; init; }
		public int? P75Minutes { get; init; }
		public int? P90Minutes { get; init; }
		/// Assignee/Team/Company: the n used (>= 10). ManualTarget: 0. None: see Reason.
		public int SampleSize { get; init; }
		public string Baseline { get; init; } = TaskBaselines.None;
		/// Null unless Baseline is None.
		public string? Reason { get; init; }
	}

	/// One OPEN task measured against its baseline.
	public sealed record TaskOverrun
	{
		public int TaskId { get; init; }
		public required TaskDurationBaseline Baseline { get; init; }
		public int ElapsedMinutes { get; init; }
		/// THE TRIGGER: true only when P90 exists and Elapsed > P90.
		public bool IsOverrun { get; init; }
		/// THE DESCRIPTION: Elapsed ÷ Median, 2 decimals. Null when there is no median. It decides nothing.
		public decimal? OverrunRatio { get; init; }
		/// A separate fact: the due DATE has passed. Never merged with IsOverrun.
		public bool IsOverdue { get; init; }
	}

	public interface ITaskDurationStats
	{
		Task<TaskDurationBaseline> BaselineAsync(int companyId, string? taskTypeCode, int? assigneeEmployeeId, int? teamId, CancellationToken ct = default);
		/// Open tasks only; Done or unknown ids (or another company's) are simply absent. At most 500 ids.
		Task<IReadOnlyDictionary<int, TaskOverrun>> ForOpenTasksAsync(int companyId, IReadOnlyCollection<int> taskIds, CancellationToken ct = default);
	}

	public sealed class TaskDurationStats : ITaskDurationStats
	{
		public const int WindowDays = 180;
		public const int MinSample = 10;
		public const int MaxIds = 500;
		// The most recent finished tasks of one type that are read. Enough for stable percentiles,
		// bounded so a very busy type cannot turn one question into a table scan into memory.
		private const int MaxSampleRows = 5000;

		private readonly CrossDbContext _db;
		private readonly Func<DateTime> _now;

		public TaskDurationStats(CrossDbContext db) : this(db, () => DateTime.UtcNow) { }
		public TaskDurationStats(CrossDbContext db, Func<DateTime> utcNow) { _db = db; _now = utcNow; }

		private sealed record Sample(int Minutes, int Assignee, int? Team, bool HandedOver);

		public async Task<TaskDurationBaseline> BaselineAsync(int companyId, string? taskTypeCode, int? assigneeEmployeeId, int? teamId, CancellationToken ct = default)
		{
			if (companyId <= 0 || string.IsNullOrWhiteSpace(taskTypeCode))
				return new TaskDurationBaseline { Reason = TaskBaselineReasons.NoTaskType };
			var samples = await SamplesAsync(companyId, taskTypeCode, ct);
			var target = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Code == taskTypeCode && t.IsActive)
				.Select(t => t.ManualTargetMinutes).FirstOrDefaultAsync(ct);
			return Pick(samples, target, assigneeEmployeeId, teamId);
		}

		public async Task<IReadOnlyDictionary<int, TaskOverrun>> ForOpenTasksAsync(int companyId, IReadOnlyCollection<int> taskIds, CancellationToken ct = default)
		{
			var result = new Dictionary<int, TaskOverrun>();
			if (companyId <= 0 || taskIds.Count == 0) return result;
			var ids = taskIds.Distinct().Take(MaxIds).ToList();
			var open = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && ids.Contains(t.ID) && t.Status != TaskStatuses.Done)
				.Select(t => new { t.ID, t.TaskTypeCode, t.AssigneeEmployeeId, t.AssigneeTeamId, Start = t.StartedAt ?? t.CreatedAt, t.DueDate, t.HoldApprovedAtUtc })
				.ToListAsync(ct);
			if (open.Count == 0) return result;
			var now = _now();
			var held = await TaskHoldTime.MinutesAsync(_db, companyId, open.Select(o => (o.ID, o.Start, now, o.HoldApprovedAtUtc)).ToList(), ct);

			var types = open.Where(o => !string.IsNullOrWhiteSpace(o.TaskTypeCode)).Select(o => o.TaskTypeCode!).Distinct().ToList();
			var targets = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.IsActive && types.Contains(t.Code))
				.Select(t => new { t.Code, t.ManualTargetMinutes }).ToListAsync(ct);
			var samplesByType = new Dictionary<string, List<Sample>>(StringComparer.Ordinal);
			foreach (var ty in types) samplesByType[ty] = await SamplesAsync(companyId, ty, ct);

			var cache = new Dictionary<(string?, int, int?), TaskDurationBaseline>();
			foreach (var o in open)
			{
				var key = (o.TaskTypeCode, o.AssigneeEmployeeId, o.AssigneeTeamId);
				if (!cache.TryGetValue(key, out var b))
				{
					b = string.IsNullOrWhiteSpace(o.TaskTypeCode)
						? new TaskDurationBaseline { Reason = TaskBaselineReasons.NoTaskType }
						: Pick(samplesByType[o.TaskTypeCode!], targets.FirstOrDefault(t => t.Code == o.TaskTypeCode)?.ManualTargetMinutes,
							o.AssigneeEmployeeId > 0 ? o.AssigneeEmployeeId : null, o.AssigneeTeamId);
					cache[key] = b;
				}
				int elapsed = Math.Max(0, Minutes(o.Start, now) - held.GetValueOrDefault(o.ID));
				result[o.ID] = new TaskOverrun
				{
					TaskId = o.ID,
					Baseline = b,
					ElapsedMinutes = elapsed,
					IsOverrun = b.P90Minutes is int p90 && elapsed > p90,
					OverrunRatio = b.MedianMinutes is int med && med > 0 ? Math.Round((decimal)elapsed / med, 2) : null,
					IsOverdue = o.DueDate is DateTime due && due < now,
				};
			}
			return result;
		}

		private async Task<List<Sample>> SamplesAsync(int companyId, string taskTypeCode, CancellationToken ct)
		{
			var since = _now().AddDays(-WindowDays);
			var rows = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.TaskTypeCode == taskTypeCode && t.Status == TaskStatuses.Done
					&& t.CompletedAt != null && t.CompletedAt >= since)
				.OrderByDescending(t => t.CompletedAt)
				.Take(MaxSampleRows)
				.Select(t => new
				{
					t.ID, t.HoldApprovedAtUtc,
					Start = t.StartedAt ?? t.CreatedAt, End = t.CompletedAt!.Value, t.AssigneeEmployeeId, t.AssigneeTeamId,
					HandedOver = _db.TaskHandovers.Any(h => h.TaskId == t.ID && h.CompanyId == companyId && h.Status == TaskHandoverStatuses.Accepted),
				})
				.ToListAsync(ct);
			// Section 4b: a task that was handed over is left out of the per-ASSIGNEE sample (no one person did
			// all of it); it stays in the Team and Company samples (the work as a whole did take that long).
			var held = await TaskHoldTime.MinutesAsync(_db, companyId, rows.Select(r => (r.ID, r.Start, r.End, r.HoldApprovedAtUtc)).ToList(), ct);
			return rows.Select(r => new Sample(Math.Max(0, Minutes(r.Start, r.End) - held.GetValueOrDefault(r.ID)), r.AssigneeEmployeeId, r.AssigneeTeamId, r.HandedOver)).ToList();
		}

		private static TaskDurationBaseline Pick(List<Sample> all, int? manualTarget, int? assignee, int? team)
		{
			if (assignee is int a && a > 0)
			{
				var mine = all.Where(s => s.Assignee == a && !s.HandedOver).Select(s => s.Minutes).ToList();
				if (mine.Count >= MinSample) return From(mine, TaskBaselines.Assignee);
			}
			if (team is int tm && tm > 0)
			{
				var ours = all.Where(s => s.Team == tm).Select(s => s.Minutes).ToList();
				if (ours.Count >= MinSample) return From(ours, TaskBaselines.Team);
			}
			if (all.Count >= MinSample) return From(all.Select(s => s.Minutes).ToList(), TaskBaselines.Company);
			if (manualTarget is int target && target > 0)
				return new TaskDurationBaseline { Baseline = TaskBaselines.ManualTarget, MedianMinutes = target, P75Minutes = target, P90Minutes = target, SampleSize = 0 };
			return all.Count == 0
				? new TaskDurationBaseline { Reason = TaskBaselineReasons.TypeNeverCompleted, SampleSize = 0 }
				: new TaskDurationBaseline { Reason = TaskBaselineReasons.TooFewSamples, SampleSize = all.Count };
		}

		private static TaskDurationBaseline From(List<int> minutes, string baseline)
		{
			minutes.Sort();
			return new TaskDurationBaseline
			{
				Baseline = baseline,
				SampleSize = minutes.Count,
				MedianMinutes = NearestRank(minutes, 0.50),
				P75Minutes = NearestRank(minutes, 0.75),
				P90Minutes = NearestRank(minutes, 0.90),
			};
		}

		/// Nearest-rank percentile on a sorted list: deterministic, always an observed value.
		internal static int NearestRank(List<int> sorted, double q) =>
			sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];

		private static int Minutes(DateTime start, DateTime end) => Math.Max(0, (int)Math.Floor((end - start).TotalMinutes));
	}

	// ---- Hold time ---------------------------------------------------------------------------------
	// How long each task was ON HOLD inside [start, end]. The record is BusinessEvents: Task.HoldApproved opens
	// an interval (a direct manager hold records the same type), Task.HoldResumed closes it. A task completed
	// while held has no resume: its interval runs to the end. A task with no hold event but a stamped
	// HoldApprovedAtUtc (a hold older than the events) counts from that stamp. Read-only.
	public static class TaskHoldTime
	{
		public const string Basis = "ExcludingHold";
		private const int MaxEvents = 20000;

		public static async Task<Dictionary<int, int>> MinutesAsync(CrossDbContext db, int companyId,
			IReadOnlyCollection<(int Id, DateTime Start, DateTime End, DateTime? OnHoldSince)> tasks, CancellationToken ct)
		{
			var result = new Dictionary<int, int>();
			if (companyId <= 0 || tasks.Count == 0) return result;
			DateTime from = tasks.Min(t => t.Start);
			var ids = tasks.Select(t => t.Id).ToHashSet();
			var evs = await db.BusinessEvents.AsNoTracking()
				.Where(e => e.CompanyID == companyId && e.EntityType == CrossBuy.BL.TasksCalendar.TaskCalendarEntityCodes.Task
					&& (e.EventType == CrossBuy.BL.Platform.TaskEvents.HoldApproved || e.EventType == CrossBuy.BL.Platform.TaskEvents.HoldResumed)
					&& e.CreatedAt >= from)
				.OrderBy(e => e.CreatedAt).ThenBy(e => e.EventId)
				.Take(MaxEvents)
				.Select(e => new { e.EntityId, e.EventType, e.CreatedAt })
				.ToListAsync(ct);
			var byTask = evs.Where(e => ids.Contains(e.EntityId)).GroupBy(e => e.EntityId)
				.ToDictionary(g => g.Key, g => (IReadOnlyList<(DateTime, bool)>)g.Select(e => (e.CreatedAt, e.EventType == CrossBuy.BL.Platform.TaskEvents.HoldApproved)).ToList());
			foreach (var t in tasks)
			{
				byTask.TryGetValue(t.Id, out var list);
				int m = Within(list, t.Start, t.End, t.OnHoldSince);
				if (m > 0) result[t.Id] = m;
			}
			return result;
		}

		/// Pure: whole minutes on hold inside [start, end].
		public static int Within(IReadOnlyList<(DateTime At, bool Approved)>? events, DateTime start, DateTime end, DateTime? onHoldSince)
		{
			double total = 0; DateTime? open = null;
			foreach (var (at, approved) in events ?? Array.Empty<(DateTime, bool)>())
			{
				if (approved) open ??= at;
				else if (open is DateTime o) { total += Overlap(o, at, start, end); open = null; }
			}
			if (open is DateTime still) total += Overlap(still, end, start, end);
			else if ((events == null || events.Count == 0) && onHoldSince is DateTime h) total += Overlap(h, end, start, end);
			return (int)Math.Floor(total);
		}

		private static double Overlap(DateTime a, DateTime b, DateTime start, DateTime end)
		{
			var lo = a > start ? a : start; var hi = b < end ? b : end;
			return hi > lo ? (hi - lo).TotalMinutes : 0;
		}
	}

	// ---- 5b. Capacity ---------------------------------------------------------------------------

	public sealed record TaskCapacity
	{
		public int EmployeeId { get; init; }
		public int OpenTasks { get; init; }
		public int OverdueTasks { get; init; }
		public int EstimatedTasks { get; init; }
		/// Counted, never guessed. When > 0, LoadDays is a FLOOR, not the whole load.
		public int UnestimatedTasks { get; init; }
		/// Σ max(0, Median − Elapsed) over the estimated tasks.
		public int RemainingMinutes { get; init; }
		public int OverrunTasks { get; init; }
		/// The person's working minutes per day: the average of their PUBLISHED roster shifts (end − start −
		/// break) over the next 14 days when they have any; otherwise the 480 default. See CapacitySource.
		public int DailyCapacityMinutes { get; init; }
		/// "Roster" (from the person's own published shifts) or "Default" (480 assumed: no roster found).
		/// Data, not a constant: Ramadan hours, part-timers and reduced hours arrive through the roster.
		public string CapacitySource { get; init; } = TaskCapacityService.SourceDefault;
		public decimal LoadDays { get; init; }
		public bool Online { get; init; }
	}

	public interface ITaskCapacityService
	{
		/// Capacity of ACTIVE employees of the company. Unknown or other-company ids are absent. At most 200 ids.
		Task<IReadOnlyDictionary<int, TaskCapacity>> CapacityAsync(int companyId, IReadOnlyCollection<int> employeeIds, CancellationToken ct = default);
	}

	public sealed class TaskCapacityService : ITaskCapacityService
	{
		public const int DefaultDailyCapacityMinutes = 480;
		public const string SourceRoster = "Roster", SourceDefault = "Default";
		public const int RosterLookaheadDays = 14;
		public const int MaxIds = 200;
		private readonly CrossDbContext _db;
		private readonly ITaskDurationStats _stats;
		private readonly Func<int, bool> _isOnline;

		public TaskCapacityService(CrossDbContext db, ITaskDurationStats stats) : this(db, stats, CrossBuy.Hubs.ChatHub.IsOnline) { }
		public TaskCapacityService(CrossDbContext db, ITaskDurationStats stats, Func<int, bool> isOnline) { _db = db; _stats = stats; _isOnline = isOnline; }

		public async Task<IReadOnlyDictionary<int, TaskCapacity>> CapacityAsync(int companyId, IReadOnlyCollection<int> employeeIds, CancellationToken ct = default)
		{
			var result = new Dictionary<int, TaskCapacity>();
			if (companyId <= 0 || employeeIds.Count == 0) return result;
			var ids = employeeIds.Where(i => i > 0).Distinct().Take(MaxIds).ToList();
			var people = await _db.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == companyId && e.IsActive && ids.Contains(e.ID)).Select(e => e.ID).ToListAsync(ct);
			if (people.Count == 0) return result;

			var open = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && people.Contains(t.AssigneeEmployeeId))
				.Select(t => new { t.ID, t.AssigneeEmployeeId })
				.ToListAsync(ct);
			// Measured in pages of the stats bound, so a person with a very long list is still fully counted.
			var measured = new Dictionary<int, TaskOverrun>();
			foreach (var chunk in open.Select(o => o.ID).Chunk(TaskDurationStats.MaxIds))
				foreach (var kv in await _stats.ForOpenTasksAsync(companyId, chunk, ct)) measured[kv.Key] = kv.Value;

			// Daily capacity from the HR roster: published periods, planned (not cancelled) assignments, the
			// next 14 days. Minutes per scheduled day = PlannedEnd − PlannedStart − the shift's break.
			// The average divides by the days that HAVE a shift, never by all 14: a five-day week is 8 hours a
			// day, not 5.7. So LoadDays counts WORKING days and must be said as «يوم عمل», never bare «يوم».
			// KNOWN, NOT A BUG: capacity looks FORWARD (the next 14 days) while the duration baseline looks BACK
			// (180 days). When a roster changes (Ramadan starts, someone moves to part-time) the two describe
			// different working days for a while. Accepted: both are true statements about their own window.
			var today = DateTime.UtcNow.Date;
			var until = today.AddDays(RosterLookaheadDays);
			var shifts = await _db.RosterAssignments.AsNoTracking()
				.Where(a => a.CompanyID == companyId && people.Contains(a.EmployeeID) && a.Status == CrossBuy.Models.Context.Hr.RosterAssignmentStatus.Planned
					&& a.WorkDate >= today && a.WorkDate < until
					&& _db.RosterPeriods.Any(p => p.ID == a.PeriodID && p.CompanyID == companyId && p.Status == CrossBuy.Models.Context.Hr.RosterPeriodStatus.Published))
				.Join(_db.WorkShifts.AsNoTracking(), a => a.ShiftID, w => w.ID, (a, w) => new { a.EmployeeID, a.WorkDate, a.PlannedStart, a.PlannedEnd, w.BreakMinutes })
				.ToListAsync(ct);
			var daily = shifts.GroupBy(x => x.EmployeeID).ToDictionary(g => g.Key, g =>
			{
				var perDay = g.GroupBy(x => x.WorkDate.Date)
					.Select(d => d.Sum(x => Math.Max(0, (int)(x.PlannedEnd - x.PlannedStart).TotalMinutes - Math.Max(0, x.BreakMinutes)))).ToList();
				return perDay.Count == 0 ? 0 : (int)Math.Round(perDay.Average());
			});

			foreach (var id in people)
			{
				bool rostered = daily.TryGetValue(id, out var perDayMinutes) && perDayMinutes > 0;
				int capacity = rostered ? perDayMinutes : DefaultDailyCapacityMinutes;
				var mine = open.Where(o => o.AssigneeEmployeeId == id).Select(o => measured.TryGetValue(o.ID, out var m) ? m : null).Where(m => m != null).Select(m => m!).ToList();
				var estimated = mine.Where(m => m.Baseline.MedianMinutes != null).ToList();
				int remaining = estimated.Sum(m => Math.Max(0, m.Baseline.MedianMinutes!.Value - m.ElapsedMinutes));
				result[id] = new TaskCapacity
				{
					EmployeeId = id,
					OpenTasks = mine.Count,
					OverdueTasks = mine.Count(m => m.IsOverdue),
					EstimatedTasks = estimated.Count,
					UnestimatedTasks = mine.Count - estimated.Count,
					RemainingMinutes = remaining,
					OverrunTasks = mine.Count(m => m.IsOverrun),
					DailyCapacityMinutes = capacity,
					CapacitySource = rostered ? SourceRoster : SourceDefault,
					LoadDays = Math.Round((decimal)remaining / capacity, 2),
					Online = _isOnline(id),
				};
			}
			return result;
		}
	}
}
