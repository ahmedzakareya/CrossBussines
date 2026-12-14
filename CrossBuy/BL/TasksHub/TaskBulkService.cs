using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// BULK ACTIONS ON THE TASK LIST (docs/CrossBuy_Tasks_Hub_Design.md §10.13; owner 2026-12-13 «موافق» to the
	// market-gap order 4 → 3 → 2 → 1). Select many rows → change status, priority, assignee or due date at once,
	// the way Asana, ClickUp, Jira and monday.com do.
	//
	// THE SAME RULES AS ONE TASK AT A TIME, task by task:
	//   · every task is authorised on ITS OWN ROW with the action the change needs (the caller supplies the
	//     check): status → Complete / Reopen / Edit, exactly as /Tasks/ChangeStatus asks; assignee → Reassign
	//     (never the assignee handing their own work on); priority and due date → Edit;
	//   · status goes through TaskService.ChangeStatusAsync — the one status path — so transitions, holds,
	//     durations, events and notifications behave exactly as from the row's own menu;
	//   · assignee and due date record the SAME events (Task.Reassigned / Task.Assigned / Task.DueDateChanged)
	//     and send the SAME post-commit notifications as the edit form, through the same publisher and notifier;
	//   · each task commits on its own, so one refused task never rolls back the others, and the answer lists
	//     every refused task with its reason (shown in red under the bulk bar — never a toast).
	// One correlation id spans the whole run, so the timeline can tell the tasks were changed together.
	// ==========================================================================================

	public static class TaskBulkOps
	{
		public const string Status = "status", Priority = "priority", Assignee = "assignee", Due = "due";
		public static bool IsKnown(string? op) => op is Status or Priority or Assignee or Due;
	}

	public sealed class TaskBulkInput
	{
		public List<int>? Ids { get; set; }
		public string? Op { get; set; }
		/// status: New | InProgress | Done · priority: Low | Normal | High | Urgent · assignee: employee id ·
		/// due: yyyy-MM-dd, or empty to clear the due date.
		public string? Value { get; set; }
	}

	public sealed record TaskBulkItem(int TaskId, string? Title, bool Ok, bool Unchanged, string? ErrorAr, string? ErrorEn);

	public sealed class TaskBulkResult
	{
		/// Form-level errors (nothing selected, unknown action, bad value): nothing was attempted.
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
		public List<TaskBulkItem> Items { get; } = new();
		public bool Ok => Errors.Count == 0;
		public int Changed => Items.Count(i => i.Ok && !i.Unchanged);
		public int Unchanged => Items.Count(i => i.Ok && i.Unchanged);
		public int Refused => Items.Count(i => !i.Ok);
		public Guid CorrelationId { get; init; } = Guid.NewGuid();
		internal static TaskBulkResult Fail(string field, string ar, string en) { var r = new TaskBulkResult(); r.Errors[field] = (ar, en); return r; }
	}

	public interface ITaskBulkService
	{
		/// <param name="mayAsync">(taskId, TasksActions.*) → may the signed-in employee do this to this task.</param>
		Task<TaskBulkResult> ApplyAsync(int companyId, TaskBulkInput input, int actorEmployeeId,
			Func<int, string, Task<bool>> mayAsync, CancellationToken ct = default);
	}

	public sealed class TaskBulkService : ITaskBulkService
	{
		public const int MaxTasks = 200;
		private static readonly string[] Priorities = { "Low", "Normal", "High", "Urgent" };
		private static readonly string[] Statuses = { TaskStatuses.New, TaskStatuses.InProgress, TaskStatuses.Done };

		private readonly CrossDbContext _db;
		private readonly ITaskService _tasks;
		private readonly ITaskCalendarEventPublisher _events;
		private readonly ITaskNotificationService _notify;

		public TaskBulkService(CrossDbContext db, ITaskService tasks, ITaskCalendarEventPublisher events, ITaskNotificationService notify)
		{
			_db = db; _tasks = tasks; _events = events; _notify = notify;
		}

		/// The right a change needs on one task. Status mirrors /Tasks/ChangeStatus: finishing is Complete,
		/// leaving Done is Reopen, anything else is Edit.
		public static string RequiredAction(string op, string? value, string currentStatus) => op switch
		{
			TaskBulkOps.Assignee => TasksActions.Reassign,
			TaskBulkOps.Status when value == TaskStatuses.Done => TasksActions.Complete,
			TaskBulkOps.Status when currentStatus == TaskStatuses.Done => TasksActions.Reopen,
			_ => TasksActions.Edit,
		};

		public async Task<TaskBulkResult> ApplyAsync(int companyId, TaskBulkInput input, int actorEmployeeId,
			Func<int, string, Task<bool>> mayAsync, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskBulkResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			var ids = (input.Ids ?? new()).Where(i => i > 0).Distinct().ToList();
			if (ids.Count == 0) return TaskBulkResult.Fail("ids", "اختر مهمة واحدة على الأقل.", "Select at least one task.");
			if (ids.Count > MaxTasks) return TaskBulkResult.Fail("ids", $"يمكن تعديل {MaxTasks} مهمة على الأكثر في المرة الواحدة.", $"At most {MaxTasks} tasks can be changed at once.");
			string op = (input.Op ?? "").Trim();
			if (!TaskBulkOps.IsKnown(op)) return TaskBulkResult.Fail("op", "اختر الإجراء.", "Choose the action.");
			string value = (input.Value ?? "").Trim();

			// Validate the value ONCE, before touching any task.
			int assignee = 0; DateTime? due = null;
			switch (op)
			{
				case TaskBulkOps.Status:
					if (!Statuses.Contains(value)) return TaskBulkResult.Fail("value", "اختر الحالة.", "Choose the status.");
					break;
				case TaskBulkOps.Priority:
					if (!Priorities.Contains(value)) return TaskBulkResult.Fail("value", "اختر الأولوية.", "Choose the priority.");
					break;
				case TaskBulkOps.Assignee:
					if (!int.TryParse(value, out assignee) || assignee <= 0)
						return TaskBulkResult.Fail("value", "اختر المسؤول.", "Choose the assignee.");
					if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == assignee && e.EmpCompanyID == companyId, ct))
						return TaskBulkResult.Fail("value", "الموظف غير موجود في هذه الشركة.", "The employee is not in this company.");
					break;
				case TaskBulkOps.Due:
					if (value.Length > 0)
					{
						if (!DateTime.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
							System.Globalization.DateTimeStyles.None, out var d))
							return TaskBulkResult.Fail("value", "التاريخ غير صحيح.", "The date is not valid.");
						if (d.Date < DateTime.Today)
							return TaskBulkResult.Fail("value", "لا يكون الموعد النهائي في الماضي.", "The due date cannot be in the past.");
						due = d.Date;
					}
					break;
			}

			var result = new TaskBulkResult();
			var rows = await _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == companyId && ids.Contains(t.ID))
				.Select(t => new { t.ID, t.Title, t.Status, t.Priority, t.AssigneeEmployeeId, t.DueDate })
				.ToDictionaryAsync(t => t.ID, ct);

			foreach (int id in ids)
			{
				if (!rows.TryGetValue(id, out var row))
				{
					result.Items.Add(new(id, null, false, false, "المهمة غير موجودة.", "The task does not exist."));
					continue;
				}
				if (!await mayAsync(id, RequiredAction(op, value, row.Status)))
				{
					result.Items.Add(new(id, row.Title, false, false, "لا تملك صلاحية هذا التعديل على هذه المهمة.", "You may not make this change to this task."));
					continue;
				}

				bool unchanged = op switch
				{
					TaskBulkOps.Status => row.Status == value,
					TaskBulkOps.Priority => row.Priority == value,
					TaskBulkOps.Assignee => row.AssigneeEmployeeId == assignee,
					_ => row.DueDate?.Date == due,
				};
				if (unchanged) { result.Items.Add(new(id, row.Title, true, true, null, null)); continue; }

				var (ok, ar, en) = op switch
				{
					TaskBulkOps.Status => await StatusAsync(companyId, id, row.Status, value, actorEmployeeId),
					_ => await FieldsAsync(companyId, id, op, value, assignee, due, actorEmployeeId, result.CorrelationId, ct),
				};
				result.Items.Add(new(id, row.Title, ok, false, ar, en));
			}
			return result;
		}

		private async Task<(bool, string?, string?)> StatusAsync(int companyId, int id, string from, string to, int actor)
		{
			var (ok, _) = await _tasks.ChangeStatusAsync(companyId, id, to, actor);
			if (ok) return (true, null, null);
			// ChangeStatusAsync speaks English only; the transition table is New→InProgress|Done,
			// InProgress→New|Done, Done→InProgress, so the only refusal a valid status can meet is Done→New.
			return (false, $"لا يمكن نقل المهمة من «{StatusAr(from)}» إلى «{StatusAr(to)}» مباشرة.",
				$"The task cannot move from {from} to {to} directly.");
		}

		private static string StatusAr(string s) => s switch
		{
			TaskStatuses.New => "جديدة", TaskStatuses.InProgress => "جارية", TaskStatuses.Done => "مكتملة", _ => s,
		};

		private async Task<(bool, string?, string?)> FieldsAsync(int companyId, int id, string op, string value, int assignee,
			DateTime? due, int actor, Guid correlation, CancellationToken ct)
		{
			var t = await _db.TaskItems.FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == companyId, ct);
			if (t == null) return (false, "المهمة غير موجودة.", "The task does not exist.");
			int previousAssignee = t.AssigneeEmployeeId;
			DateTime? previousDue = t.DueDate;

			if (op == TaskBulkOps.Priority) t.Priority = value;
			else if (op == TaskBulkOps.Assignee) t.AssigneeEmployeeId = assignee;
			else if (op == TaskBulkOps.Due) t.DueDate = due;

			bool assigneeChanged = previousAssignee != t.AssigneeEmployeeId;
			bool dueChanged = previousDue != t.DueDate;

			// The change and its events are ONE commit, as in TaskService.SaveAsync.
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				await _db.SaveChangesAsync(ct);
				if (assigneeChanged)
				{
					if (previousAssignee > 0) await _events.TaskReassignedAsync(t, previousAssignee, actor, correlation, ct);
					else await _events.TaskAssignedAsync(t, actor, correlation, ct);
				}
				if (dueChanged) await _events.TaskDueDateChangedAsync(t, previousDue, actor, correlation, ct);
				await tx.CommitAsync();
			}
			_db.Entry(t).State = EntityState.Detached;

			// Post-commit: a notification announces what has happened.
			if (assigneeChanged)
			{
				if (previousAssignee > 0) await _notify.TaskReassignedAsync(t.ID, previousAssignee, actor, correlation);
				else await _notify.TaskAssignedAsync(t.ID, actor, correlation);
			}
			if (dueChanged) await _notify.TaskDueDateChangedAsync(t.ID, previousDue, actor, correlation);
			return (true, null, null);
		}
	}
}
