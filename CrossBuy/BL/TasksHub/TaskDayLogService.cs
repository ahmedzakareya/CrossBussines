using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// MY DAILY LOG  (Tasks hub §10.16, owner 2026-12-13: «انا كمستخدم لو محتاج اشوف ال time sheet ال تم خلال اليوم ال هو
	// اصلا اتوماتيك المفروض اقدر»)
	//
	// WHY. The hours report reads TimesheetEntries only (timer + manual). The work the system records BY ITSELF — tasks
	// raised as already done from the operation (Origin WorkDone, with the source's start and end) and tasks a person
	// started and finished — had no daily view anywhere. One day, one person, everything:
	//
	//   * AUTO: tasks the person completed that day (assignee = them, CompletedAt inside the day), each with its minutes
	//     on ONE stated basis:
	//       Measured — it has a StartedAt: the part of [StartedAt, CompletedAt] inside the day, less the hold time
	//                  (TaskHoldTime, the same basis productivity uses);
	//       Standard — no StartedAt (most work the operation records as done: the source carries only the moment it was
	//                  done), and the type has a manager's target (TaskTypes.ManualTargetMinutes): that target, shown as
	//                  an ESTIMATE and totalled apart from measured time;
	//       None     — neither: listed with its time of completion and no minutes. CreatedAt is when the task was raised,
	//                  not when work began; counting from it would invent hours.
	//   * TIMER / MANUAL: the person's TimesheetEntries for the day (a timer by its start in the company's zone, a manual
	//     line by its WorkDate). A timer still running counts up to now.
	//   * NO DOUBLE COUNT: a task that has timer or manual time that day counts that time; its automatic duration is shown
	//     but not added (Counted = false).
	//
	// The day is the company's working-time zone (TaskWorkCalendarSettings.TimeZoneId; Arab Standard Time by default).
	// Read only. Who may read whose day is the controller's question (own day; Tasks.Manage any employee).
	// =============================================================================================
	public static class DayLogKinds
	{
		public const string Auto = "Auto", Timer = "Timer", Manual = "Manual";
	}

	public static class DayLogBases
	{
		public const string Measured = "Measured", Standard = "Standard", None = "None", Logged = "Logged";
	}

	public sealed record DayLogItem(string Kind, int TaskId, string TitleAr, string TitleEn, string? Origin, string? EntityType,
		DateTime? StartLocal, DateTime? EndLocal, int Minutes, string Basis, bool Counted, bool Running, string? Note);

	/// MeasuredMinutes + LoggedMinutes = TotalMinutes (real time). StandardMinutes is the estimate, never inside TotalMinutes.
	public sealed record DayLog(DateTime Day, int EmployeeId, string ZoneId, IReadOnlyList<DayLogItem> Items,
		int MeasuredMinutes, int LoggedMinutes, int StandardMinutes, int TotalMinutes, int TasksDone)
	{
		public static DayLog Empty(DateTime day, int employeeId) => new(day, employeeId, "", Array.Empty<DayLogItem>(), 0, 0, 0, 0, 0);
	}

	public interface ITaskDayLogService
	{
		Task<DayLog> ForDayAsync(int companyId, int employeeId, DateTime day, CancellationToken ct = default);
	}

	public sealed class TaskDayLogService : ITaskDayLogService
	{
		public const int MaxRows = 2000;   // a day with more finished tasks than this is cut, newest kept
		private readonly CrossDbContext _db;
		private readonly TimeProvider _clock;
		public TaskDayLogService(CrossDbContext db, TimeProvider? clock = null) { _db = db; _clock = clock ?? TimeProvider.System; }

		public async Task<DayLog> ForDayAsync(int companyId, int employeeId, DateTime day, CancellationToken ct = default)
		{
			day = day.Date;
			if (companyId <= 0 || employeeId <= 0) return DayLog.Empty(day, employeeId);
			var setting = await TaskWorkCalendarSettings.ReadAsync(_db, companyId, ct);
			TimeZoneInfo zone;
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(setting.TimeZoneId); } catch { zone = TimeZoneInfo.Utc; }
			DateTime fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day, DateTimeKind.Unspecified), zone);
			DateTime toUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.AddDays(1), DateTimeKind.Unspecified), zone);
			var nowUtc = _clock.GetUtcNow().UtcDateTime;
			DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

			// ---- timer and manual entries of the day ----
			var entries = await _db.TimesheetEntries.AsNoTracking()
				.Where(e => e.CompanyId == companyId && e.EmployeeId == employeeId
					&& ((e.StartedAt != null && e.StartedAt >= fromUtc && e.StartedAt < toUtc)
						|| (e.StartedAt == null && e.WorkDate >= day && e.WorkDate < day.AddDays(1))))
				.OrderBy(e => e.StartedAt ?? e.CreatedAt).Take(MaxRows).ToListAsync(ct);

			// ---- tasks this person completed that day ----
			var done = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.AssigneeEmployeeId == employeeId && t.Status == TaskStatuses.Done
					&& t.CompletedAt != null && t.CompletedAt >= fromUtc && t.CompletedAt < toUtc)
				.OrderByDescending(t => t.CompletedAt).Take(MaxRows)
				.Select(t => new { t.ID, t.Title, t.TitleEn, t.Origin, t.EntityType, t.TaskTypeCode, t.StartedAt, CompletedAt = t.CompletedAt!.Value, t.HoldApprovedAtUtc })
				.ToListAsync(ct);
			var typeCodes = done.Where(d => d.StartedAt == null && d.TaskTypeCode != null).Select(d => d.TaskTypeCode!).Distinct().ToList();
			var targets = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && typeCodes.Contains(t.Code) && t.ManualTargetMinutes != null && t.ManualTargetMinutes > 0)
				.ToDictionaryAsync(t => t.Code, t => t.ManualTargetMinutes!.Value, ct);

			var taskIds = entries.Select(e => e.TaskId).Concat(done.Select(d => d.ID)).Distinct().ToList();
			var titles = await _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == companyId && taskIds.Contains(t.ID))
				.Select(t => new { t.ID, t.Title, t.TitleEn, t.Origin, t.EntityType }).ToDictionaryAsync(t => t.ID, ct);
			var timed = done.Where(d => d.StartedAt != null && d.StartedAt < d.CompletedAt).ToList();
			var held = await TaskHoldTime.MinutesAsync(_db, companyId, timed.Select(d => (d.ID, d.StartedAt!.Value, d.CompletedAt, d.HoldApprovedAtUtc)).ToList(), ct);

			var items = new List<DayLogItem>();
			var loggedTasks = new HashSet<int>();
			int logged = 0;
			foreach (var e in entries)
			{
				bool running = e.Source == DayLogKinds.Timer && e.EndedAt == null;
				int minutes = running && e.StartedAt is DateTime s
					? (int)Math.Max(0, (Math.Min(nowUtc.Ticks, toUtc.Ticks) - s.Ticks) / TimeSpan.TicksPerMinute)
					: (int)Math.Round(e.Hours * 60m, MidpointRounding.AwayFromZero);
				if (minutes <= 0 && !running) continue;
				var t = titles.GetValueOrDefault(e.TaskId);
				items.Add(new DayLogItem(e.Source == DayLogKinds.Timer ? DayLogKinds.Timer : DayLogKinds.Manual, e.TaskId,
					t?.Title ?? "#" + e.TaskId, DisplayName.Or(t?.TitleEn, t?.Title ?? "#" + e.TaskId), t?.Origin, t?.EntityType,
					e.StartedAt is DateTime st ? Local(st) : null, e.EndedAt is DateTime en ? Local(en) : null,
					minutes, DayLogBases.Logged, true, running, e.Description));
				logged += minutes; loggedTasks.Add(e.TaskId);
			}

			int measured = 0, standard = 0;
			foreach (var d in done)
			{
				int minutes = 0;
				string basis = DayLogBases.None;
				if (d.StartedAt is DateTime start && start < d.CompletedAt)
				{
					// the part inside the day, less the hold (never below zero)
					var a = start < fromUtc ? fromUtc : start;
					var b = d.CompletedAt > toUtc ? toUtc : d.CompletedAt;
					int inside = b > a ? (int)((b - a).Ticks / TimeSpan.TicksPerMinute) : 0;
					minutes = Math.Max(0, inside - Math.Min(inside, held.GetValueOrDefault(d.ID)));
					basis = DayLogBases.Measured;
				}
				else if (d.StartedAt == null && d.TaskTypeCode != null && targets.TryGetValue(d.TaskTypeCode, out var target))
				{
					minutes = target; basis = DayLogBases.Standard;
				}
				bool counted = minutes > 0 && !loggedTasks.Contains(d.ID);
				if (counted && basis == DayLogBases.Measured) measured += minutes;
				if (counted && basis == DayLogBases.Standard) standard += minutes;
				items.Add(new DayLogItem(DayLogKinds.Auto, d.ID, d.Title, DisplayName.Or(d.TitleEn, d.Title), d.Origin, d.EntityType,
					d.StartedAt is DateTime s2 ? Local(s2) : null, Local(d.CompletedAt), minutes, basis, counted, false, null));
			}

			// The day in time order: by start, a task with no start by its end.
			var ordered = items.OrderBy(i => i.StartLocal ?? i.EndLocal ?? day).ThenBy(i => i.TaskId).ToList();
			return new DayLog(day, employeeId, zone.Id, ordered, measured, logged, standard, measured + logged, done.Count);
		}
	}
}
