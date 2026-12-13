using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// RECURRING-TASK DEFINITIONS: the screen's service (Tasks hub §10.2, /Tasks/Recurring).
	//
	// Company-wide setup, like teams: the controller asks Tasks.Manage before anything reaches here. Errors come back PER
	// FIELD (Ar + En) so the screen shows each one in red under its own control. A definition is never deleted once it
	// has raised an occurrence: it is paused (IsActive = false), so every past occurrence keeps a source to point at.
	// =============================================================================================
	public sealed class TaskRecurrenceInput
	{
		public int Id { get; set; }
		public string? Title { get; set; }
		public string? TitleEn { get; set; }
		public string? Description { get; set; }
		public string? Priority { get; set; }
		public int? AssigneeEmployeeId { get; set; }
		public string? TaskTypeCode { get; set; }
		public string? Frequency { get; set; }
		public int IntervalCount { get; set; } = 1;
		public int[]? WeekDays { get; set; }
		public int? MonthDay { get; set; }
		public int DueAfterDays { get; set; }
		public DateTime? StartDate { get; set; }
		public DateTime? EndDate { get; set; }
	}

	public sealed class TaskRecurrenceSaveResult
	{
		public int Id { get; set; }
		public bool Ok => Errors.Count == 0;
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
	}

	public sealed record TaskRecurrenceRow(TaskRecurrence Def, DateTime? Next, int Raised, int Open);

	public interface ITaskRecurrenceService
	{
		Task<(IReadOnlyList<TaskRecurrenceRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime today, CancellationToken ct = default);
		Task<TaskRecurrenceSaveResult> SaveAsync(int companyId, TaskRecurrenceInput input, int? actorEmployeeId, DateTime today, CancellationToken ct = default);
		Task<bool> SetActiveAsync(int companyId, int id, bool active, int? actorEmployeeId, CancellationToken ct = default);
	}

	public sealed class TaskRecurrenceService : ITaskRecurrenceService
	{
		public static readonly string[] Priorities = { "Low", "Normal", "High", "Urgent" };
		private readonly CrossDbContext _db;
		public TaskRecurrenceService(CrossDbContext db) { _db = db; }

		public async Task<(IReadOnlyList<TaskRecurrenceRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime today, CancellationToken ct = default)
		{
			if (companyId <= 0) return (Array.Empty<TaskRecurrenceRow>(), 0);
			var query = _db.TaskRecurrences.AsNoTracking().Where(r => r.CompanyId == companyId);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(r => r.Title.Contains(t) || (r.TitleEn != null && r.TitleEn.Contains(t)));
			}
			int total = await query.CountAsync(ct);
			page = Math.Max(1, page);
			var defs = await query.OrderByDescending(r => r.IsActive).ThenBy(r => r.Title)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			var ids = defs.Select(d => d.ID).ToList();
			var counts = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.EntityType == Platform.EntityRegistry.TaskRecurrence && t.EntityId != null && ids.Contains(t.EntityId.Value))
				.GroupBy(t => t.EntityId!.Value)
				.Select(g => new { Id = g.Key, All = g.Count(), Open = g.Count(x => x.Status != TaskStatuses.Done) })
				.ToDictionaryAsync(x => x.Id, ct);
			return (defs.Select(d => new TaskRecurrenceRow(d, d.IsActive ? TaskRecurrenceSchedule.NextOn(d, today) : null,
				counts.TryGetValue(d.ID, out var c) ? c.All : 0, counts.TryGetValue(d.ID, out var c2) ? c2.Open : 0)).ToList(), total);
		}

		public async Task<TaskRecurrenceSaveResult> SaveAsync(int companyId, TaskRecurrenceInput input, int? actorEmployeeId, DateTime today, CancellationToken ct = default)
		{
			var res = new TaskRecurrenceSaveResult { Id = input.Id };
			void Err(string k, string ar, string en) => res.Errors.TryAdd(k, (ar, en));
			if (companyId <= 0) { Err("title", "لا توجد شركة محددة.", "No company is resolved."); return res; }

			string title = (input.Title ?? "").Trim();
			string? titleEn = string.IsNullOrWhiteSpace(input.TitleEn) ? null : input.TitleEn.Trim();
			if (title.Length == 0) Err("title", "اكتب عنوان المهمة.", "Write the task title.");
			else if (title.Length > 250) Err("title", "العنوان أطول من 250 حرفًا.", "The title is longer than 250 characters.");
			if (titleEn?.Length > 250) Err("titleEn", "العنوان الإنجليزي أطول من 250 حرفًا.", "The English title is longer than 250 characters.");
			if ((input.Description?.Length ?? 0) > 2000) Err("description", "الوصف أطول من 2000 حرف.", "The description is longer than 2000 characters.");
			string priority = Priorities.Contains(input.Priority) ? input.Priority! : "Normal";

			string freq = input.Frequency ?? "";
			if (!TaskRecurrenceFrequencies.IsKnown(freq)) Err("frequency", "اختر التكرار.", "Choose how often it repeats.");
			if (input.IntervalCount is < 1 or > 12) Err("intervalCount", "الفاصل بين 1 و12.", "The interval is between 1 and 12.");
			var days = (input.WeekDays ?? Array.Empty<int>()).Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList();
			if (freq == TaskRecurrenceFrequencies.Weekly && days.Count == 0) Err("weekDays", "اختر يومًا واحدًا على الأقل من الأسبوع.", "Choose at least one weekday.");
			if (freq == TaskRecurrenceFrequencies.Monthly && input.MonthDay is not (>= 1 and <= 31)) Err("monthDay", "اختر يوم الشهر (من 1 إلى 31).", "Choose the day of the month (1 to 31).");
			if (input.DueAfterDays is < 0 or > 60) Err("dueAfterDays", "مهلة الإنجاز بين 0 و60 يومًا.", "The time allowed is between 0 and 60 days.");
			if (input.StartDate == null) Err("startDate", "اختر تاريخ البدء.", "Choose the start date.");
			if (input.StartDate is DateTime s0 && input.EndDate is DateTime e0 && e0.Date < s0.Date) Err("endDate", "تاريخ الانتهاء قبل تاريخ البدء.", "The end date is before the start date.");
			if (input.Id <= 0 && input.StartDate is DateTime s1 && s1.Date < today.Date) Err("startDate", "تاريخ البدء في الماضي؛ لا تُنشأ مهام بأثر رجعي.", "The start date is in the past; no task is raised for past days.");

			int? assignee = input.AssigneeEmployeeId is > 0 ? input.AssigneeEmployeeId : null;
			if (assignee is int a && !await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == a && e.EmpCompanyID == companyId, ct))
				Err("assigneeEmployeeId", "الموظف غير موجود في هذه الشركة.", "That employee is not in this company.");
			string? type = string.IsNullOrWhiteSpace(input.TaskTypeCode) ? null : input.TaskTypeCode.Trim();
			if (type != null && TaskTypeCatalogue.Find(type) == null
				&& !await _db.TaskTypes.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.Code == type, ct))
				Err("taskTypeCode", "نوع المهمة غير معروف.", "Unknown task type.");
			if (!res.Ok) return res;

			TaskRecurrence row;
			if (input.Id > 0)
			{
				var found = await _db.TaskRecurrences.FirstOrDefaultAsync(r => r.ID == input.Id && r.CompanyId == companyId, ct);
				if (found == null) { Err("title", "المهمة المتكررة غير موجودة.", "The recurring task was not found."); return res; }
				row = found;
				row.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = actorEmployeeId;
			}
			else
			{
				row = new TaskRecurrence { CompanyId = companyId, CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = actorEmployeeId, IsActive = true };
				_db.TaskRecurrences.Add(row);
			}
			row.Title = title; row.TitleEn = titleEn; row.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
			row.Priority = priority; row.AssigneeEmployeeId = assignee; row.TaskTypeCode = type;
			row.Frequency = freq; row.IntervalCount = input.IntervalCount;
			row.WeekDays = freq == TaskRecurrenceFrequencies.Weekly ? string.Join(',', days) : null;
			row.MonthDay = freq == TaskRecurrenceFrequencies.Monthly ? input.MonthDay : null;
			row.DueAfterDays = input.DueAfterDays;
			row.StartDate = input.StartDate!.Value.Date; row.EndDate = input.EndDate?.Date;
			await _db.SaveChangesAsync(ct);
			res.Id = row.ID;
			return res;
		}

		public async Task<bool> SetActiveAsync(int companyId, int id, bool active, int? actorEmployeeId, CancellationToken ct = default)
			=> companyId > 0 && await _db.TaskRecurrences.Where(r => r.ID == id && r.CompanyId == companyId)
				.ExecuteUpdateAsync(u => u.SetProperty(r => r.IsActive, active).SetProperty(r => r.UpdatedAt, DateTime.UtcNow)
					.SetProperty(r => r.UpdatedByEmployeeId, actorEmployeeId), ct) == 1;
	}
}
