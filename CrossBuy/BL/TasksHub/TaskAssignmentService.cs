using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// TEAM MEMBERSHIP — the ONE rule for "which teams is this employee in".
	//
	// The list predicate (TaskScopeQuery, via TaskReadAuthorizer) and the per-task check
	// (TasksAccessService.CanAsync) both read it from here, so they cannot drift apart. A member is
	// someone with a TaskTeamMembers row OR the team's LeadEmployeeId. Only active teams of the SAME
	// company count. A team from another company never matches, even if an id collides.
	// ==========================================================================================
	public static class TaskTeamMembership
	{
		public static IQueryable<int> TeamIdsOf(CrossDbContext db, int companyId, int employeeId) =>
			db.TaskTeams.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.IsActive
					&& (t.LeadEmployeeId == employeeId
						|| db.TaskTeamMembers.Any(m => m.TeamId == t.ID && m.CompanyId == companyId && m.EmployeeId == employeeId)))
				.Select(t => t.ID);

		public static Task<bool> LeadsAsync(CrossDbContext db, int companyId, int teamId, int employeeId, CancellationToken ct = default) =>
			db.TaskTeams.AsNoTracking().AnyAsync(t => t.ID == teamId && t.CompanyId == companyId && t.IsActive
				&& (t.LeadEmployeeId == employeeId
					|| db.TaskTeamMembers.Any(m => m.TeamId == t.ID && m.CompanyId == companyId && m.EmployeeId == employeeId && m.IsLead)), ct);
	}

	public sealed class TaskAssignmentResult
	{
		public bool Ok { get; init; }
		public string? ErrorAr { get; init; }
		public string? ErrorEn { get; init; }
		// The person the task ended up with. 0 = waiting in the team queue.
		public int AssigneeEmployeeId { get; init; }
		public string? Mode { get; init; }

		public static TaskAssignmentResult Fail(string ar, string en) => new() { Ok = false, ErrorAr = ar, ErrorEn = en };
	}

	public interface ITaskAssignmentService
	{
		/// Hand a task to a team. Team mode None leaves it in the team queue; RoundRobin and LeastLoad
		/// pick a member at once, trying members who are online first. The CALLER must already hold
		/// Assign on the task: the controller asks TasksAccessService before calling this.
		Task<TaskAssignmentResult> AssignToTeamAsync(int companyId, int taskId, int teamId, int actorEmployeeId, CancellationToken ct = default);

		/// A team member takes a queued task. Allowed only while the task waits in a queue (no person yet)
		/// and only for a member of THAT team. The check is here, on the row, not in the caller.
		Task<TaskAssignmentResult> ClaimAsync(int companyId, int taskId, int employeeId, CancellationToken ct = default);

		/// Pick a member of a team by its mode. Null when the team has no eligible member or its mode is
		/// None. Exposed so a projection can route a new task without first saving it unassigned.
		Task<int?> PickMemberAsync(int companyId, int teamId, CancellationToken ct = default);

		/// The same pick with the team's mode replaced: the queue sweep hands out a task that waited too
		/// long by turns even when the team chose None (claim by hand). Null mode = the team's own.
		Task<int?> PickMemberAsync(int companyId, int teamId, string? modeOverride, CancellationToken ct = default);

		/// The same pick for a task of a known type: mode Skill (§10.10) routes by TaskSkillRouting; the other
		/// modes ignore the type.
		Task<int?> PickMemberAsync(int companyId, int teamId, string? modeOverride, string? taskTypeCode, CancellationToken ct = default);
	}

	public sealed class TaskAssignmentService : ITaskAssignmentService
	{
		private readonly CrossDbContext _db;
		private readonly IBusinessEventService _events;
		private readonly ITaskNotificationService? _notify;
		// Presence, as a seam: production reads ChatHub's live connection map. Tests pass their own.
		private readonly Func<int, bool> _isOnline;

		public TaskAssignmentService(CrossDbContext db, IBusinessEventService events, ITaskNotificationService? notify = null)
			: this(db, events, notify, CrossBuy.Hubs.ChatHub.IsOnline) { }

		public TaskAssignmentService(CrossDbContext db, IBusinessEventService events, ITaskNotificationService? notify, Func<int, bool> isOnline)
		{ _db = db; _events = events; _notify = notify; _isOnline = isOnline; }

		public async Task<TaskAssignmentResult> AssignToTeamAsync(int companyId, int taskId, int teamId, int actorEmployeeId, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskAssignmentResult.Fail("لم تُحدَّد الشركة.", "The company is not resolved.");
			var task = await _db.TaskItems.FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId, ct);
			if (task == null) return TaskAssignmentResult.Fail("المهمة غير موجودة.", "The task does not exist.");
			if (task.Status == TaskStatuses.Done) return TaskAssignmentResult.Fail("لا يمكن إسناد مهمة مكتملة.", "A completed task cannot be assigned.");

			var team = await _db.TaskTeams.FirstOrDefaultAsync(t => t.ID == teamId && t.CompanyId == companyId && t.IsActive, ct);
			if (team == null) return TaskAssignmentResult.Fail("الفريق غير موجود أو غير نشط.", "The team does not exist or is inactive.");

			int previousAssignee = task.AssigneeEmployeeId;
			int? picked = await PickMemberAsync(companyId, teamId, null, task.TaskTypeCode, ct);
			string mode = picked is > 0 ? team.AutoAssignMode : TaskTeamAssignModes.None;

			task.AssigneeTeamId = teamId;
			task.AssigneeEmployeeId = picked ?? 0;
			if (picked is > 0) team.LastAssignedEmployeeId = picked;

			var correlation = Guid.NewGuid();
			var now = TaskCalendarTime.UtcNow();
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				await _db.SaveChangesAsync(ct);
				await RecordAsync(task, TaskEvents.AssignedToTeam, actorEmployeeId, correlation, $"team:{teamId}:{Stamp(now)}", new
				{
					title = task.Title,
					newTeamId = teamId,
					previousAssigneeId = previousAssignee > 0 ? previousAssignee : (int?)null,
					newAssigneeId = picked,
					assignMode = mode,
					sourceModule = "Tasks"
				}, ct);
				if (picked is > 0)
					await RecordAsync(task, TaskEvents.Assigned, actorEmployeeId, correlation, $"assigned:{picked}:{Stamp(now)}", new
					{
						newAssigneeId = picked,
						newTeamId = teamId,
						assignMode = mode,
						newDueAt = task.DueDate,
						sourceModule = "Tasks"
					}, ct);
				await tx.CommitAsync();
			}

			// After commit and best-effort, like every other task notification.
			if (_notify != null)
			{
				if (picked is > 0) await _notify.TaskAssignedAsync(task.ID, actorEmployeeId, correlation, ct);
				else await _notify.TaskQueuedForTeamAsync(task.ID, actorEmployeeId, correlation, ct);
			}

			return new TaskAssignmentResult { Ok = true, AssigneeEmployeeId = picked ?? 0, Mode = mode };
		}

		public async Task<TaskAssignmentResult> ClaimAsync(int companyId, int taskId, int employeeId, CancellationToken ct = default)
		{
			if (companyId <= 0 || employeeId <= 0) return TaskAssignmentResult.Fail("لم تُحدَّد الشركة أو الموظف.", "The company or employee is not resolved.");
			var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == taskId && t.CompanyId == companyId, ct);
			if (task == null || task.AssigneeTeamId is not int teamId)
				return TaskAssignmentResult.Fail("هذه المهمة ليست في طابور فريق.", "This task is not in a team queue.");
			if (task.AssigneeEmployeeId > 0)
				return TaskAssignmentResult.Fail("استلم أحد الزملاء هذه المهمة بالفعل.", "A colleague has already taken this task.");
			if (task.Status == TaskStatuses.Done)
				return TaskAssignmentResult.Fail("المهمة مكتملة.", "The task is already completed.");
			bool member = await TaskTeamMembership.TeamIdsOf(_db, companyId, employeeId).AnyAsync(id => id == teamId, ct);
			if (!member) return TaskAssignmentResult.Fail("لست عضوًا في فريق هذه المهمة.", "You are not a member of this task's team.");

			// ATOMIC: the row is taken only if it is STILL unclaimed. Two members pressing Claim at the same
			// moment both read "unassigned"; exactly one UPDATE matches, the other gets 0 rows and a clear
			// refusal. A read-then-save here would let the second claim silently overwrite the first.
			var correlation = Guid.NewGuid();
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				int taken = await _db.TaskItems
					.Where(t => t.ID == taskId && t.CompanyId == companyId && t.AssigneeTeamId == teamId && t.AssigneeEmployeeId == 0)
					.ExecuteUpdateAsync(u => u.SetProperty(t => t.AssigneeEmployeeId, employeeId), ct);
				if (taken != 1)
					return TaskAssignmentResult.Fail("استلم أحد الزملاء هذه المهمة بالفعل.", "A colleague has already taken this task.");
				task.AssigneeEmployeeId = employeeId;
				// The dedup key is per task: a task can be claimed once.
				await RecordAsync(task, TaskEvents.Claimed, employeeId, correlation, "claimed", new
				{
					title = task.Title,
					newAssigneeId = employeeId,
					newTeamId = teamId,
					assignMode = "Claim",
					sourceModule = "Tasks"
				}, ct);
				await tx.CommitAsync();
			}
			return new TaskAssignmentResult { Ok = true, AssigneeEmployeeId = employeeId, Mode = "Claim" };
		}

		public Task<int?> PickMemberAsync(int companyId, int teamId, CancellationToken ct = default) =>
			PickMemberAsync(companyId, teamId, null, ct);

		public Task<int?> PickMemberAsync(int companyId, int teamId, string? modeOverride, CancellationToken ct = default) =>
			PickMemberAsync(companyId, teamId, modeOverride, null, ct);

		public async Task<int?> PickMemberAsync(int companyId, int teamId, string? modeOverride, string? taskTypeCode, CancellationToken ct = default)
		{
			var team = await _db.TaskTeams.AsNoTracking().FirstOrDefaultAsync(t => t.ID == teamId && t.CompanyId == companyId && t.IsActive, ct);
			if (team == null) return null;
			string mode = TaskTeamAssignModes.IsKnown(modeOverride) ? modeOverride! : team.AutoAssignMode;
			if (mode == TaskTeamAssignModes.None) return null;

			// Members of THIS company's team who are active employees of the same company. The lead is
			// not auto-picked unless they are also a member row: leading a team is not volunteering for
			// every task in its queue.
			var members = await _db.TaskTeamMembers.AsNoTracking()
				.Where(m => m.TeamId == teamId && m.CompanyId == companyId)
				.Join(_db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive),
					m => m.EmployeeId, e => e.ID, (m, e) => m.EmployeeId)
				.Distinct().OrderBy(id => id).ToListAsync(ct);
			if (members.Count == 0) return null;
			// The team's cap on open work (slice 006): a full member is skipped by every mode; all full = the task waits.
			members = await TaskTeamCapacity.FreeMembersAsync(_db, companyId, team.MaxOpenPerMember, members, ct);
			if (members.Count == 0) return null;

			// «حسب المهارة»: qualification first, then online, load, experience (TaskSkillRouting, one rule for every path).
			if (mode == TaskTeamAssignModes.Skill)
				return await TaskSkillRouting.PickAsync(_db, companyId, taskTypeCode, members, _isOnline, ct);

			// Online first (house rule). If nobody is online, everyone is eligible: a queue that stalls
			// because nobody is connected at 3 a.m. is worse than a task that waits in someone's list.
			var online = members.Where(_isOnline).ToList();
			var pool = online.Count > 0 ? online : members;

			if (mode == TaskTeamAssignModes.LeastLoad)
			{
				var load = await _db.TaskItems.AsNoTracking()
					.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && pool.Contains(t.AssigneeEmployeeId))
					.GroupBy(t => t.AssigneeEmployeeId)
					.Select(g => new { Id = g.Key, N = g.Count() })
					.ToDictionaryAsync(x => x.Id, x => x.N, ct);
				return pool.OrderBy(id => load.TryGetValue(id, out var n) ? n : 0).ThenBy(id => id).First();
			}

			// RoundRobin: the next member after the last one picked, wrapping around.
			int last = team.LastAssignedEmployeeId ?? 0;
			return pool.FirstOrDefault(id => id > last) is int next && next > 0 ? next : pool[0];
		}

		private Task<long> RecordAsync(TaskItem task, string eventType, int? actorEmployeeId, Guid correlation, string occurrence, object payload, CancellationToken ct) =>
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
				OccurredAt = TaskCalendarTime.UtcNow(),
				DedupKey = $"{eventType}:{task.CompanyId}:{task.ID}:{occurrence}"
			}, ct);

		private static string Stamp(DateTime utc) => utc.ToString("yyyyMMddHHmmssfff");
	}

	/// Tasks hub §10.12 (slice 006): a team's cap on each member's OPEN work (ServiceNow AWA "capacity"). One rule for
	/// every hand-out path — manual hand-to-team, the queue sweep, and a system task routed by skill on arrival.
	public static class TaskTeamCapacity
	{
		/// The members still under the cap, in the given order. No cap = all of them. Open = not Done, in this company.
		public static async Task<List<int>> FreeMembersAsync(CrossDbContext db, int companyId, int? maxOpenPerMember, List<int> members, CancellationToken ct)
		{
			if (maxOpenPerMember is not int cap || cap <= 0 || members.Count == 0) return members;
			var open = await db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && members.Contains(t.AssigneeEmployeeId))
				.GroupBy(t => t.AssigneeEmployeeId)
				.Select(g => new { Id = g.Key, N = g.Count() })
				.ToDictionaryAsync(x => x.Id, x => x.N, ct);
			return members.Where(m => open.GetValueOrDefault(m) < cap).ToList();
		}
	}
}
