using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// SAVED VIEWS ON THE TASK LIST (docs/CrossBuy_Tasks_Hub_Design.md §10.13, slice 007). An employee names the
	// filters in front of them («عاجلة فريق الدعم») and gets them back in one click — ClickUp / Asana / Jira
	// "saved filters". Personal by design: a view belongs to the employee who saved it; nobody else lists,
	// applies, changes or removes it, and every read and write is pinned to (company, employee).
	// A view stores the SAME parameters the list already takes (view tab, search, assignee, status, priority,
	// sort) — validated against the list's own vocabulary — so applying one is an ordinary list URL and the
	// list's own authorisation still decides which rows appear. A view never widens what someone may read.
	// ==========================================================================================

	public sealed class TaskSavedViewInput
	{
		public string? Name { get; set; }
		public string? Scope { get; set; }
		public string? View { get; set; }
		public string? Q { get; set; }
		public int? Assignee { get; set; }
		public string? Status { get; set; }
		public string? Priority { get; set; }
		public string? Sort { get; set; }
		public bool IsDefault { get; set; }
	}

	public sealed record TaskSavedViewRow(int Id, string Name, string Scope, string? View, string? Q, int? Assignee,
		string? Status, string? Priority, string? Sort, bool IsDefault)
	{
		/// The list URL this view opens (the list's own parameters, nothing else).
		public string Href()
		{
			var parts = new List<string>();
			void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) parts.Add(k + "=" + Uri.EscapeDataString(v)); }
			Add("view", View); Add("q", Q); Add("assignee", Assignee?.ToString()); Add("status", Status);
			Add("priority", Priority); Add("sort", Sort); parts.Add("sv=" + Id);
			return "/Tasks/" + (Scope == "all" ? "All" : "Index") + "?" + string.Join("&", parts);
		}
	}

	public interface ITaskSavedViewService
	{
		Task<List<TaskSavedViewRow>> ListAsync(int companyId, int employeeId, string scope, CancellationToken ct = default);
		Task<TaskSavedViewRow?> DefaultAsync(int companyId, int employeeId, string scope, CancellationToken ct = default);
		Task<TaskSkillWriteResult> SaveAsync(int companyId, int employeeId, TaskSavedViewInput input, CancellationToken ct = default);
		Task<TaskSkillWriteResult> DeleteAsync(int companyId, int employeeId, int id, CancellationToken ct = default);
		Task<TaskSkillWriteResult> SetDefaultAsync(int companyId, int employeeId, int id, bool isDefault, CancellationToken ct = default);
	}

	public sealed class TaskSavedViewService : ITaskSavedViewService
	{
		public const int NameMax = 60, QMax = 200, MaxPerEmployee = 30;
		public static readonly string[] Views = { "all", "urgent", "overdue", "inprogress", "done" };
		public static readonly string[] Statuses = { TaskStatuses.New, TaskStatuses.InProgress, TaskStatuses.Done };
		public static readonly string[] Priorities = { "Low", "Normal", "High", "Urgent" };
		public static readonly string[] SortCols = { "priority", "status", "progress", "due" };

		private readonly CrossDbContext _db;
		public TaskSavedViewService(CrossDbContext db) { _db = db; }

		private static string NormScope(string? s) => s == "all" ? "all" : "mine";

		private IQueryable<TaskSavedView> Mine(int companyId, int employeeId) =>
			_db.TaskSavedViews.Where(v => v.CompanyId == companyId && v.EmployeeId == employeeId && v.DeletedAt == null);

		private static TaskSavedViewRow Map(TaskSavedView v) =>
			new(v.ID, v.Name, v.Scope, v.ViewKey, v.Q, v.AssigneeId, v.Status, v.Priority, v.Sort, v.IsDefault);

		public async Task<List<TaskSavedViewRow>> ListAsync(int companyId, int employeeId, string scope, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return new();
			string sc = NormScope(scope);
			var rows = await Mine(companyId, employeeId).AsNoTracking().Where(v => v.Scope == sc)
				.OrderByDescending(v => v.IsDefault).ThenBy(v => v.Name).ToListAsync(ct);
			return rows.Select(Map).ToList();
		}

		public async Task<TaskSavedViewRow?> DefaultAsync(int companyId, int employeeId, string scope, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return null;
			string sc = NormScope(scope);
			var v = await Mine(companyId, employeeId).AsNoTracking().FirstOrDefaultAsync(v => v.Scope == sc && v.IsDefault, ct);
			return v == null ? null : Map(v);
		}

		public static bool IsSort(string s)
		{
			string col = s.EndsWith("_desc", StringComparison.Ordinal) ? s[..^5] : s;
			return SortCols.Contains(col);
		}

		public async Task<TaskSkillWriteResult> SaveAsync(int companyId, int employeeId, TaskSavedViewInput input, CancellationToken ct = default)
		{
			var r = new TaskSkillWriteResult();
			if (companyId <= 0 || employeeId <= 0) return TaskSkillWriteResult.Fail("form", "لم يُحدَّد الموظف أو الشركة.", "The employee or company is not resolved.");
			string name = (input.Name ?? "").Trim();
			string scope = NormScope(input.Scope);
			if (name.Length == 0) r.Errors["name"] = ("اسم العرض مطلوب.", "The view name is required.");
			else if (name.Length > NameMax) r.Errors["name"] = ($"الاسم حتى {NameMax} حرفًا.", $"The name is up to {NameMax} characters.");

			string? view = string.IsNullOrWhiteSpace(input.View) || input.View == "all" ? null : input.View.Trim();
			string? q = string.IsNullOrWhiteSpace(input.Q) ? null : input.Q.Trim();
			string? status = string.IsNullOrWhiteSpace(input.Status) ? null : input.Status.Trim();
			string? priority = string.IsNullOrWhiteSpace(input.Priority) ? null : input.Priority.Trim();
			string? sort = string.IsNullOrWhiteSpace(input.Sort) ? null : input.Sort.Trim();
			int? assignee = input.Assignee is > 0 ? input.Assignee : null;
			if (view != null && !Views.Contains(view)) r.Errors["form"] = ("التبويب غير معروف.", "Unknown tab.");
			if (status != null && !Statuses.Contains(status)) r.Errors["form"] = ("الحالة غير معروفة.", "Unknown status.");
			if (priority != null && !Priorities.Contains(priority)) r.Errors["form"] = ("الأولوية غير معروفة.", "Unknown priority.");
			if (sort != null && !IsSort(sort)) r.Errors["form"] = ("الترتيب غير معروف.", "Unknown sort.");
			if (q != null && q.Length > QMax) r.Errors["form"] = ($"نص البحث حتى {QMax} حرفًا.", $"The search text is up to {QMax} characters.");
			if (assignee != null && !await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == assignee && e.EmpCompanyID == companyId, ct))
				r.Errors["form"] = ("المسؤول المختار غير موجود في هذه الشركة.", "The chosen assignee is not in this company.");
			if (view == null && q == null && status == null && priority == null && sort == null && assignee == null)
				r.Errors["form"] = ("لا فلاتر لحفظها: اختر تبويبًا أو فلترًا أولًا.", "There are no filters to save: choose a tab or a filter first.");
			if (!r.Ok) return r;

			var existing = await Mine(companyId, employeeId).FirstOrDefaultAsync(v => v.Scope == scope && v.Name == name, ct);
			if (existing == null && await Mine(companyId, employeeId).CountAsync(ct) >= MaxPerEmployee)
				return TaskSkillWriteResult.Fail("name", $"لك {MaxPerEmployee} عرضًا محفوظًا؛ احذف واحدًا أولًا.", $"You have {MaxPerEmployee} saved views; remove one first.");

			// Same name in the same list = update it (saving again is how a view is changed).
			// One default per list is a DATABASE rule (UX_TaskSavedViews_OneDefault, slice 008): the old default is
			// cleared and SAVED first, and only then is this row written, inside one transaction.
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				if (input.IsDefault) await ClearDefaultAsync(companyId, employeeId, scope, existing?.ID ?? 0, ct);
				var row = existing ?? new TaskSavedView { CompanyId = companyId, EmployeeId = employeeId, Name = name, Scope = scope, CreatedAt = DateTime.UtcNow };
				row.ViewKey = view; row.Q = q; row.AssigneeId = assignee; row.Status = status; row.Priority = priority; row.Sort = sort;
				row.IsDefault = input.IsDefault || (existing?.IsDefault ?? false);
				if (existing == null) _db.TaskSavedViews.Add(row);
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
			}
			return r;
		}

		// Tracked, not ExecuteUpdate: a bulk update behind the tracker's back leaves a stale tracked row that a later
		// save in the same context then silently skips. Cleared rows are SAVED here, before the new default is written.
		private async Task ClearDefaultAsync(int companyId, int employeeId, string scope, int exceptId, CancellationToken ct)
		{
			var olds = await Mine(companyId, employeeId).Where(v => v.Scope == scope && v.IsDefault && v.ID != exceptId).ToListAsync(ct);
			if (olds.Count == 0) return;
			foreach (var o in olds) o.IsDefault = false;
			await _db.SaveChangesAsync(ct);
		}

		public async Task<TaskSkillWriteResult> DeleteAsync(int companyId, int employeeId, int id, CancellationToken ct = default)
		{
			var row = await Mine(companyId, employeeId).FirstOrDefaultAsync(v => v.ID == id, ct);
			if (row == null) return TaskSkillWriteResult.Fail("form", "العرض غير موجود.", "The view does not exist.");
			row.DeletedAt = DateTime.UtcNow;
			row.IsDefault = false;
			await _db.SaveChangesAsync(ct);
			return new TaskSkillWriteResult();
		}

		public async Task<TaskSkillWriteResult> SetDefaultAsync(int companyId, int employeeId, int id, bool isDefault, CancellationToken ct = default)
		{
			var row = await Mine(companyId, employeeId).FirstOrDefaultAsync(v => v.ID == id, ct);
			if (row == null) return TaskSkillWriteResult.Fail("form", "العرض غير موجود.", "The view does not exist.");
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				if (isDefault) await ClearDefaultAsync(companyId, employeeId, row.Scope, row.ID, ct);
				row.IsDefault = isDefault;
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
			}
			return new TaskSkillWriteResult();
		}
	}
}
