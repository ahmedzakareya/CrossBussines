using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Communication;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================================
	// Tasks hub §10.21 — THE PHONE WITH NO CONNECTION (owner 2026-12-14 «yes» to the prototype pages tasks-offline ·
	// task-offline · tasks-sync). What the person did on the phone while offline arrives here as one ordered batch.
	//
	// Four rules, each the prototype's own sentence:
	//  1. «يحمل كل فعل رقماً فريداً، فلا يتكرر» — every action carries the phone's own id. A receipt row is written
	//     FIRST, inside the same transaction as the action, and a unique index refuses a second copy. An action sent
	//     twice (the answer was lost on the way back) is done once and answered "duplicate".
	//  2. «سُجّلت بوقت إنجازها الحقيقي» — a task completed at 09:12 on the phone records 09:12, not the moment the
	//     network came back. The phone's clock is a CLAIM, so it is bounded: never in the future, never before the
	//     phone last read the task from the server, never more than MaxAgeDays ago.
	//  3. «لا يكتب الجهاز فوق تغيير أحدث منه دون سؤالك» — if SOMEONE ELSE changed the task (reassigned, completed,
	//     reopened, re-dated, cancelled…) after the phone's last read, the action is not run: it comes back as a
	//     conflict naming who, what and when, and runs only when the person sends it again with Force.
	//  4. NO SECOND SET OF RULES — every action asks ITasksAccessService the web's question and is done by the
	//     web's services (TaskService, TaskRelationsService, TimesheetService, the communication platform).
	//     Offline is not a way around a permission: a task taken away while offline refuses like any other.
	//
	// What needs the connection stays out (the prototype's note): assigning to someone else, claiming from the team
	// queue, handing over, pausing, big attachments. "create" here is a task for ONESELF only, once, not repeating.
	// ==========================================================================================================

	public static class OfflineTaskKinds
	{
		public const string Status = "status", Comment = "comment", Timer = "timer", TimerStop = "timerStop", SubTask = "subtask", Create = "create";
		public static bool IsKnown(string? k) => k is Status or Comment or Timer or TimerStop or SubTask or Create;
	}

	public static class OfflineTaskResults
	{
		public const string Done = "done", Duplicate = "duplicate", Conflict = "conflict", Failed = "failed", Retry = "retry";
	}

	/// One thing the person did on the phone. Times are UTC.
	public sealed class OfflineTaskAction
	{
		public Guid Id { get; set; }
		public string? Kind { get; set; }
		public int? TaskId { get; set; }
		/// When it happened on the phone.
		public DateTime? At { get; set; }
		/// When the phone last read this task from the server (the server's own clock, from its Date header).
		public DateTime? BaseAt { get; set; }
		/// The person saw the conflict and chose to apply it anyway.
		public bool Force { get; set; }
		public string? Status { get; set; }
		public string? Body { get; set; }
		public DateTime? StartedAt { get; set; }
		public DateTime? EndedAt { get; set; }
		public string? Title { get; set; }
		public DateTime? Due { get; set; }
		public string? Priority { get; set; }
	}

	/// What changed on the server while the phone was away: the latest change by someone else.
	public sealed record OfflineTaskConflict(string EventType, int? ActorEmployeeId, DateTime AtUtc, int AssigneeEmployeeId, string Status);

	public sealed record OfflineTaskOutcome(Guid Id, string Result, string? ErrorAr = null, string? ErrorEn = null, long? ResultId = null, OfflineTaskConflict? Conflict = null);

	public interface ITaskOfflineSyncService
	{
		Task<List<OfflineTaskOutcome>> ApplyAsync(BusinessContext me, IReadOnlyList<OfflineTaskAction> actions, CancellationToken ct = default);
	}

	public sealed class TaskOfflineSyncService : ITaskOfflineSyncService
	{
		public const int MaxActions = 50;
		public const int MaxAgeDays = 7;
		public const int MaxBody = 4000;

		/// The events that mean "someone changed this task under you". Escalation and becoming overdue are the
		/// clock's, not a person's decision, and change nothing the phone wrote.
		public static readonly HashSet<string> ConflictingEvents = new(StringComparer.Ordinal)
		{
			"Task.Assigned", "Task.Reassigned", "Task.Claimed", "Task.AssignedToTeam", "Task.HandoverAccepted",
			"Task.StatusChanged", "Task.Completed", "Task.Reopened", "Task.Cancelled", "Task.DueDateChanged",
			"Task.HoldApproved", "Task.StageChanged",
		};

		private readonly CrossDbContext _db;
		private readonly ITasksAccessService _access;
		private readonly ITaskService _tasks;
		private readonly ITaskRelationsService _relations;
		private readonly ITimesheetService _timesheet;
		private readonly IServiceProvider _sp;

		public TaskOfflineSyncService(CrossDbContext db, ITasksAccessService access, ITaskService tasks, ITaskRelationsService relations, ITimesheetService timesheet, IServiceProvider sp)
		{ _db = db; _access = access; _tasks = tasks; _relations = relations; _timesheet = timesheet; _sp = sp; }

		private static OfflineTaskOutcome Fail(Guid id, string ar, string en) => new(id, OfflineTaskResults.Failed, ar, en);

		public async Task<List<OfflineTaskOutcome>> ApplyAsync(BusinessContext me, IReadOnlyList<OfflineTaskAction> actions, CancellationToken ct = default)
		{
			var outcomes = new List<OfflineTaskOutcome>();
			if (me is not { CompanyId: > 0, EmployeeId: > 0 } || actions == null) return outcomes;
			// In the order they happened on the phone: "done" before a comment written after it, a timer before its stop.
			foreach (var a in actions.Take(MaxActions))
				outcomes.Add(await ApplyOneAsync(me, a, ct));
			return outcomes;
		}

		/// The phone's clock, bounded: not in the future, not before the last read, not older than MaxAgeDays.
		public static DateTime Bound(DateTime? at, DateTime? baseAt, DateTime nowUtc)
		{
			var lo = nowUtc.AddDays(-MaxAgeDays);
			if (baseAt is DateTime b && b > lo) lo = b <= nowUtc ? b : nowUtc;
			var v = at is DateTime x ? DateTime.SpecifyKind(x, DateTimeKind.Utc) : nowUtc;
			return v > nowUtc ? nowUtc : v < lo ? lo : v;
		}

		private async Task<OfflineTaskOutcome> ApplyOneAsync(BusinessContext me, OfflineTaskAction a, CancellationToken ct)
		{
			int co = me.CompanyId, myId = me.EmployeeId!.Value;
			if (a.Id == Guid.Empty || !OfflineTaskKinds.IsKnown(a.Kind))
				return Fail(a.Id, "إجراء غير معروف.", "Unknown action.");

			// 1. Already received? Answer what happened then, do nothing again.
			var seen = await _db.TaskSyncReceipts.AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == co && r.EmployeeId == myId && r.ClientActionId == a.Id, ct);
			if (seen != null) return Seen(a.Id, seen);

			var now = DateTime.UtcNow;
			DateTime? baseAt = a.BaseAt is DateTime bb ? DateTime.SpecifyKind(bb, DateTimeKind.Utc) : null;

			// 2. The task, in this company, and what someone else did to it since the phone read it.
			TaskItem? task = null;
			if (a.Kind != OfflineTaskKinds.Create)
			{
				if (a.TaskId is not > 0) return Fail(a.Id, "المهمة غير محددة.", "No task given.");
				task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == a.TaskId && t.CompanyId == co, ct);
				if (task == null) return Fail(a.Id, "المهمة لم تعد موجودة.", "The task no longer exists.");
				if (!a.Force && baseAt != null)
				{
					var since = baseAt.Value;
					var change = await _db.BusinessEvents.AsNoTracking()
						.Where(e => e.CompanyID == co && e.EntityType == EntityRegistry.Task && e.EntityId == task.ID && e.CreatedAt > since
							&& (e.ActorEmployeeId == null || e.ActorEmployeeId != myId) && ConflictingEvents.Contains(e.EventType))
						.OrderByDescending(e => e.CreatedAt).Select(e => new { e.EventType, e.ActorEmployeeId, e.CreatedAt }).FirstOrDefaultAsync(ct);
					if (change != null)
						return new OfflineTaskOutcome(a.Id, OfflineTaskResults.Conflict, Conflict: new OfflineTaskConflict(change.EventType, change.ActorEmployeeId,
							DateTime.SpecifyKind(change.CreatedAt, DateTimeKind.Utc), task.AssigneeEmployeeId, task.Status));
				}
			}

			// 3. The web's own question for each action, asked before anything is written.
			string? refusal = await RefusalAsync(me, a, task, ct);
			if (refusal != null) return Fail(a.Id, refusal, EnglishRefusal(a.Kind));
			var invalid = Validate(a);
			if (invalid != null) return await RecordFailureAsync(me, a, invalid.Value.Ar, invalid.Value.En, now, ct);

			// 4. Receipt and action in ONE transaction: both happen or neither does.
			var deviceAt = Bound(a.At, baseAt, now);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var receipt = new TaskSyncReceipt
			{
				CompanyId = co, EmployeeId = myId, ClientActionId = a.Id, Kind = a.Kind!, TaskId = task?.ID,
				Outcome = TaskSyncOutcomes.Pending, DeviceAt = deviceAt, CreatedAt = now,
			};
			_db.TaskSyncReceipts.Add(receipt);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				// Another send of the same action got here first and holds (or has committed) its receipt.
				await tx.RollbackAsync();
				var other = await _db.TaskSyncReceipts.AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == co && r.EmployeeId == myId && r.ClientActionId == a.Id, ct);
				return other != null ? Seen(a.Id, other) : new OfflineTaskOutcome(a.Id, OfflineTaskResults.Retry);
			}

			(bool ok, string? ar, string? en, long? id) r;
			try { r = await RunAsync(me, a, task, deviceAt, baseAt, now, ct); }
			catch (CommValidationException ex) { r = (false, ex.Message, ex.Message, null); }
			catch (Exception) when (!ct.IsCancellationRequested)
			{
				await tx.RollbackAsync();
				return new OfflineTaskOutcome(a.Id, OfflineTaskResults.Retry, "تعذّر الإرسال الآن، وسيُعاد تلقائياً.", "Could not send it now; it will be retried.");
			}
			if (!r.ok)
			{
				await tx.RollbackAsync();
				return await RecordFailureAsync(me, a, r.ar ?? "تعذّر ذلك.", r.en ?? "That did not work.", now, ct);
			}
			receipt.Outcome = TaskSyncOutcomes.Done;
			receipt.ResultId = r.id;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return new OfflineTaskOutcome(a.Id, OfflineTaskResults.Done, ResultId: r.id);
		}

		private static OfflineTaskOutcome Seen(Guid id, TaskSyncReceipt r) => r.Outcome switch
		{
			TaskSyncOutcomes.Done => new OfflineTaskOutcome(id, OfflineTaskResults.Duplicate, ResultId: r.ResultId),
			TaskSyncOutcomes.Failed => Fail(id, "سبق رفض هذا الإجراء.", "This action was already refused."),
			_ => new OfflineTaskOutcome(id, OfflineTaskResults.Retry),
		};

		/// A refused action is remembered too, so a second copy is answered the same and never runs.
		private async Task<OfflineTaskOutcome> RecordFailureAsync(BusinessContext me, OfflineTaskAction a, string ar, string en, DateTime now, CancellationToken ct)
		{
			_db.TaskSyncReceipts.Add(new TaskSyncReceipt
			{
				CompanyId = me.CompanyId, EmployeeId = me.EmployeeId!.Value, ClientActionId = a.Id, Kind = a.Kind ?? "", TaskId = a.TaskId,
				Outcome = TaskSyncOutcomes.Failed, CreatedAt = now,
			});
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); }
			return Fail(a.Id, ar, en);
		}

		private Task<bool> CanTaskAsync(BusinessContext me, string action, int taskId) => _access.CanAsync(me, action, PermissionTarget.ForTask(taskId));
		private Task<bool> CanModuleAsync(BusinessContext me, string action) => _access.CanAsync(me, action, new PermissionTarget { CompanyId = me.CompanyId });

		private async Task<string?> RefusalAsync(BusinessContext me, OfflineTaskAction a, TaskItem? task, CancellationToken ct)
		{
			bool allowed = a.Kind switch
			{
				OfflineTaskKinds.Status => await CanTaskAsync(me, a.Status == TaskStatuses.Done ? TasksActions.Complete : TasksActions.Edit, task!.ID),
				OfflineTaskKinds.Comment or OfflineTaskKinds.Timer or OfflineTaskKinds.TimerStop => await CanTaskAsync(me, TasksActions.Edit, task!.ID),
				OfflineTaskKinds.SubTask => await CanTaskAsync(me, TasksActions.Edit, task!.ID) && await CanModuleAsync(me, TasksActions.Create),
				OfflineTaskKinds.Create => await CanModuleAsync(me, TasksActions.Create),
				_ => false,
			};
			return allowed ? null : "لم تعد تملك صلاحية على هذه المهمة.";
		}

		private static string EnglishRefusal(string? kind) => kind == OfflineTaskKinds.Create ? "You may not create tasks." : "You no longer have permission on this task.";

		private static (string Ar, string En)? Validate(OfflineTaskAction a)
		{
			switch (a.Kind)
			{
				case OfflineTaskKinds.Status:
					if (a.Status is not (TaskStatuses.Done or TaskStatuses.InProgress)) return ("حالة غير مسموحة من الجهاز.", "That status cannot be set from the phone.");
					break;
				case OfflineTaskKinds.Comment:
					if (string.IsNullOrWhiteSpace(a.Body)) return ("التعليق فارغ.", "The comment is empty.");
					if (a.Body.Trim().Length > MaxBody) return ("التعليق أطول من 4000 حرف.", "The comment is longer than 4000 characters.");
					break;
				case OfflineTaskKinds.Timer:
					if (a.StartedAt == null || a.EndedAt == null || a.EndedAt <= a.StartedAt) return ("وقت المؤقت غير صحيح.", "The timer's period is not valid.");
					break;
				case OfflineTaskKinds.SubTask:
				case OfflineTaskKinds.Create:
					var t = (a.Title ?? "").Trim();
					if (t.Length == 0) return ("اكتب عنوان المهمة.", "Write the task title.");
					if (t.Length > 250) return ("العنوان أطول من 250 حرفًا.", "The title is longer than 250 characters.");
					if (a.Kind == OfflineTaskKinds.Create && (a.Body?.Length ?? 0) > 2000) return ("الملاحظة أطول من 2000 حرف.", "The note is longer than 2000 characters.");
					break;
			}
			return null;
		}

		private async Task<(bool ok, string? ar, string? en, long? id)> RunAsync(BusinessContext me, OfflineTaskAction a, TaskItem? task, DateTime deviceAt, DateTime? baseAt, DateTime now, CancellationToken ct)
		{
			int co = me.CompanyId, myId = me.EmployeeId!.Value;
			switch (a.Kind)
			{
				case OfflineTaskKinds.Status:
				{
					string before = task!.Status;
					var (ok, err) = await _tasks.ChangeStatusAsync(co, task.ID, a.Status!, myId);
					if (!ok) return (false, "لا يمكن هذا الانتقال للحالة.", "That status change is not allowed." + (err != null ? " (" + err + ")" : ""), null);
					if (before != a.Status)
					{
						// The real moment, not the moment the network came back. Same tracked row ChangeStatusAsync saved.
						var row = await _db.TaskItems.FirstAsync(t => t.ID == task.ID && t.CompanyId == co, ct);
						if (a.Status == TaskStatuses.Done) row.CompletedAt = deviceAt;
						if (a.Status == TaskStatuses.InProgress && before == TaskStatuses.New) row.StartedAt = deviceAt;
						await _db.SaveChangesAsync(ct);
					}
					return (true, null, null, task.ID);
				}
				case OfflineTaskKinds.Comment:
				{
					var comments = _sp.GetService(typeof(ICommCommentService)) as ICommCommentService;
					if (comments == null) return (false, "منصة التعليقات غير متاحة.", "Comments are not available.", null);
					var dto = await comments.AddAsync(me, new CommCommentRequest
					{
						Entity = new CommEntityRef(CrossBuy.BL.TasksCalendar.TaskCalendarEntityCodes.Task, task!.ID),
						ThreadKind = CommThreadKind.Discussion, ThreadKey = "", Body = a.Body!.Trim(),
					}, ct);
					return (true, null, null, dto.CommentId);
				}
				case OfflineTaskKinds.Timer:
				{
					var s = Bound(a.StartedAt, baseAt, now);
					var e = Bound(a.EndedAt, baseAt, now);
					var (ok, err, id) = await _timesheet.AddTimedAsync(co, task!.ID, myId, s, e);
					return ok ? (true, null, null, id) : (false, err == "This period overlaps time already logged" ? "هذا الوقت يتداخل مع وقت مسجّل من قبل." : "تعذّر تسجيل وقت المؤقت.", err, null);
				}
				case OfflineTaskKinds.TimerStop:
				{
					var (ok, err) = await _timesheet.StopAtAsync(co, myId, task!.ID, deviceAt);
					return ok ? (true, null, null, task.ID) : (false, "لا يوجد مؤقت يعمل على هذه المهمة.", err, null);
				}
				case OfflineTaskKinds.SubTask:
				{
					var r = await _relations.AddSubTaskAsync(co, task!.ID, new SubTaskInput
					{ Title = a.Title!.Trim(), AssigneeEmployeeId = task.AssigneeEmployeeId > 0 ? task.AssigneeEmployeeId : myId, DueDate = a.Due, Priority = a.Priority }, myId, ct);
					if (!r.Ok) { var first = r.Errors.Values.First(); return (false, first.Ar, first.En, null); }
					return (true, null, null, r.Id);
				}
				case OfflineTaskKinds.Create:
				{
					var (ok, err, id) = await _tasks.SaveAsync(co, new TaskSaveInput
					{
						Title = a.Title!.Trim(), AssigneeEmployeeId = myId, DueDate = a.Due, Priority = a.Priority ?? "Normal",
						Description = string.IsNullOrWhiteSpace(a.Body) ? null : a.Body.Trim(),
					}, myId);
					return ok ? (true, null, null, id) : (false, err ?? "تعذّر الحفظ.", err ?? "Could not save.", null);
				}
			}
			return (false, "إجراء غير معروف.", "Unknown action.", null);
		}
	}
}
