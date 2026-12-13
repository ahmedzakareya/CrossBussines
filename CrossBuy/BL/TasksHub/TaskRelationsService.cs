using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// SUB-TASKS AND FOLLOWERS  (Tasks hub §10.3, schema in slice 003)
	//
	// SUB-TASK. A real task (own assignee, due date, status, timer, comments) whose TaskItems.ParentTaskId names
	// another task of the same company. ONE LEVEL ONLY: a sub-task has no sub-tasks of its own, so a parent's
	// progress is one list, never a tree to walk. It is created through ITaskService.SaveAsync, so events,
	// the assignee's notice and every save rule are the ordinary ones; only the parent link is added after.
	// A sub-task is NOT given the parent's ERP link: a rule that closes the parent by its document must not
	// close the sub-tasks with it.
	//
	// FOLLOWER. An employee who asked to hear about a task without owning it: told when it is completed,
	// reopened, cancelled, reassigned or its due date moves (TaskNotificationService reads the followers).
	// One row per (company, entity, id, employee) in the platform EntityFollowers table, so another module can
	// use the same table later without a second copy. Following needs READ on the task (the controller asks);
	// adding SOMEONE ELSE needs EDIT. A follower must be an active employee of the task's company.
	// =============================================================================================
	public sealed record TaskPersonRef(int Id, string Name, string? Photo, string Initials);
	public sealed record SubTaskRow(int Id, string Title, string? TitleEn, string Status, string Priority, DateTime? DueDate, TaskPersonRef? Assignee);
	public sealed record TaskParentRef(int Id, string Title, string? TitleEn, string Status);

	public sealed class SubTaskInput
	{
		public string? Title { get; set; }
		public string? TitleEn { get; set; }
		public int AssigneeEmployeeId { get; set; }
		public DateTime? DueDate { get; set; }
		public string? Priority { get; set; }
	}

	public sealed class SubTaskSaveResult
	{
		public int Id { get; set; }
		public bool Ok => Errors.Count == 0;
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
	}

	public interface ITaskRelationsService
	{
		Task<IReadOnlyList<SubTaskRow>> SubTasksAsync(int companyId, int parentId, CancellationToken ct = default);
		Task<TaskParentRef?> ParentOfAsync(int companyId, int taskId, CancellationToken ct = default);
		Task<SubTaskSaveResult> AddSubTaskAsync(int companyId, int parentId, SubTaskInput input, int actorEmployeeId, CancellationToken ct = default);
		Task<IReadOnlyList<TaskPersonRef>> FollowersAsync(int companyId, int taskId, CancellationToken ct = default);
		Task<IReadOnlyList<int>> FollowerIdsAsync(int companyId, int taskId, CancellationToken ct = default);
		/// false when the employee is not an active employee of the company or the task is not the company's.
		Task<bool> FollowAsync(int companyId, int taskId, int employeeId, int? actorEmployeeId, CancellationToken ct = default);
		Task<bool> UnfollowAsync(int companyId, int taskId, int employeeId, CancellationToken ct = default);
	}

	public sealed class TaskRelationsService : ITaskRelationsService
	{
		public const int MaxSubTasks = 50;
		public const int MaxFollowers = 30;
		private readonly CrossDbContext _db;
		private readonly ITaskService _tasks;

		public TaskRelationsService(CrossDbContext db, ITaskService tasks) { _db = db; _tasks = tasks; }

		private async Task<Dictionary<int, TaskPersonRef>> PeopleAsync(int companyId, ICollection<int> ids, CancellationToken ct)
		{
			if (ids.Count == 0) return new();
			var rows = await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && ids.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			return rows.ToDictionary(e => e.ID, e => new TaskPersonRef(e.ID, EmployeeNames.Of(e.FullName, e.FullNameEn),
				PersonTile.Photo(e.ProfileImage), PersonTile.Initials(e.FullName, e.FullNameEn)));
		}

		public async Task<IReadOnlyList<SubTaskRow>> SubTasksAsync(int companyId, int parentId, CancellationToken ct = default)
		{
			if (companyId <= 0 || parentId <= 0) return Array.Empty<SubTaskRow>();
			var rows = await _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == companyId && t.ParentTaskId == parentId)
				.OrderBy(t => t.ID).Take(MaxSubTasks)
				.Select(t => new { t.ID, t.Title, t.TitleEn, t.Status, t.Priority, t.DueDate, t.AssigneeEmployeeId }).ToListAsync(ct);
			var people = await PeopleAsync(companyId, rows.Select(r => r.AssigneeEmployeeId).Where(a => a > 0).Distinct().ToList(), ct);
			return rows.Select(r => new SubTaskRow(r.ID, r.Title, r.TitleEn, r.Status, r.Priority, r.DueDate,
				people.TryGetValue(r.AssigneeEmployeeId, out var p) ? p : null)).ToList();
		}

		public async Task<TaskParentRef?> ParentOfAsync(int companyId, int taskId, CancellationToken ct = default)
		{
			if (companyId <= 0) return null;
			var pid = await _db.TaskItems.AsNoTracking().Where(t => t.ID == taskId && t.CompanyId == companyId).Select(t => t.ParentTaskId).FirstOrDefaultAsync(ct);
			if (pid is not int p) return null;
			return await _db.TaskItems.AsNoTracking().Where(t => t.ID == p && t.CompanyId == companyId)
				.Select(t => new TaskParentRef(t.ID, t.Title, t.TitleEn, t.Status)).FirstOrDefaultAsync(ct);
		}

		public async Task<SubTaskSaveResult> AddSubTaskAsync(int companyId, int parentId, SubTaskInput input, int actorEmployeeId, CancellationToken ct = default)
		{
			var res = new SubTaskSaveResult();
			void Err(string k, string ar, string en) => res.Errors.TryAdd(k, (ar, en));
			var parent = companyId > 0
				? await _db.TaskItems.AsNoTracking().Where(t => t.ID == parentId && t.CompanyId == companyId)
					.Select(t => new { t.ID, t.Status, t.ParentTaskId, t.AssigneeEmployeeId }).FirstOrDefaultAsync(ct)
				: null;
			if (parent == null) { Err("title", "المهمة الأصلية غير موجودة.", "The parent task was not found."); return res; }
			if (parent.ParentTaskId != null) { Err("title", "هذه مهمة فرعية؛ لا تُضاف مهام فرعية تحت مهمة فرعية.", "This is a sub-task; a sub-task cannot have sub-tasks of its own."); return res; }
			if (parent.Status is "Done" or "Cancelled") { Err("title", "المهمة الأصلية مغلقة؛ أعد فتحها أولًا.", "The parent task is closed; reopen it first."); return res; }
			if (await _db.TaskItems.CountAsync(t => t.CompanyId == companyId && t.ParentTaskId == parentId, ct) >= MaxSubTasks)
			{ Err("title", $"الحد الأقصى {MaxSubTasks} مهمة فرعية.", $"At most {MaxSubTasks} sub-tasks."); return res; }

			string title = (input.Title ?? "").Trim();
			if (title.Length == 0) Err("title", "اكتب عنوان المهمة الفرعية.", "Write the sub-task title.");
			else if (title.Length > 250) Err("title", "العنوان أطول من 250 حرفًا.", "The title is longer than 250 characters.");
			if ((input.TitleEn?.Trim().Length ?? 0) > 250) Err("titleEn", "العنوان الإنجليزي أطول من 250 حرفًا.", "The English title is longer than 250 characters.");
			// Nobody chosen means the parent's assignee: the person who owns the whole piece of work.
			int assignee = input.AssigneeEmployeeId > 0 ? input.AssigneeEmployeeId : parent.AssigneeEmployeeId;
			if (assignee <= 0) Err("assigneeEmployeeId", "اختر المكلَّف.", "Choose the assignee.");
			else if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == assignee && e.EmpCompanyID == companyId && e.IsActive, ct))
				Err("assigneeEmployeeId", "الموظف غير موجود في هذه الشركة.", "That employee is not in this company.");
			if (input.DueDate is DateTime d && d.Date < DateTime.Today.AddYears(-1)) Err("dueDate", "تاريخ الاستحقاق غير صالح.", "The due date is not valid.");
			if (!res.Ok) return res;

			var (ok, error, id) = await _tasks.SaveAsync(companyId, new TaskSaveInput
			{
				Title = title, TitleEn = string.IsNullOrWhiteSpace(input.TitleEn) ? null : input.TitleEn.Trim(),
				AssigneeEmployeeId = assignee, DueDate = input.DueDate, Priority = input.Priority ?? "Normal",
			}, actorEmployeeId);
			if (!ok || id <= 0) { Err("title", error ?? "تعذّر الحفظ.", error ?? "Could not save."); return res; }
			await _db.TaskItems.Where(t => t.ID == id && t.CompanyId == companyId)
				.ExecuteUpdateAsync(u => u.SetProperty(t => t.ParentTaskId, parentId), ct);
			res.Id = id;
			return res;
		}

		public async Task<IReadOnlyList<int>> FollowerIdsAsync(int companyId, int taskId, CancellationToken ct = default) =>
			companyId <= 0 ? Array.Empty<int>() :
			await _db.EntityFollowers.AsNoTracking()
				.Where(f => f.CompanyId == companyId && f.EntityType == EntityRegistry.Task && f.EntityId == taskId)
				.OrderBy(f => f.ID).Select(f => f.EmployeeId).Take(MaxFollowers).ToListAsync(ct);

		public async Task<IReadOnlyList<TaskPersonRef>> FollowersAsync(int companyId, int taskId, CancellationToken ct = default)
		{
			var ids = await FollowerIdsAsync(companyId, taskId, ct);
			var people = await PeopleAsync(companyId, ids.ToList(), ct);
			return ids.Where(people.ContainsKey).Select(i => people[i]).ToList();
		}

		public async Task<bool> FollowAsync(int companyId, int taskId, int employeeId, int? actorEmployeeId, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return false;
			if (!await _db.TaskItems.AsNoTracking().AnyAsync(t => t.ID == taskId && t.CompanyId == companyId, ct)) return false;
			if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == employeeId && e.EmpCompanyID == companyId && e.IsActive, ct)) return false;
			var q = _db.EntityFollowers.Where(f => f.CompanyId == companyId && f.EntityType == EntityRegistry.Task && f.EntityId == taskId);
			if (await q.AnyAsync(f => f.EmployeeId == employeeId, ct)) return true;   // already following: idempotent
			if (await q.CountAsync(ct) >= MaxFollowers) return false;
			_db.EntityFollowers.Add(new EntityFollower
			{
				CompanyId = companyId, EntityType = EntityRegistry.Task, EntityId = taskId, EmployeeId = employeeId,
				CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = actorEmployeeId,
			});
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				// A double click raced the unique index: the row exists, which is what was asked.
				_db.ChangeTracker.Clear();
				return await q.AnyAsync(f => f.EmployeeId == employeeId, ct);
			}
			return true;
		}

		public async Task<bool> UnfollowAsync(int companyId, int taskId, int employeeId, CancellationToken ct = default)
		{
			if (companyId <= 0) return false;
			await _db.EntityFollowers.Where(f => f.CompanyId == companyId && f.EntityType == EntityRegistry.Task && f.EntityId == taskId && f.EmployeeId == employeeId)
				.ExecuteDeleteAsync(ct);
			return true;
		}
	}
}
