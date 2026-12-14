using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// QUEUE SWEEP — a task nobody takes does not wait forever (docs/CrossBuy_Tasks_Hub_Design.md §9.24).
	//
	// Two steps, run hourly by TaskEscalationHostedService for each company:
	//
	//   1. ADOPT. A typed task with nobody and NO team (a rule created it before its type had a team)
	//      joins the team that now handles its type (TaskTypes.DefaultTeamId, set on /Tasks/Teams).
	//      The team is told, exactly as when a rule queues a task, and its day starts now.
	//
	//   2. HAND OUT. A task that has waited in a team queue for WaitHours with nobody claiming it goes
	//      to a member BY TURNS (online first, the same picker the team uses). A team whose mode is
	//      None (claim by hand) is handed out by turns too: it had its day to claim. A team with no
	//      member gives it to its lead. A team with neither is counted and left — never guessed.
	//
	// "Waited since" is the LATER of the task's creation and its last Task.AssignedToTeam event, so a
	// task moved to another team gets a full day there. Both steps change a row only through a guarded
	// UPDATE (still nobody, still that team): a member who claims it in the same second wins, and the
	// sweep moves on. One task per transaction; the event inside it, the notification after commit.
	// ==========================================================================================

	public sealed class TaskQueueSweepResult
	{
		public int CompanyId { get; init; }
		/// Teamless typed tasks that joined their type's team queue.
		public int Adopted { get; init; }
		/// Queue tasks handed to a member by turns.
		public int Distributed { get; init; }
		/// Queue tasks handed to the team lead because the team has no eligible member.
		public int ToLead { get; init; }
		/// Waited too long, but the team has no member and no lead: left in the queue.
		public int NoTaker { get; init; }
		/// Changed without a business event because no BusinessContext resolved in the worker scope.
		public int EventsSkippedNoContext { get; init; }
	}

	public interface ITaskQueueSweepService
	{
		Task<TaskQueueSweepResult> SweepAsync(int companyId, CancellationToken ct = default);

		/// «وزّع الطابور الآن»: a manager hands out everything waiting in ONE team's queue at once, by turns
		/// (or to the lead), without the day's wait. The CALLER must hold Tasks.Manage.
		Task<TaskQueueSweepResult> DistributeTeamNowAsync(int companyId, int teamId, int actorEmployeeId, CancellationToken ct = default);
	}

	public sealed class TaskQueueSweepService : ITaskQueueSweepService
	{
		public const int DefaultWaitHours = 24;
		/// How long a queue task may wait unclaimed before it is handed out: config Tasks:QueueSweep:WaitHours
		/// (whole hours, 1..720), else a day.
		public int WaitHours =>
			int.TryParse(_config?["Tasks:QueueSweep:WaitHours"], out var h) && h >= 1 && h <= 720 ? h : DefaultWaitHours;
		public const int MaxPerSweep = 200;
		public const string ModeQueueTimeout = "QueueTimeout";
		public const string ModeQueueTimeoutLead = "QueueTimeoutLead";
		public const string ModeTypeDefault = "TypeDefault";
		public const string ModeQueueNow = "QueueNow";
		public const string ModeQueueNowLead = "QueueNowLead";
		/// Every system pick from a queue starts with this, for the report's «وزّعها النظام».
		public const string ModeQueuePrefix = "Queue";

		private readonly CrossDbContext _db;
		private readonly ITaskAssignmentService _assign;
		private readonly IBusinessEventService _events;
		private readonly ITaskNotificationService? _notify;
		private readonly IBusinessContextAccessor? _contexts;
		private readonly Func<DateTime> _clock;
		private readonly Microsoft.Extensions.Configuration.IConfiguration? _config;

		public TaskQueueSweepService(CrossDbContext db, ITaskAssignmentService assign, IBusinessEventService events,
			ITaskNotificationService? notify = null, IBusinessContextAccessor? contexts = null, Func<DateTime>? clock = null,
			Microsoft.Extensions.Configuration.IConfiguration? config = null)
		{
			_db = db; _assign = assign; _events = events; _notify = notify; _contexts = contexts;
			_clock = clock ?? TaskCalendarTime.UtcNow; _config = config;
		}

		public async Task<TaskQueueSweepResult> SweepAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return new TaskQueueSweepResult { CompanyId = companyId };
			var now = _clock();
			bool canRecord = _contexts == null || await _contexts.TryGetCurrentAsync(ct) is { CompanyId: > 0 };
			int skipped = 0;
			// Adopted in THIS sweep: their day in the queue starts now, event or no event.
			var justAdopted = new HashSet<int>();

			// ---- 1. adopt teamless typed tasks into their type's team ----------------------------
			var (adopted, adoptSkipped) = await AdoptAsync(companyId, now, onlyTeamId: null, justAdopted, canRecord, ct);
			skipped += adoptSkipped;

			// ---- 2. hand out what waited too long -------------------------------------------------
			// §10.14: the wait is counted in WORKING hours when the company's calendar is on.
			var waitedSince = (await TaskWorkCalendar.LoadAsync(_db, companyId, ct)).WorkingHoursBefore(now, WaitHours);
			var h = await HandOutAsync(companyId, now, waitedSince, onlyTeamId: null, justAdopted, canRecord,
				actorEmployeeId: null, ModeQueueTimeout, ModeQueueTimeoutLead, "queue-timeout", ct);
			return new TaskQueueSweepResult
			{
				CompanyId = companyId, Adopted = adopted, Distributed = h.Distributed, ToLead = h.ToLead,
				NoTaker = h.NoTaker, EventsSkippedNoContext = skipped + h.Skipped
			};
		}

		/// Step 1 of a sweep, and the first step of «وزّع الآن»: a teamless open task whose TYPE a team now handles joins
		/// that team's queue. Scoped to one team when a manager pressed the button: routing a type and pressing it at once
		/// must not leave the type's existing tasks outside the queue until the next hourly pass.
		private async Task<(int Adopted, int Skipped)> AdoptAsync(int companyId, DateTime now, int? onlyTeamId, HashSet<int> justAdopted, bool canRecord, CancellationToken ct)
		{
			int adopted = 0, skipped = 0;
			var typeTeams = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.DefaultTeamId != null && (onlyTeamId == null || t.DefaultTeamId == onlyTeamId))
				.Join(_db.TaskTeams.AsNoTracking().Where(m => m.CompanyId == companyId && m.IsActive),
					t => t.DefaultTeamId, m => (int?)m.ID, (t, m) => new { t.Code, TeamId = m.ID })
				.ToListAsync(ct);
			if (typeTeams.Count > 0)
			{
				var byCode = typeTeams.GroupBy(x => x.Code).ToDictionary(g => g.Key, g => g.First().TeamId, StringComparer.Ordinal);
				var codes = byCode.Keys.ToList();
				var orphans = await _db.TaskItems.AsNoTracking()
					.Where(t => t.CompanyId == companyId && t.AssigneeEmployeeId == 0 && t.AssigneeTeamId == null
						&& t.Status != TaskStatuses.Done && t.TaskTypeCode != null && codes.Contains(t.TaskTypeCode))
					.OrderBy(t => t.ID).Take(MaxPerSweep)
					.Select(t => new { t.ID, t.Title, Code = t.TaskTypeCode! })
					.ToListAsync(ct);
				foreach (var o in orphans)
				{
					ct.ThrowIfCancellationRequested();
					int teamId = byCode[o.Code];
					var correlation = Guid.NewGuid();
					bool moved;
					await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
					{
						moved = await _db.TaskItems
							.Where(t => t.ID == o.ID && t.CompanyId == companyId && t.AssigneeEmployeeId == 0 && t.AssigneeTeamId == null)
							.ExecuteUpdateAsync(u => u.SetProperty(t => t.AssigneeTeamId, teamId), ct) == 1;
						if (moved)
						{
							if (canRecord)
								await RecordAsync(companyId, o.ID, TaskEvents.AssignedToTeam, correlation, $"type-team:{teamId}", new
								{
									title = o.Title,
									newTeamId = teamId,
									assignMode = ModeTypeDefault,
									taskType = o.Code,
									sourceModule = "Tasks"
								}, now, ct);
							else skipped++;
							await tx.CommitAsync();
						}
					}
					if (!moved) continue;
					adopted++;
					justAdopted.Add(o.ID);
					// «وزّع الآن» hands the task out a moment later: its assignee hears about it then, not twice
					if (_notify != null && onlyTeamId == null) await Safe(() => _notify.TaskQueuedForTeamAsync(o.ID, null, correlation, ct));
				}
			}

			return (adopted, skipped);
		}

		public async Task<TaskQueueSweepResult> DistributeTeamNowAsync(int companyId, int teamId, int actorEmployeeId, CancellationToken ct = default)
		{
			if (companyId <= 0 || teamId <= 0) return new TaskQueueSweepResult { CompanyId = companyId };
			var now = _clock();
			bool canRecord = _contexts == null || await _contexts.TryGetCurrentAsync(ct) is { CompanyId: > 0 };
			// First the team's own types still outside any queue, then everything in THIS team's queue right now, by the
			// same picker and the same guards.
			var (adopted, adoptSkipped) = await AdoptAsync(companyId, now, onlyTeamId: teamId, new HashSet<int>(), canRecord, ct);
			var h = await HandOutAsync(companyId, now, threshold: null, onlyTeamId: teamId, new HashSet<int>(), canRecord,
				actorEmployeeId > 0 ? actorEmployeeId : null, ModeQueueNow, ModeQueueNowLead, "queue-now:" + Stamp(now), ct);
			return new TaskQueueSweepResult
			{
				CompanyId = companyId, Adopted = adopted, Distributed = h.Distributed, ToLead = h.ToLead, NoTaker = h.NoTaker,
				EventsSkippedNoContext = adoptSkipped + h.Skipped
			};
		}

		/// The hand-out both paths share. threshold null = no wait (a manager pressed «وزّع الآن»).
		private async Task<(int Distributed, int ToLead, int NoTaker, int Skipped)> HandOutAsync(int companyId, DateTime now, DateTime? threshold,
			int? onlyTeamId, HashSet<int> skip, bool canRecord, int? actorEmployeeId, string modeMember, string modeLead, string occurrencePrefix, CancellationToken ct)
		{
			int distributed = 0, toLead = 0, noTaker = 0, skipped = 0;
			var cutoff = threshold ?? DateTime.MaxValue;
			var queued = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.AssigneeEmployeeId == 0 && t.AssigneeTeamId != null
					&& (onlyTeamId == null || t.AssigneeTeamId == onlyTeamId)
					&& t.Status != TaskStatuses.Done && t.HoldApprovedAtUtc == null && t.CreatedAt <= cutoff)
				.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.CreatedAt)
				.Take(MaxPerSweep)
				.Select(t => new { t.ID, t.Title, TeamId = t.AssigneeTeamId!.Value, t.CreatedAt, t.TaskTypeCode })
				.ToListAsync(ct);
			if (queued.Count == 0) return (0, 0, 0, 0);

			// The last time each task ENTERED a queue. A recent move restarts its day.
			var ids = queued.Select(q => q.ID).ToList();
			string taskCode = TaskCalendarEntityCodes.Task;
			var entered = threshold == null ? new Dictionary<int, DateTime>() : await _db.BusinessEvents.AsNoTracking()
				.Where(e => e.CompanyID == companyId && e.EntityType == taskCode && e.EventType == TaskEvents.AssignedToTeam && ids.Contains(e.EntityId))
				.GroupBy(e => e.EntityId)
				.Select(g => new { Id = g.Key, At = g.Max(e => e.CreatedAt) })
				.ToDictionaryAsync(x => x.Id, x => x.At, ct);

			var teamIds = queued.Select(q => q.TeamId).Distinct().ToList();
			var teams = await _db.TaskTeams.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.IsActive && teamIds.Contains(t.ID))
				.ToDictionaryAsync(t => t.ID, ct);
			var leadIds = teams.Values.Where(t => t.LeadEmployeeId is > 0).Select(t => t.LeadEmployeeId!.Value).ToList();
			var activeLeads = (await _db.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == companyId && e.IsActive && leadIds.Contains(e.ID))
				.Select(e => e.ID).ToListAsync(ct)).ToHashSet();

			foreach (var q in queued)
			{
				ct.ThrowIfCancellationRequested();
				if (skip.Contains(q.ID)) continue;
				var since = entered.TryGetValue(q.ID, out var at) && at > q.CreatedAt ? at : q.CreatedAt;
				if (since > cutoff) continue;
				if (!teams.TryGetValue(q.TeamId, out var team)) { noTaker++; continue; }

				string? modeOverride = team.AutoAssignMode == TaskTeamAssignModes.None ? TaskTeamAssignModes.RoundRobin : null;
				int? picked = await _assign.PickMemberAsync(companyId, team.ID, modeOverride, q.TaskTypeCode, ct);
				string mode = modeMember;
				if (picked is not > 0)
				{
					if (team.LeadEmployeeId is int lead && activeLeads.Contains(lead)) { picked = lead; mode = modeLead; }
					else { noTaker++; continue; }
				}
				int person = picked.Value;
				int waited = (int)Math.Floor((now - since).TotalHours);

				var correlation = Guid.NewGuid();
				bool taken;
				await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
				{
					taken = await _db.TaskItems
						.Where(t => t.ID == q.ID && t.CompanyId == companyId && t.AssigneeTeamId == team.ID && t.AssigneeEmployeeId == 0)
						.ExecuteUpdateAsync(u => u.SetProperty(t => t.AssigneeEmployeeId, person), ct) == 1;
					if (taken)
					{
						// The round-robin cursor moves only when a member was picked by turns.
						if (mode == modeMember)
							await _db.TaskTeams.Where(t => t.ID == team.ID && t.CompanyId == companyId)
								.ExecuteUpdateAsync(u => u.SetProperty(t => t.LastAssignedEmployeeId, person), ct);
						if (canRecord)
							await RecordAsync(companyId, q.ID, TaskEvents.Assigned, correlation,
								threshold == null ? occurrencePrefix : $"{occurrencePrefix}:{Stamp(since)}", new
								{
									title = q.Title,
									newAssigneeId = person,
									newTeamId = team.ID,
									assignMode = mode,
									waitedHours = waited,
									sourceModule = "Tasks"
								}, now, ct, actorEmployeeId);
						else skipped++;
						await tx.CommitAsync();
					}
				}
				if (!taken) continue;
				if (mode == modeMember) distributed++; else toLead++;
				if (_notify != null) await Safe(() => _notify.TaskAssignedAsync(q.ID, actorEmployeeId, correlation, ct));
			}
			return (distributed, toLead, noTaker, skipped);
		}

		// A notification is best-effort after the commit: the task already moved; a failed bell must not
		// stop the rest of the sweep.
		private static async Task Safe(Func<Task> send)
		{
			try { await send(); } catch (Exception) { /* best-effort, like every task notification */ }
		}

		private Task<long> RecordAsync(int companyId, int taskId, string eventType, Guid correlation, string occurrence, object payload, DateTime now, CancellationToken ct, int? actorEmployeeId = null) =>
			_events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = TaskCalendarEntityCodes.Task,
				EntityId = taskId,
				EventType = eventType,
				Payload = payload,
				PayloadVersion = 1,
				Visibility = BusinessEventVisibility.Internal,
				CorrelationId = correlation,
				CompanyIdOverride = companyId,
				ActorEmployeeIdOverride = actorEmployeeId,
				OccurredAt = now,
				DedupKey = $"{eventType}:{companyId}:{taskId}:{occurrence}"
			}, ct);

		private static string Stamp(DateTime utc) => utc.ToString("yyyyMMddHHmmssfff");
	}
}
