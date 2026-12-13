using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// Tasks Hub — team assignment and the team queue (docs/CrossBuy_Tasks_Hub_Design.md section 4).
	// A separate partial so the AI tab's TasksController.PageAi.cs and the main controller stay untouched.
	// Every action asks the SAME row gate as the rest of the controller (TaskGateAsync), and the service
	// re-checks what only the row can answer (is the task still unclaimed, is the caller in THAT team).
	public partial class TasksController
	{
		private ITaskAssignmentService Assignment => _services.GetRequiredService<ITaskAssignmentService>();

		// Hand a task to a team. Needs Assign on the task: its creator, a manager of the assignee, the
		// team lead, or a company-wide supervisor.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AssignToTeam(int id, int teamId, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Assign, id);
			if (!gate.Ok || gate.EmployeeId is not > 0) return Forbid();
			var r = await Assignment.AssignToTeamAsync(gate.CompanyId, id, teamId, gate.EmployeeId.Value, ct);
			return Json(new { ok = r.Ok, error = IsArabicUi() ? r.ErrorAr : r.ErrorEn, assigneeId = r.AssigneeEmployeeId, mode = r.Mode });
		}

		// Take a queued task. Read on the task is the entry (a member can see the queue); the service then
		// requires membership of THAT team and an atomic "still unclaimed".
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> Claim(int id, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Read, id);
			if (!gate.Ok || gate.EmployeeId is not > 0) return Forbid();
			var r = await Assignment.ClaimAsync(gate.CompanyId, id, gate.EmployeeId.Value, ct);
			return Json(new { ok = r.Ok, error = IsArabicUi() ? r.ErrorAr : r.ErrorEn, assigneeId = r.AssigneeEmployeeId });
		}

		// ---- Teams administration (/Tasks/Teams) --------------------------------------------------
		// Company-wide and admin-only, like the auto-task rules: a team decides who sees and receives work.
		private ITaskTeamAdminService TeamAdmin => _services.GetRequiredService<ITaskTeamAdminService>();

		[HttpGet]
		public async Task<IActionResult> Teams(string? q = null, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var (rows, total) = await TeamAdmin.ListAsync(gate.CompanyId, q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Q = q; ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages; ViewBag.Total = total;
			ViewBag.People = await TeamAdmin.PeopleAsync(gate.CompanyId, ct);
			ViewBag.TypeOptions = await TeamAdmin.TypeOptionsAsync(gate.CompanyId, ct);
			return View(rows);
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTeam(TaskTeamSaveInput input, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await TeamAdmin.SaveAsync(gate.CompanyId, input, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, id = r.Id, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		// «وزّع الطابور الآن» (§9.27): hand out everything waiting in one team's queue at once, by turns.
		// Same breadth as editing the team: Tasks.Manage in the company.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DistributeTeamNow(int id, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			int actor = gate.EmployeeId ?? 0;
			var r = await _services.GetRequiredService<ITaskQueueSweepService>().DistributeTeamNowAsync(gate.CompanyId, id, actor, ct);
			return Json(new { ok = true, distributed = r.Distributed, toLead = r.ToLead, noTaker = r.NoTaker });
		}

		// ---- Handover of a long-running task (design 4b) and the receiver's capacity (5b) -------------
		private ITaskHandoverService Handovers => _services.GetRequiredService<ITaskHandoverService>();

		private object HandoverJson(TaskHandoverResult r)
		{
			bool ar = IsArabicUi();
			return new { ok = r.Ok, id = r.HandoverId, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) };
		}

		// Who could receive this task, with their capacity, so the sender sees the load BEFORE choosing.
		// Only the holder or a supervisor of the task may ask: other people's workload is not public.
		[HttpGet]
		public async Task<IActionResult> HandoverCandidates(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok || read.EmployeeId is not > 0) return Forbid();
			bool supervises = (await TaskGateAsync(TasksActions.Reassign, id)).Ok;
			int holder = await _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().TaskItems
				.Where(t => t.ID == id && t.CompanyId == read.CompanyId).Select(t => t.AssigneeEmployeeId).FirstOrDefaultAsync(ct);
			if (holder != read.EmployeeId && !supervises) return Forbid();

			var people = (await TeamAdmin.PeopleAsync(read.CompanyId, ct)).Where(p => p.Id != holder).Take(TaskCapacityService.MaxIds).ToList();
			var cap = await _services.GetRequiredService<ITaskCapacityService>().CapacityAsync(read.CompanyId, people.Select(p => p.Id).ToList(), ct);
			return Json(people.Select(p =>
			{
				cap.TryGetValue(p.Id, out var c);
				return new
				{
					id = p.Id, name = p.Name, photo = p.Photo, initials = p.Initials, online = p.Online,
					openTasks = c?.OpenTasks ?? 0, overdueTasks = c?.OverdueTasks ?? 0, overrunTasks = c?.OverrunTasks ?? 0,
					remainingMinutes = c?.RemainingMinutes ?? 0, unestimatedTasks = c?.UnestimatedTasks ?? 0,
					loadDays = c?.LoadDays ?? 0m, dailyCapacityMinutes = c?.DailyCapacityMinutes ?? TaskCapacityService.DefaultDailyCapacityMinutes, capacitySource = c?.CapacitySource ?? TaskCapacityService.SourceDefault,
				};
			}).OrderBy(x => x.loadDays).ThenByDescending(x => x.online));
		}

		// What the task page's handover panel shows: the pending handover (if any), its history, and what THIS
		// caller may do. Read on the task is the entry; each action is re-checked on the row when posted.
		[HttpGet]
		public async Task<IActionResult> HandoverState(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok || read.EmployeeId is not > 0) return Forbid();
			int me = read.EmployeeId.Value;
			var db = _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var task = await db.TaskItems.AsNoTracking().Where(t => t.ID == id && t.CompanyId == read.CompanyId)
				.Select(t => new { t.AssigneeEmployeeId, t.Status }).FirstOrDefaultAsync(ct);
			if (task == null) return Forbid();
			bool supervises = (await TaskGateAsync(TasksActions.Reassign, id)).Ok;
			var rows = await Handovers.ForTaskAsync(read.CompanyId, id, ct);
			var ids = rows.SelectMany(r => new[] { r.FromEmployeeId, r.ToEmployeeId, r.RequestedByEmployeeId }).Distinct().ToList();
			var people = (await TeamAdmin.PeopleAsync(read.CompanyId, ct)).Where(p => ids.Contains(p.Id)).ToDictionary(p => p.Id);
			object? Person(int pid) => people.TryGetValue(pid, out var p) ? new { id = p.Id, name = p.Name, photo = p.Photo, initials = p.Initials, online = p.Online } : null;
			var pending = rows.FirstOrDefault(r => r.Status == CrossBuy.Models.Context.Tasks.TaskHandoverStatuses.Pending);
			bool open = task.Status != CrossBuy.Models.Context.Tasks.TaskStatuses.Done && task.AssigneeEmployeeId > 0;
			return Json(new
			{
				canRequest = open && pending == null && (task.AssigneeEmployeeId == me || supervises),
				canDecide = pending != null && pending.ToEmployeeId == me,
				canWithdraw = pending != null && (pending.RequestedByEmployeeId == me || pending.FromEmployeeId == me),
				items = rows.Select(r => new
				{
					id = r.Id, status = r.Status, note = r.Note, remainingMinutes = r.RemainingMinutes, reason = r.DecisionReason,
					requestedAt = r.RequestedAt, decidedAt = r.DecidedAt,
					from = Person(r.FromEmployeeId), to = Person(r.ToEmployeeId), by = Person(r.RequestedByEmployeeId),
				}),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> RequestHandover(TaskHandoverRequest input, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, input.TaskId);
			if (!read.Ok || read.EmployeeId is not > 0) return Forbid();
			bool supervises = (await TaskGateAsync(TasksActions.Reassign, input.TaskId)).Ok;
			return Json(HandoverJson(await Handovers.RequestAsync(read.CompanyId, input, read.EmployeeId.Value, supervises, ct)));
		}

		// Accept / decline / withdraw. The entry is READ on the handover's own task, asked through the same
		// task gate as every other action (so a handover id cannot be used to reach a task the caller may not
		// see); the service then checks on the ROW that the caller is the receiver (or requester/holder).
		private async Task<int> HandoverTaskIdAsync(int handoverId, CancellationToken ct)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return 0;
			return await _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().TaskHandovers.AsNoTracking()
				.Where(h => h.ID == handoverId && h.CompanyId == scope.CompanyId).Select(h => h.TaskId).FirstOrDefaultAsync(ct);
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AcceptHandover(int handoverId, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Read, await HandoverTaskIdAsync(handoverId, ct));
			if (!gate.Ok || gate.EmployeeId is not > 0) return Forbid();
			return Json(HandoverJson(await Handovers.AcceptAsync(gate.CompanyId, handoverId, gate.EmployeeId.Value, ct)));
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeclineHandover(int handoverId, string? reason, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Read, await HandoverTaskIdAsync(handoverId, ct));
			if (!gate.Ok || gate.EmployeeId is not > 0) return Forbid();
			return Json(HandoverJson(await Handovers.DeclineAsync(gate.CompanyId, handoverId, gate.EmployeeId.Value, reason, ct)));
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> WithdrawHandover(int handoverId, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Read, await HandoverTaskIdAsync(handoverId, ct));
			if (!gate.Ok || gate.EmployeeId is not > 0) return Forbid();
			return Json(HandoverJson(await Handovers.WithdrawAsync(gate.CompanyId, handoverId, gate.EmployeeId.Value, ct)));
		}

		private static bool IsArabicUi() =>
			System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
	}
}
