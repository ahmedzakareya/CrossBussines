using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// WORKLOAD GRID (docs/CrossBuy_Tasks_Hub_Design.md §10.18; owner 2026-12-14 «موافق عليهم كلهم رتب وكمل»).
	// Who carries how much, day by day — the view Asana «Workload», monday.com «Workload» and ClickUp «Box» give.
	//
	// ONE ROW PER PERSON, columns: overdue · the next N WORKING days (the §10.14 calendar) · later · no due date.
	// A cell = the person's OPEN tasks due in that column, and the estimated minutes still left on them.
	//
	// NOTHING IS GUESSED, the same rules as capacity (§5b, TaskCapacityService, reused here):
	//   · the estimate of a task is its own duration baseline (median − elapsed, never below 0); a task with no
	//     baseline is COUNTED as «unestimated», never given a made-up number;
	//   · the day's capacity is the person's roster average (or the 480 default, and the screen says which);
	//   · a day column is «over» when the estimated minutes due that day exceed the person's daily capacity.
	// Moving work goes through the bulk path (/Tasks/BulkUpdate, §10.13): the same per-task rights and events.
	// ==========================================================================================

	public static class WorkloadColumns
	{
		public const string Overdue = "Overdue", Day = "Day", Later = "Later", NoDate = "NoDate";
	}

	public sealed record WorkloadCell(string Kind, DateTime? Day, int Tasks, int EstimatedMinutes, int Unestimated, bool Over);

	public sealed record WorkloadRow(TaskTeamPerson Person, TaskCapacity? Capacity, IReadOnlyList<WorkloadCell> Cells);

	public sealed record WorkloadGrid(IReadOnlyList<DateTime> Days, IReadOnlyList<WorkloadRow> Rows, int Total, DateTime Today);

	public sealed record WorkloadTask(int Id, string Title, string? TitleEn, string Priority, string Status, DateTime? DueDate, int? RemainingMinutes);

	public interface ITaskWorkloadService
	{
		Task<WorkloadGrid> GridAsync(int companyId, int? teamId, string? q, int page, int pageSize, CancellationToken ct = default);
		/// The tasks behind one cell (at most MaxCellTasks), for the «move to someone else» dialog.
		Task<List<WorkloadTask>> CellAsync(int companyId, int employeeId, string kind, DateTime? day, CancellationToken ct = default);
	}

	public sealed class TaskWorkloadService : ITaskWorkloadService
	{
		public const int DayColumns = 10, MaxCellTasks = 100, MaxPageSize = 50;
		private readonly CrossDbContext _db;
		private readonly ITaskCapacityService _capacity;
		private readonly ITaskDurationStats _stats;
		private readonly ITaskTeamAdminService _people;
		private readonly Func<DateTime> _utcNow;

		public TaskWorkloadService(CrossDbContext db, ITaskCapacityService capacity, ITaskDurationStats stats, ITaskTeamAdminService people)
			: this(db, capacity, stats, people, () => DateTime.UtcNow) { }

		public TaskWorkloadService(CrossDbContext db, ITaskCapacityService capacity, ITaskDurationStats stats, ITaskTeamAdminService people, Func<DateTime> utcNow)
		{ _db = db; _capacity = capacity; _stats = stats; _people = people; _utcNow = utcNow; }

		/// Today in the company's working-time zone, and the next N working days from it (today included when it is one).
		public static (DateTime Today, List<DateTime> Days) Columns(TaskWorkCalendar cal, DateTime utcNow, string? zoneId, int n = DayColumns)
		{
			TimeZoneInfo zone;
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId ?? "UTC"); } catch { zone = TimeZoneInfo.Utc; }
			var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone).Date;
			var days = new List<DateTime>();
			var d = cal.IsWorkingDay(today) ? today : cal.NextWorkingDay(today);
			while (days.Count < n) { days.Add(d); d = cal.NextWorkingDay(d.AddDays(1)); }
			return (today, days);
		}

		/// Which column a due date falls in. A due date on a weekend or holiday inside the range lands on the next
		/// working day shown, because that is when the work is actually done.
		public static (string Kind, DateTime? Day) Bucket(DateTime? due, DateTime today, IReadOnlyList<DateTime> days)
		{
			if (due is not DateTime dd) return (WorkloadColumns.NoDate, null);
			var d = dd.Date;
			if (d < today) return (WorkloadColumns.Overdue, null);
			foreach (var col in days) if (d <= col) return (WorkloadColumns.Day, col);
			return (WorkloadColumns.Later, null);
		}

		public async Task<WorkloadGrid> GridAsync(int companyId, int? teamId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			var cal = await TaskWorkCalendar.LoadAsync(_db, companyId, ct);
			var setting = await TaskWorkCalendarSettings.ReadAsync(_db, companyId, ct);
			var (today, days) = Columns(cal, _utcNow(), setting.TimeZoneId);
			if (companyId <= 0) return new WorkloadGrid(days, Array.Empty<WorkloadRow>(), 0, today);

			// People: the company's active employees, or one team's members; searched by name.
			IEnumerable<TaskTeamPerson> people = await _people.PeopleAsync(companyId, ct);
			if (teamId is int tid && tid > 0)
			{
				var members = await _db.TaskTeamMembers.AsNoTracking()
					.Where(m => m.CompanyId == companyId && m.TeamId == tid)
					.Select(m => m.EmployeeId).ToListAsync(ct);
				people = people.Where(p => members.Contains(p.Id));
			}
			string term = (q ?? "").Trim();
			if (term.Length > 0) people = people.Where(p => p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase));
			var list = people.ToList();

			// Busiest first: open tasks per person, one grouped query over the candidates.
			var ids = list.Select(p => p.Id).ToList();
			var openCounts = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && ids.Contains(t.AssigneeEmployeeId))
				.GroupBy(t => t.AssigneeEmployeeId).Select(g => new { g.Key, N = g.Count() })
				.ToDictionaryAsync(g => g.Key, g => g.N, ct);
			int total = list.Count;
			pageSize = Math.Clamp(pageSize, 1, MaxPageSize); page = Math.Max(1, page);
			var pagePeople = list.OrderByDescending(p => openCounts.GetValueOrDefault(p.Id)).ThenByDescending(p => p.Online)
				.ThenBy(p => p.Name, StringComparer.CurrentCulture).Skip((page - 1) * pageSize).Take(pageSize).ToList();
			if (pagePeople.Count == 0) return new WorkloadGrid(days, Array.Empty<WorkloadRow>(), total, today);

			var pageIds = pagePeople.Select(p => p.Id).ToList();
			var capacity = await _capacity.CapacityAsync(companyId, pageIds, ct);
			var open = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && pageIds.Contains(t.AssigneeEmployeeId))
				.Select(t => new { t.ID, t.AssigneeEmployeeId, t.DueDate }).ToListAsync(ct);
			var remaining = await RemainingAsync(companyId, open.Select(o => o.ID).ToList(), ct);

			var rows = pagePeople.Select(p =>
			{
				var cap = capacity.GetValueOrDefault(p.Id);
				int daily = cap?.DailyCapacityMinutes ?? TaskCapacityService.DefaultDailyCapacityMinutes;
				var mine = open.Where(o => o.AssigneeEmployeeId == p.Id)
					.Select(o => (Col: Bucket(o.DueDate, today, days), Rem: remaining.TryGetValue(o.ID, out var r) ? r : (int?)null)).ToList();
				WorkloadCell Cell(string kind, DateTime? day)
				{
					var inCell = mine.Where(m => m.Col.Kind == kind && m.Col.Day == day).ToList();
					int est = inCell.Sum(m => m.Rem ?? 0);
					return new WorkloadCell(kind, day, inCell.Count, est, inCell.Count(m => m.Rem == null), kind == WorkloadColumns.Day && est > daily);
				}
				var cells = new List<WorkloadCell> { Cell(WorkloadColumns.Overdue, null) };
				cells.AddRange(days.Select(d => Cell(WorkloadColumns.Day, d)));
				cells.Add(Cell(WorkloadColumns.Later, null));
				cells.Add(Cell(WorkloadColumns.NoDate, null));
				return new WorkloadRow(p, cap, cells);
			}).ToList();
			return new WorkloadGrid(days, rows, total, today);
		}

		public async Task<List<WorkloadTask>> CellAsync(int companyId, int employeeId, string kind, DateTime? day, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return new();
			var cal = await TaskWorkCalendar.LoadAsync(_db, companyId, ct);
			var setting = await TaskWorkCalendarSettings.ReadAsync(_db, companyId, ct);
			var (today, days) = Columns(cal, _utcNow(), setting.TimeZoneId);
			var open = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && t.AssigneeEmployeeId == employeeId)
				.Select(t => new { t.ID, t.Title, t.TitleEn, t.Priority, t.Status, t.DueDate }).ToListAsync(ct);
			var picked = open.Where(t => { var b = Bucket(t.DueDate, today, days); return b.Kind == kind && b.Day == day?.Date; })
				.OrderBy(t => t.DueDate ?? DateTime.MaxValue).ThenBy(t => t.ID).Take(MaxCellTasks).ToList();
			var remaining = await RemainingAsync(companyId, picked.Select(t => t.ID).ToList(), ct);
			return picked.Select(t => new WorkloadTask(t.ID, t.Title, t.TitleEn, t.Priority, t.Status, t.DueDate,
				remaining.TryGetValue(t.ID, out var r) ? r : null)).ToList();
		}

		/// Estimated minutes left per task: median − elapsed (never below 0); absent when the task has no baseline.
		private async Task<Dictionary<int, int>> RemainingAsync(int companyId, List<int> taskIds, CancellationToken ct)
		{
			var result = new Dictionary<int, int>();
			foreach (var chunk in taskIds.Chunk(TaskDurationStats.MaxIds))
				foreach (var kv in await _stats.ForOpenTasksAsync(companyId, chunk, ct))
					if (kv.Value.Baseline.MedianMinutes is int med) result[kv.Key] = Math.Max(0, med - kv.Value.ElapsedMinutes);
			return result;
		}
	}
}
