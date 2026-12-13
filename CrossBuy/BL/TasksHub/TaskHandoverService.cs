using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// HANDOVER OF A LONG-RUNNING TASK — docs/CrossBuy_Tasks_Hub_Design.md section 4b (owner, 2026-12-09).
	//
	//   Request  → the holder, or a supervisor of the task (the controller passes `actorSupervises`, the
	//              answer of TasksAccessService for Reassign), names a receiver and writes a note.
	//   Accept   → ONLY the receiver. The task moves to them atomically, and only if it is still with the
	//              person it was offered from: a task that changed hands meanwhile is not silently taken.
	//   Decline  → ONLY the receiver, with a reason. The task never moved.
	//   Withdraw → the requester or the holder, while it is still pending.
	//
	// Until acceptance the task stays with its holder: nobody ever holds work they did not agree to.
	// One pending handover per task: checked here AND by the filtered unique index of slice 002.
	// ==========================================================================================

	/// The ONE rule for "which tasks are offered to this employee in a pending handover". The list predicate
	/// (TaskScopeQuery via TaskReadAuthorizer) and the per-task check (TasksAccessService) both read it.
	public static class TaskHandoverAccess
	{
		// SELF-SUFFICIENT on company: the TASK's own CompanyId is required as well as the handover row's.
		// TaskItem carries no global company filter, so this read IS the company gate for this branch; it must
		// not rely on the writer having kept the two equal (a later data fix or second writer could drift).
		public static IQueryable<int> PendingTaskIdsFor(CrossDbContext db, int companyId, int employeeId) =>
			db.TaskHandovers.AsNoTracking()
				.Where(h => h.CompanyId == companyId && h.ToEmployeeId == employeeId && h.Status == TaskHandoverStatuses.Pending)
				.Join(db.TaskItems.AsNoTracking().Where(t => t.CompanyId == companyId), h => h.TaskId, t => t.ID, (h, t) => t.ID);
	}

	public sealed class TaskHandoverRequest
	{
		public int TaskId { get; set; }
		public int ToEmployeeId { get; set; }
		public string? Note { get; set; }
		public int? RemainingMinutes { get; set; }
	}

	public sealed class TaskHandoverResult
	{
		public bool Ok => Errors.Count == 0;
		public int HandoverId { get; init; }
		/// field → (Arabic, English). Fields: toEmployeeId, note, remainingMinutes, reason, form.
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
		internal static TaskHandoverResult Fail(string field, string ar, string en)
		{ var r = new TaskHandoverResult(); r.Errors[field] = (ar, en); return r; }
	}

	public sealed record TaskHandoverView(int Id, int TaskId, string TaskTitle, int FromEmployeeId, int ToEmployeeId,
		int RequestedByEmployeeId, string Note, int? RemainingMinutes, string Status, DateTime RequestedAt,
		DateTime? DecidedAt, string? DecisionReason);

	public interface ITaskHandoverService
	{
		Task<TaskHandoverResult> RequestAsync(int companyId, TaskHandoverRequest input, int actorEmployeeId, bool actorSupervises, CancellationToken ct = default);
		Task<TaskHandoverResult> AcceptAsync(int companyId, int handoverId, int actorEmployeeId, CancellationToken ct = default);
		Task<TaskHandoverResult> DeclineAsync(int companyId, int handoverId, int actorEmployeeId, string? reason, CancellationToken ct = default);
		Task<TaskHandoverResult> WithdrawAsync(int companyId, int handoverId, int actorEmployeeId, CancellationToken ct = default);
		/// Pending handovers offered TO this employee, newest first (at most 50).
		Task<IReadOnlyList<TaskHandoverView>> IncomingAsync(int companyId, int employeeId, CancellationToken ct = default);
		/// Every handover of one task, newest first. The CALLER must already hold Read on the task.
		Task<IReadOnlyList<TaskHandoverView>> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default);
	}

	public sealed class TaskHandoverService : ITaskHandoverService
	{
		public const int NoteMin = 10, NoteMax = 2000, ReasonMax = 500;
		public const int RemainingMax = 60 * 24 * 365;
		private readonly CrossDbContext _db;
		private readonly IBusinessEventService _events;
		private readonly ITaskNotificationService? _notify;
		private readonly Func<DateTime> _now;

		public TaskHandoverService(CrossDbContext db, IBusinessEventService events, ITaskNotificationService? notify = null)
			: this(db, events, notify, () => DateTime.UtcNow) { }
		public TaskHandoverService(CrossDbContext db, IBusinessEventService events, ITaskNotificationService? notify, Func<DateTime> utcNow)
		{ _db = db; _events = events; _notify = notify; _now = utcNow; }

		public async Task<TaskHandoverResult> RequestAsync(int companyId, TaskHandoverRequest input, int actorEmployeeId, bool actorSupervises, CancellationToken ct = default)
		{
			if (companyId <= 0 || actorEmployeeId <= 0) return TaskHandoverResult.Fail("form", "لم تُحدَّد الشركة أو الموظف.", "The company or employee is not resolved.");
			var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == input.TaskId && t.CompanyId == companyId, ct);
			if (task == null) return TaskHandoverResult.Fail("form", "المهمة غير موجودة.", "The task does not exist.");
			if (task.Status == TaskStatuses.Done) return TaskHandoverResult.Fail("form", "لا تُسلَّم مهمة مكتملة.", "A completed task cannot be handed over.");
			if (task.AssigneeEmployeeId <= 0) return TaskHandoverResult.Fail("form", "المهمة في طابور فريق ولا يحملها أحد؛ تُستلَم ولا تُسلَّم.", "The task waits in a team queue with no holder; it is claimed, not handed over.");
			if (task.AssigneeEmployeeId != actorEmployeeId && !actorSupervises)
				return TaskHandoverResult.Fail("form", "يسلّم المهمةَ حاملُها أو من يشرف عليها فقط.", "Only the holder of the task or a supervisor of it can hand it over.");

			var r = new TaskHandoverResult();
			string note = (input.Note ?? "").Trim();
			if (note.Length < NoteMin) r.Errors["note"] = ($"اكتب ملاحظة التسليم ({NoteMin} أحرف على الأقل): ما أُنجز، وما بقي، وأين تجد ما تحتاج.", $"Write the handover note (at least {NoteMin} characters): what is done, what remains, where things are.");
			else if (note.Length > NoteMax) r.Errors["note"] = ($"الملاحظة أطول من {NoteMax} حرف.", $"The note is longer than {NoteMax} characters.");
			if (input.RemainingMinutes is int rem && (rem < 0 || rem > RemainingMax))
				r.Errors["remainingMinutes"] = ("الوقت المتبقي غير صالح.", "The remaining time is not valid.");
			if (input.ToEmployeeId <= 0) r.Errors["toEmployeeId"] = ("اختر من سيستلم المهمة.", "Choose who will receive the task.");
			else if (input.ToEmployeeId == task.AssigneeEmployeeId) r.Errors["toEmployeeId"] = ("هذا الموظف يحمل المهمة بالفعل.", "This employee already holds the task.");
			else if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == input.ToEmployeeId && e.EmpCompanyID == companyId && e.IsActive, ct))
				r.Errors["toEmployeeId"] = ("المستلم ليس موظفًا نشطًا في هذه الشركة.", "The receiver is not an active employee of this company.");
			if (await _db.TaskHandovers.AsNoTracking().AnyAsync(h => h.TaskId == task.ID && h.CompanyId == companyId && h.Status == TaskHandoverStatuses.Pending, ct))
				r.Errors["form"] = ("للمهمة طلب تسليم قائم؛ يُبتّ فيه أو يُسحب أولًا.", "This task already has a pending handover; it must be decided or withdrawn first.");
			if (!r.Ok) return r;

			var row = new TaskHandover
			{
				CompanyId = companyId, TaskId = task.ID, FromEmployeeId = task.AssigneeEmployeeId, ToEmployeeId = input.ToEmployeeId,
				RequestedByEmployeeId = actorEmployeeId, Note = note, RemainingMinutes = input.RemainingMinutes,
				Status = TaskHandoverStatuses.Pending, RequestedAt = _now(),
			};
			var correlation = Guid.NewGuid();
			try
			{
				await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
				_db.TaskHandovers.Add(row);
				await _db.SaveChangesAsync(ct);
				await RecordAsync(task, TaskEvents.HandoverRequested, actorEmployeeId, correlation, $"requested:{row.ID}", new
				{
					title = task.Title, handoverId = row.ID, previousAssigneeId = row.FromEmployeeId, newAssigneeId = row.ToEmployeeId, sourceModule = "Tasks"
				}, ct);
				await tx.CommitAsync();
			}
			catch (DbUpdateException)
			{
				// The filtered unique index: another request for this task won the race.
				_db.ChangeTracker.Clear();
				return TaskHandoverResult.Fail("form", "للمهمة طلب تسليم قائم؛ يُبتّ فيه أو يُسحب أولًا.", "This task already has a pending handover; it must be decided or withdrawn first.");
			}
			if (_notify != null) await _notify.TaskHandoverAsync(row.ID, TaskNotificationKinds.HandoverRequested, actorEmployeeId, correlation, ct);
			return new TaskHandoverResult { HandoverId = row.ID };
		}

		public async Task<TaskHandoverResult> AcceptAsync(int companyId, int handoverId, int actorEmployeeId, CancellationToken ct = default)
		{
			var h = await PendingForReceiverAsync(companyId, handoverId, actorEmployeeId, ct);
			if (h.Error != null) return h.Error;
			var row = h.Row!;
			var now = _now();
			var correlation = Guid.NewGuid();
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				// ATOMIC on both rows. The handover is decided only if STILL pending; the task moves only if it
				// is STILL with the person it was offered from. Either miss = nothing changes.
				int decided = await _db.TaskHandovers
					.Where(x => x.ID == row.ID && x.CompanyId == companyId && x.Status == TaskHandoverStatuses.Pending)
					.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, TaskHandoverStatuses.Accepted)
						.SetProperty(x => x.DecidedAt, now).SetProperty(x => x.DecidedByEmployeeId, actorEmployeeId), ct);
				if (decided != 1) return TaskHandoverResult.Fail("form", "لم يعد طلب التسليم قائمًا.", "The handover is no longer pending.");
				int moved = await _db.TaskItems
					.Where(t => t.ID == row.TaskId && t.CompanyId == companyId && t.AssigneeEmployeeId == row.FromEmployeeId && t.Status != TaskStatuses.Done)
					.ExecuteUpdateAsync(u => u.SetProperty(t => t.AssigneeEmployeeId, row.ToEmployeeId), ct);
				if (moved != 1)
				{
					await tx.RollbackAsync();
					return TaskHandoverResult.Fail("form", "تغيّر حامل المهمة أو اكتملت منذ طلب التسليم؛ اطلب من المرسل طلبًا جديدًا.", "The task changed hands or was completed since the request; ask the sender for a new one.");
				}
				var task = await _db.TaskItems.AsNoTracking().FirstAsync(t => t.ID == row.TaskId, ct);
				await RecordAsync(task, TaskEvents.HandoverAccepted, actorEmployeeId, correlation, $"accepted:{row.ID}", new
				{
					title = task.Title, handoverId = row.ID, previousAssigneeId = row.FromEmployeeId, newAssigneeId = row.ToEmployeeId, sourceModule = "Tasks"
				}, ct);
				await tx.CommitAsync();
			}
			if (_notify != null) await _notify.TaskHandoverAsync(row.ID, TaskNotificationKinds.HandoverAccepted, actorEmployeeId, correlation, ct);
			return new TaskHandoverResult { HandoverId = row.ID };
		}

		public async Task<TaskHandoverResult> DeclineAsync(int companyId, int handoverId, int actorEmployeeId, string? reason, CancellationToken ct = default)
		{
			string why = (reason ?? "").Trim();
			if (why.Length == 0) return TaskHandoverResult.Fail("reason", "اكتب سبب الاعتذار؛ يراه المرسل.", "Write the reason for declining; the sender will see it.");
			if (why.Length > ReasonMax) return TaskHandoverResult.Fail("reason", $"السبب أطول من {ReasonMax} حرف.", $"The reason is longer than {ReasonMax} characters.");
			var h = await PendingForReceiverAsync(companyId, handoverId, actorEmployeeId, ct);
			if (h.Error != null) return h.Error;
			return await DecideAsync(companyId, h.Row!, TaskHandoverStatuses.Declined, TaskEvents.HandoverDeclined, TaskNotificationKinds.HandoverDeclined, actorEmployeeId, why, ct);
		}

		public async Task<TaskHandoverResult> WithdrawAsync(int companyId, int handoverId, int actorEmployeeId, CancellationToken ct = default)
		{
			var row = await _db.TaskHandovers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == handoverId && x.CompanyId == companyId, ct);
			if (row == null || row.Status != TaskHandoverStatuses.Pending) return TaskHandoverResult.Fail("form", "لم يعد طلب التسليم قائمًا.", "The handover is no longer pending.");
			if (actorEmployeeId != row.RequestedByEmployeeId && actorEmployeeId != row.FromEmployeeId)
				return TaskHandoverResult.Fail("form", "يسحب الطلبَ من أرسله أو حاملُ المهمة فقط.", "Only the requester or the holder can withdraw it.");
			return await DecideAsync(companyId, row, TaskHandoverStatuses.Withdrawn, TaskEvents.HandoverWithdrawn, TaskNotificationKinds.HandoverWithdrawn, actorEmployeeId, null, ct);
		}

		private async Task<TaskHandoverResult> DecideAsync(int companyId, TaskHandover row, string status, string eventType, string kind, int actorEmployeeId, string? reason, CancellationToken ct)
		{
			var now = _now();
			var correlation = Guid.NewGuid();
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				int decided = await _db.TaskHandovers
					.Where(x => x.ID == row.ID && x.CompanyId == companyId && x.Status == TaskHandoverStatuses.Pending)
					.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, status).SetProperty(x => x.DecidedAt, now)
						.SetProperty(x => x.DecidedByEmployeeId, actorEmployeeId).SetProperty(x => x.DecisionReason, reason), ct);
				if (decided != 1) return TaskHandoverResult.Fail("form", "لم يعد طلب التسليم قائمًا.", "The handover is no longer pending.");
				var task = await _db.TaskItems.AsNoTracking().FirstAsync(t => t.ID == row.TaskId, ct);
				await RecordAsync(task, eventType, actorEmployeeId, correlation, $"{status.ToLowerInvariant()}:{row.ID}", new
				{
					title = task.Title, handoverId = row.ID, previousAssigneeId = row.FromEmployeeId, newAssigneeId = row.ToEmployeeId, sourceModule = "Tasks"
				}, ct);
				await tx.CommitAsync();
			}
			if (_notify != null) await _notify.TaskHandoverAsync(row.ID, kind, actorEmployeeId, correlation, ct);
			return new TaskHandoverResult { HandoverId = row.ID };
		}

		private async Task<(TaskHandover? Row, TaskHandoverResult? Error)> PendingForReceiverAsync(int companyId, int handoverId, int actorEmployeeId, CancellationToken ct)
		{
			var row = await _db.TaskHandovers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == handoverId && x.CompanyId == companyId, ct);
			// Absent, another company's and not-yours answer alike: ids cannot be probed.
			if (row == null || row.ToEmployeeId != actorEmployeeId)
				return (null, TaskHandoverResult.Fail("form", "طلب التسليم غير موجود.", "The handover does not exist."));
			if (row.Status != TaskHandoverStatuses.Pending)
				return (null, TaskHandoverResult.Fail("form", "لم يعد طلب التسليم قائمًا.", "The handover is no longer pending."));
			return (row, null);
		}

		public async Task<IReadOnlyList<TaskHandoverView>> IncomingAsync(int companyId, int employeeId, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return Array.Empty<TaskHandoverView>();
			return await Views(_db.TaskHandovers.AsNoTracking()
				.Where(h => h.CompanyId == companyId && h.ToEmployeeId == employeeId && h.Status == TaskHandoverStatuses.Pending))
				.Take(50).ToListAsync(ct);
		}

		public async Task<IReadOnlyList<TaskHandoverView>> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default)
		{
			if (companyId <= 0 || taskId <= 0) return Array.Empty<TaskHandoverView>();
			return await Views(_db.TaskHandovers.AsNoTracking().Where(h => h.CompanyId == companyId && h.TaskId == taskId)).Take(100).ToListAsync(ct);
		}

		private IQueryable<TaskHandoverView> Views(IQueryable<TaskHandover> q) =>
			q.OrderByDescending(h => h.RequestedAt)
				.Join(_db.TaskItems.AsNoTracking(), h => new { Id = h.TaskId, Co = h.CompanyId }, t => new { Id = t.ID, Co = t.CompanyId },
					(h, t) => new TaskHandoverView(h.ID, h.TaskId, t.Title, h.FromEmployeeId, h.ToEmployeeId, h.RequestedByEmployeeId,
						h.Note, h.RemainingMinutes, h.Status, h.RequestedAt, h.DecidedAt, h.DecisionReason));

		private Task<long> RecordAsync(TaskItem task, string eventType, int actorEmployeeId, Guid correlation, string occurrence, object payload, CancellationToken ct) =>
			_events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = TaskCalendarEntityCodes.Task,
				EntityId = task.ID,
				EventType = eventType,
				Payload = payload,
				PayloadVersion = 1,
				Visibility = BusinessEventVisibility.Internal,
				CorrelationId = correlation,
				CompanyIdOverride = task.CompanyId,
				ActorEmployeeIdOverride = actorEmployeeId,
				OccurredAt = _now(),
				DedupKey = $"{eventType}:{task.CompanyId}:{task.ID}:{occurrence}"
			}, ct);
	}
}
