using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers.Api
{
	// ==========================================================================================
	// TASKS FOR THE MOBILE APP (owner, 2026-12-12: «موافق» to the prototype, then «كمل بدون توقف»).
	// Prototype pages: tasks · tasks-queue · tasks-follow · task · task-new (design-output/executive-prototype).
	// NO second set of rules: every action asks ITasksAccessService the same question the web controller asks
	// (Read / Edit / Create / Complete / Manage), and the work is done by the same services
	// (TaskService, TaskAssignmentService, TaskRelationsService, TimesheetService, TaskHandoverService, the
	// communication platform's comments, TaskRecurrenceService). The company and the person are the token's
	// resolved BusinessContext; nothing company-shaped is read from the request.
	// ==========================================================================================
	[ApiController]
	[Route("api/tasks")]
	[Produces("application/json")]
	[Authorize(AuthenticationSchemes = "Identity.Application," + JwtBearerDefaults.AuthenticationScheme)]
	public class TasksApiController : ControllerBase
	{
		private readonly IBusinessContextAccessor _contexts;
		private readonly ITasksAccessService _access;
		private readonly ITaskService _tasks;
		private readonly CrossDbContext _db;
		private readonly IServiceProvider _sp;

		public TasksApiController(IBusinessContextAccessor contexts, ITasksAccessService access, ITaskService tasks, CrossDbContext db, IServiceProvider sp)
		{ _contexts = contexts; _access = access; _tasks = tasks; _db = db; _sp = sp; }

		private bool Ar => Request.Headers.AcceptLanguage.ToString().StartsWith("ar", StringComparison.OrdinalIgnoreCase);
		private string T(string ar, string en) => Ar ? ar : en;
		private static object Refused => new { ok = false, code = "forbidden" };

		/// The caller when they may read tasks at all. Not async for the same reason as the mail and chat APIs:
		/// a culture set inside an async method is undone when it returns.
		private Task<BusinessContext?> MeAsync(CancellationToken ct)
		{
			if (Ar) System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
			return ResolveAsync(ct);
		}
		private async Task<BusinessContext?> ResolveAsync(CancellationToken ct)
		{
			var ctx = await _contexts.TryGetCurrentAsync(ct);
			if (ctx is not { CompanyId: > 0, EmployeeId: > 0 }) return null;
			return await _access.CanAsync(ctx, TasksActions.Read, new PermissionTarget { CompanyId = ctx.CompanyId }) ? ctx : null;
		}
		private Task<bool> CanTaskAsync(BusinessContext me, string action, int taskId) => _access.CanAsync(me, action, PermissionTarget.ForTask(taskId));
		private Task<bool> CanModuleAsync(BusinessContext me, string action) => _access.CanAsync(me, action, new PermissionTarget { CompanyId = me.CompanyId });

		private async Task<Dictionary<int, (string Name, string? Photo, string Initials)>> PeopleAsync(int co, IEnumerable<int> ids, CancellationToken ct)
		{
			var list = ids.Where(i => i > 0).Distinct().ToList();
			if (list.Count == 0) return new();
			var rows = await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == co && list.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			return rows.ToDictionary(e => e.ID, e => (EmployeeNames.Of(e.FullName, e.FullNameEn), PersonTile.Photo(e.ProfileImage), PersonTile.Initials(e.FullName, e.FullNameEn)));
		}

		private string? SourceLabel(string? entityType)
		{
			if (string.IsNullOrEmpty(entityType) || entityType == EntityRegistry.TaskRecurrence) return null;
			var reg = _sp.GetService<IEntityRegistry>();
			return reg != null && reg.TryGetDefinition(entityType, out var d) && d != null ? (Ar ? d.DisplayNameAr : d.DisplayNameEn) : null;
		}

		/// The rows the three lists share. Sub-task progress is read for every row in ONE query.
		private async Task<List<object>> RowsAsync(int co, List<TaskItem> items, bool withAssignee, CancellationToken ct)
		{
			var ids = items.Select(t => t.ID).ToList();
			var subs = await _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == co && t.ParentTaskId != null && ids.Contains(t.ParentTaskId.Value))
				.GroupBy(t => t.ParentTaskId!.Value).Select(g => new { Id = g.Key, All = g.Count(), Done = g.Count(x => x.Status == TaskStatuses.Done) }).ToDictionaryAsync(x => x.Id, ct);
			var teams = await _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == co).Select(t => new { t.ID, t.NameAr, t.NameEn }).ToDictionaryAsync(t => t.ID, ct);
			var people = withAssignee ? await PeopleAsync(co, items.Select(t => t.AssigneeEmployeeId), ct) : new();
			var now = DateTime.Now;
			return items.Select(t => (object)new
			{
				id = t.ID, title = Ar ? t.Title : (t.TitleEn ?? t.Title), status = t.Status, priority = t.Priority,
				due = t.DueDate, overdue = t.DueDate is DateTime d && d < now && t.Status != TaskStatuses.Done,
				auto = t.Origin is TaskOrigins.Rule or TaskOrigins.Projection or TaskOrigins.WorkDone,
				recurring = t.EntityType == EntityRegistry.TaskRecurrence,
				source = SourceLabel(t.EntityType), parentId = t.ParentTaskId,
				subTotal = subs.TryGetValue(t.ID, out var s) ? s.All : 0, subDone = s?.Done ?? 0,
				team = t.AssigneeTeamId is int tm && teams.TryGetValue(tm, out var team) ? (Ar ? team.NameAr : (team.NameEn ?? team.NameAr)) : null,
				createdAt = t.CreatedAt,
				assignee = withAssignee && people.TryGetValue(t.AssigneeEmployeeId, out var p) ? new { id = t.AssigneeEmployeeId, name = p.Name, photo = p.Photo, initials = p.Initials } : null,
			}).ToList();
		}

		/// GET /api/tasks/summary — the card on top of «مهامي».
		[HttpGet("summary")]
		public async Task<IActionResult> Summary(CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			int co = me.CompanyId, id = me.EmployeeId!.Value;
			var now = DateTime.Now; var today = now.Date; var tomorrow = today.AddDays(1); var weekAgo = DateTime.UtcNow.AddDays(-7);
			var mine = _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == co && t.AssigneeEmployeeId == id);
			var myTeams = _db.TaskTeamMembers.AsNoTracking().Where(m => m.CompanyId == co && m.EmployeeId == id).Select(m => m.TeamId);
			return Ok(new
			{
				open = await mine.CountAsync(t => t.Status != TaskStatuses.Done, ct),
				today = await mine.CountAsync(t => t.Status != TaskStatuses.Done && t.DueDate >= today && t.DueDate < tomorrow, ct),
				overdue = await mine.CountAsync(t => t.Status != TaskStatuses.Done && t.DueDate < now, ct),
				doneThisWeek = await mine.CountAsync(t => t.Status == TaskStatuses.Done && t.CompletedAt >= weekAgo, ct),
				queue = await _db.TaskItems.AsNoTracking().CountAsync(t => t.CompanyId == co && t.AssigneeEmployeeId == 0 && t.Status != TaskStatuses.Done
					&& t.AssigneeTeamId != null && myTeams.Contains(t.AssigneeTeamId.Value), ct),
				following = await _db.EntityFollowers.AsNoTracking().CountAsync(f => f.CompanyId == co && f.EntityType == EntityRegistry.Task && f.EmployeeId == id, ct),
				canCreate = await CanModuleAsync(me, TasksActions.Create),
				canRepeat = await CanModuleAsync(me, TasksActions.Manage),
			});
		}

		/// GET /api/tasks/list?tab=mine|queue|follow&amp;q= — open work first by due date; mine also shows what I closed today.
		[HttpGet("list")]
		public async Task<IActionResult> List(string? tab, string? q, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			int co = me.CompanyId, id = me.EmployeeId!.Value;
			IQueryable<TaskItem> query;
			if (tab == "queue")
			{
				var myTeams = _db.TaskTeamMembers.AsNoTracking().Where(m => m.CompanyId == co && m.EmployeeId == id).Select(m => m.TeamId);
				query = _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == co && t.AssigneeEmployeeId == 0 && t.Status != TaskStatuses.Done
					&& t.AssigneeTeamId != null && myTeams.Contains(t.AssigneeTeamId.Value));
			}
			else if (tab == "follow")
			{
				var followed = _db.EntityFollowers.AsNoTracking().Where(f => f.CompanyId == co && f.EntityType == EntityRegistry.Task && f.EmployeeId == id).Select(f => f.EntityId);
				query = _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == co && followed.Contains(t.ID));
			}
			else
			{
				var startOfDay = DateTime.UtcNow.Date;
				query = _db.TaskItems.AsNoTracking().Where(t => t.CompanyId == co && t.AssigneeEmployeeId == id
					&& (t.Status != TaskStatuses.Done || t.CompletedAt >= startOfDay));
			}
			if (!string.IsNullOrWhiteSpace(q))
			{
				var term = q.Trim();
				query = query.Where(t => t.Title.Contains(term) || (t.TitleEn != null && t.TitleEn.Contains(term)));
			}
			var items = await query.OrderBy(t => t.Status == TaskStatuses.Done).ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.ID)
				.Take(100).ToListAsync(ct);
			// A queue or a followed task is still shown only if the row rule lets this person read it.
			if (tab is "queue" or "follow")
			{
				var readable = new List<TaskItem>();
				foreach (var t in items) if (await CanTaskAsync(me, TasksActions.Read, t.ID)) readable.Add(t);
				items = readable;
			}
			return Ok(await RowsAsync(co, items, tab == "follow", ct));
		}

		/// GET /api/tasks/{id} — one task with what its page shows.
		[HttpGet("{id:int}")]
		public async Task<IActionResult> Get(int id, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			int co = me.CompanyId, myId = me.EmployeeId!.Value;
			var t = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == co, ct);
			if (t == null) return NotFound(Refused);
			var rel = _sp.GetRequiredService<ITaskRelationsService>();
			var parent = await rel.ParentOfAsync(co, id, ct);
			var subs = parent == null ? await rel.SubTasksAsync(co, id, ct) : Array.Empty<SubTaskRow>();
			var followers = await rel.FollowersAsync(co, id, ct);
			var people = await PeopleAsync(co, new[] { t.AssigneeEmployeeId }, ct);
			var tags = await _sp.GetRequiredService<ITagService>().GetEntityTagsAsync(co, EntityRegistry.Task, id, ct);
			var ts = _sp.GetRequiredService<ITimesheetService>();
			var running = await ts.GetRunningAsync(co, myId);
			var todayUtc = DateTime.UtcNow.Date;
			decimal todayHours = (await ts.GetEntriesAsync(co, id)).Where(e => e.EmployeeId == myId && e.WorkDate.Date == DateTime.Today).Sum(e => e.Hours);
			bool canEdit = await CanTaskAsync(me, TasksActions.Edit, id);
			var subReadable = new List<object>();
			foreach (var s in subs)
				subReadable.Add(new { id = s.Id, title = Ar ? s.Title : (s.TitleEn ?? s.Title), status = s.Status, priority = s.Priority, due = s.DueDate,
					open = await CanTaskAsync(me, TasksActions.Read, s.Id), assignee = s.Assignee == null ? null : new { id = s.Assignee.Id, name = s.Assignee.Name, photo = s.Assignee.Photo, initials = s.Assignee.Initials } });
			string hold = t.HoldApprovedAtUtc != null ? "onHold" : t.HoldRequestedAtUtc != null ? "requested" : "none";
			return Ok(new
			{
				id = t.ID, title = Ar ? t.Title : (t.TitleEn ?? t.Title), description = t.Description, status = t.Status, priority = t.Priority,
				due = t.DueDate, overdue = t.DueDate is DateTime d && d < DateTime.Now && t.Status != TaskStatuses.Done,
				auto = t.Origin is TaskOrigins.Rule or TaskOrigins.Projection or TaskOrigins.WorkDone,
				recurring = t.EntityType == EntityRegistry.TaskRecurrence, source = SourceLabel(t.EntityType), hold, holdReason = t.HoldReason,
				assignee = people.TryGetValue(t.AssigneeEmployeeId, out var a) ? new { id = t.AssigneeEmployeeId, name = a.Name, photo = a.Photo, initials = a.Initials } : null,
				queued = t.AssigneeEmployeeId == 0, mine = t.AssigneeEmployeeId == myId,
				tags = tags.Select(x => x.Name),
				parent = parent == null ? null : new { id = parent.Id, title = Ar ? parent.Title : (parent.TitleEn ?? parent.Title) },
				subtasks = subReadable, subDone = subs.Count(s => s.Status == TaskStatuses.Done),
				followers = followers.Select(f => new { id = f.Id, name = f.Name, photo = f.Photo, initials = f.Initials }), following = followers.Any(f => f.Id == myId),
				timer = new { runningHere = running?.TaskId == id, runningElsewhere = running != null && running.TaskId != id, startedAt = running?.StartedAt, todayHours },
				can = new
				{
					edit = canEdit,
					complete = await CanTaskAsync(me, TasksActions.Complete, id),
					addSub = canEdit && parent == null && await CanModuleAsync(me, TasksActions.Create),
					claim = t.AssigneeEmployeeId == 0 && t.Status != TaskStatuses.Done,
					handover = t.AssigneeEmployeeId == myId && t.Status != TaskStatuses.Done,
				},
			});
		}

		/// GET /api/tasks/{id}/comments — the task's discussion (the communication platform's, as on the web).
		[HttpGet("{id:int}/comments")]
		public async Task<IActionResult> Comments(int id, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			var threads = _sp.GetService<CrossBuy.BL.Communication.ICommThreadService>();
			var comments = _sp.GetService<CrossBuy.BL.Communication.ICommCommentService>();
			if (threads == null || comments == null) return Ok(Array.Empty<object>());
			var thread = await threads.GetOrCreateAsync(me, new CrossBuy.Models.Communication.CommThreadRequest
			{ Entity = new CrossBuy.Models.Communication.CommEntityRef(CrossBuy.BL.TasksCalendar.TaskCalendarEntityCodes.Task, id) }, ct);
			var page = await comments.ListAsync(me, thread.Id, null, ct);
			return Ok(page.Items.Select(c => new { id = c.CommentId, body = c.Body, author = c.Author.Display(Ar), photo = c.Author.AvatarUrl, at = c.CreatedAt }));
		}

		/// POST /api/tasks/{id}/status (status=InProgress|Done) — the same transition rules as the web.
		[HttpPost("{id:int}/status")]
		public async Task<IActionResult> Status(int id, [FromForm] string status, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			string action = status == TaskStatuses.Done ? TasksActions.Complete : TasksActions.Edit;
			if (!await CanTaskAsync(me, action, id)) return Ok(new { ok = false, error = T("لا تملك صلاحية على هذه المهمة.", "You may not change this task.") });
			var (ok, err) = await _tasks.ChangeStatusAsync(me.CompanyId, id, status, me.EmployeeId!.Value);
			return Ok(new { ok, error = ok ? null : T("لا يمكن هذا الانتقال للحالة.", "That status change is not allowed.") + (err != null ? " (" + err + ")" : "") });
		}

		/// POST /api/tasks/{id}/claim — take a task from my team's queue (membership and "still unclaimed" are the service's).
		[HttpPost("{id:int}/claim")]
		public async Task<IActionResult> Claim(int id, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			var r = await _sp.GetRequiredService<ITaskAssignmentService>().ClaimAsync(me.CompanyId, id, me.EmployeeId!.Value, ct);
			return Ok(new { ok = r.Ok, error = Ar ? r.ErrorAr : r.ErrorEn });
		}

		/// POST /api/tasks/{id}/follow (follow=true|false) — myself only; adding others stays on the web (Edit).
		[HttpPost("{id:int}/follow")]
		public async Task<IActionResult> Follow(int id, [FromForm] bool follow, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			var rel = _sp.GetRequiredService<ITaskRelationsService>();
			bool ok = follow ? await rel.FollowAsync(me.CompanyId, id, me.EmployeeId!.Value, me.EmployeeId, ct) : await rel.UnfollowAsync(me.CompanyId, id, me.EmployeeId!.Value, ct);
			return Ok(new { ok, error = ok ? null : T("تعذّرت المتابعة: اكتمل عدد المتابعين (30).", "Could not follow: the task already has 30 followers.") });
		}

		/// POST /api/tasks/{id}/subtasks — Edit on the parent AND Create, as on the web.
		[HttpPost("{id:int}/subtasks")]
		public async Task<IActionResult> AddSubTask(int id, [FromForm] SubTaskInput input, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			if (!await CanTaskAsync(me, TasksActions.Edit, id) || !await CanModuleAsync(me, TasksActions.Create))
				return Ok(new { ok = false, errors = new Dictionary<string, string> { ["title"] = T("لا تملك صلاحية إضافة مهمة فرعية هنا.", "You may not add a sub-task here.") } });
			var r = await _sp.GetRequiredService<ITaskRelationsService>().AddSubTaskAsync(me.CompanyId, id, input, me.EmployeeId!.Value, ct);
			return Ok(new { ok = r.Ok, id = r.Id, errors = r.Errors.ToDictionary(kv => kv.Key, kv => Ar ? kv.Value.Ar : kv.Value.En) });
		}

		/// POST /api/tasks/{id}/timer (run=true starts on this task, false stops whatever runs) — Edit, as on the web.
		[HttpPost("{id:int}/timer")]
		public async Task<IActionResult> Timer(int id, [FromForm] bool run, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			var ts = _sp.GetRequiredService<ITimesheetService>();
			int target = id;
			if (!run) { var running = await ts.GetRunningAsync(me.CompanyId, me.EmployeeId!.Value); if (running != null) target = running.TaskId; }
			if (!await CanTaskAsync(me, TasksActions.Edit, target)) return Ok(new { ok = false, error = T("لا تملك صلاحية تسجيل الوقت على هذه المهمة.", "You may not log time on this task.") });
			var (ok, err) = run ? await ts.StartAsync(me.CompanyId, id, me.EmployeeId!.Value) : await ts.StopAsync(me.CompanyId, me.EmployeeId!.Value);
			return Ok(new { ok, error = ok ? null : (err ?? T("تعذّر ذلك.", "Could not do that.")) });
		}

		/// POST /api/tasks/{id}/hold (reason) — ask the manager to pause the task; Edit, as on the web.
		[HttpPost("{id:int}/hold")]
		public async Task<IActionResult> Hold(int id, [FromForm] string? reason, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			if (!await CanTaskAsync(me, TasksActions.Edit, id)) return Ok(new { ok = false, error = T("لا تملك صلاحية على هذه المهمة.", "You may not change this task.") });
			if (string.IsNullOrWhiteSpace(reason)) return Ok(new { ok = false, errors = new Dictionary<string, string> { ["reason"] = T("اكتب سبب التعليق.", "Write why the task should be paused.") } });
			var (ok, err) = await _tasks.RequestHoldAsync(me.CompanyId, id, me.EmployeeId!.Value, reason.Trim(), ct);
			return Ok(new { ok, error = ok ? null : (err ?? T("تعذّر إرسال الطلب.", "Could not send the request.")) });
		}

		/// GET /api/tasks/{id}/handover-candidates — colleagues with their load, lightest first (holder only, as on the web).
		[HttpGet("{id:int}/handover-candidates")]
		public async Task<IActionResult> HandoverCandidates(int id, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			int holder = await _db.TaskItems.AsNoTracking().Where(t => t.ID == id && t.CompanyId == me.CompanyId).Select(t => t.AssigneeEmployeeId).FirstOrDefaultAsync(ct);
			bool supervises = await CanTaskAsync(me, TasksActions.Reassign, id);
			if (holder != me.EmployeeId && !supervises) return NotFound(Refused);
			var people = (await _sp.GetRequiredService<ITaskTeamAdminService>().PeopleAsync(me.CompanyId, ct)).Where(p => p.Id != holder).Take(TaskCapacityService.MaxIds).ToList();
			var cap = await _sp.GetRequiredService<ITaskCapacityService>().CapacityAsync(me.CompanyId, people.Select(p => p.Id).ToList(), ct);
			return Ok(people.Select(p => { cap.TryGetValue(p.Id, out var c); return new { id = p.Id, name = p.Name, photo = p.Photo, initials = p.Initials, online = p.Online, openTasks = c?.OpenTasks ?? 0, loadDays = c?.LoadDays ?? 0m }; })
				.OrderByDescending(x => x.online).ThenBy(x => x.loadDays));
		}

		/// POST /api/tasks/{id}/handover (to, note) — offer the task to a colleague, who accepts or declines.
		[HttpPost("{id:int}/handover")]
		public async Task<IActionResult> Handover(int id, [FromForm] int to, [FromForm] string? note, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await CanTaskAsync(me, TasksActions.Read, id)) return NotFound(Refused);
			bool supervises = await CanTaskAsync(me, TasksActions.Reassign, id);
			var r = await _sp.GetRequiredService<ITaskHandoverService>().RequestAsync(me.CompanyId, new TaskHandoverRequest { TaskId = id, ToEmployeeId = to, Note = note }, me.EmployeeId!.Value, supervises, ct);
			return Ok(new { ok = r.Ok, id = r.HandoverId, errors = r.Errors.ToDictionary(kv => kv.Key, kv => Ar ? kv.Value.Ar : kv.Value.En) });
		}

		/// POST /api/tasks/sync — what the person did on the phone with no connection (§10.21), in the order it happened.
		/// Each action answers done · duplicate (already received) · conflict (someone changed the task since the phone
		/// read it: who, what, when) · failed (the server's words) · retry (try again later). The rules are the web's:
		/// TaskOfflineSyncService asks ITasksAccessService for every action before it writes.
		[HttpPost("sync")]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> Sync([FromBody] OfflineSyncRequest? body, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			if (!await _access.CanAsync(me, TasksActions.Read, new PermissionTarget { CompanyId = me.CompanyId })) return NotFound(Refused);
			var actions = body?.Actions ?? new List<OfflineTaskAction>();
			if (actions.Count > TaskOfflineSyncService.MaxActions)
				return Ok(new { ok = false, error = T("دفعة أكبر من 50 إجراءً.", "More than 50 actions in one batch.") });
			var outcomes = await _sp.GetRequiredService<ITaskOfflineSyncService>().ApplyAsync(me, actions, ct);
			var people = await PeopleAsync(me.CompanyId, outcomes.Where(o => o.Conflict != null)
				.SelectMany(o => new[] { o.Conflict!.ActorEmployeeId ?? 0, o.Conflict.AssigneeEmployeeId }), ct);
			object? Person(int? id) => id is int i && people.TryGetValue(i, out var p) ? new { id = i, name = p.Name, photo = p.Photo, initials = p.Initials } : null;
			return Ok(new
			{
				ok = true,
				outcomes = outcomes.Select(o => new
				{
					id = o.Id, result = o.Result, error = Ar ? o.ErrorAr : o.ErrorEn, resultId = o.ResultId,
					conflict = o.Conflict == null ? null : new
					{
						eventType = o.Conflict.EventType, at = o.Conflict.AtUtc, who = Person(o.Conflict.ActorEmployeeId),
						assignee = Person(o.Conflict.AssigneeEmployeeId), status = o.Conflict.Status,
					},
				}),
			});
		}

		public sealed class OfflineSyncRequest { public List<OfflineTaskAction>? Actions { get; set; } }

		/// GET /api/tasks/people?q= — whom a new task or sub-task can go to: active colleagues, online first.
		[HttpGet("people")]
		public async Task<IActionResult> People(string? q, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			var all = await _sp.GetRequiredService<ITaskTeamAdminService>().PeopleAsync(me.CompanyId, ct);
			var term = q?.Trim();
			return Ok(all.Where(p => string.IsNullOrEmpty(term) || p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).Take(30)
				.Select(p => new { id = p.Id, name = p.Name, photo = p.Photo, initials = p.Initials, online = p.Online, me = p.Id == me.EmployeeId }));
		}

		/// POST /api/tasks/create — once (Create) or repeating (Manage, through the recurring-task service: today's
		/// task is raised at once when today is a due day, exactly as /Tasks/Recurring does).
		[HttpPost("create")]
		public async Task<IActionResult> Create([FromForm] string? title, [FromForm] int? assignee, [FromForm] DateTime? due, [FromForm] string? priority,
			[FromForm] string? note, [FromForm] string? repeat, [FromForm] string? sourceUrl, [FromForm] string? sourceLabel, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Refused);
			int myId = me.EmployeeId!.Value;
			var errors = new Dictionary<string, string>(StringComparer.Ordinal);
			string t = (title ?? "").Trim();
			if (t.Length == 0) errors["title"] = T("اكتب عنوان المهمة.", "Write the task title.");
			else if (t.Length > 250) errors["title"] = T("العنوان أطول من 250 حرفًا.", "The title is longer than 250 characters.");
			int who = assignee is > 0 ? assignee.Value : myId;
			if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == who && e.EmpCompanyID == me.CompanyId && e.IsActive, ct))
				errors["assignee"] = T("الموظف غير موجود في هذه الشركة.", "That employee is not in this company.");
			if ((note?.Length ?? 0) > 2000) errors["note"] = T("الملاحظة أطول من 2000 حرف.", "The note is longer than 2000 characters.");
			if (errors.Count > 0) return Ok(new { ok = false, errors });

			string freq = repeat switch { "daily" => TaskRecurrenceFrequencies.Daily, "weekly" => TaskRecurrenceFrequencies.Weekly, "monthly" => TaskRecurrenceFrequencies.Monthly, _ => "" };
			if (freq.Length > 0)
			{
				if (!await CanModuleAsync(me, TasksActions.Manage))
					return Ok(new { ok = false, errors = new Dictionary<string, string> { ["repeat"] = T("المهام المتكررة يضبطها مسؤول المهام.", "Recurring tasks are set by a task administrator.") } });
				var start = (due ?? DateTime.Today).Date; if (start < DateTime.Today) start = DateTime.Today;
				var r = await _sp.GetRequiredService<ITaskRecurrenceService>().SaveAsync(me.CompanyId, new TaskRecurrenceInput
				{
					Title = t, Description = note, Priority = priority, AssigneeEmployeeId = who, Frequency = freq, IntervalCount = 1,
					WeekDays = new[] { (int)start.DayOfWeek }, MonthDay = start.Day, DueAfterDays = 0, StartDate = start,
				}, myId, DateTime.Now, ct);
				if (!r.Ok) return Ok(new { ok = false, errors = r.Errors.ToDictionary(kv => kv.Key == "startDate" ? "due" : kv.Key, kv => Ar ? kv.Value.Ar : kv.Value.En) });
				int raised = (await CrossBuy.BL.Platform.Orchestration.TaskRecurrenceReconcile.RunAsync(_db,
					_sp.GetRequiredService<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationService>(), me.CompanyId, null, ct)).Raised;
				return Ok(new { ok = true, recurrenceId = r.Id, raised });
			}

			if (!await CanModuleAsync(me, TasksActions.Create)) return Ok(new { ok = false, errors = new Dictionary<string, string> { ["title"] = T("لا تملك صلاحية إنشاء المهام.", "You may not create tasks.") } });
			var lines = new List<string>();
			if (!string.IsNullOrWhiteSpace(note)) lines.Add(note.Trim());
			if (TasksController.SourceLine(sourceUrl, sourceLabel, T("المصدر: ", "Source: ")) is string srcLine) lines.Add(srcLine);
			var (ok, err, id) = await _tasks.SaveAsync(me.CompanyId, new TaskSaveInput
			{ Title = t, AssigneeEmployeeId = who, DueDate = due, Priority = priority ?? "Normal", Description = lines.Count > 0 ? string.Join("\n", lines) : null }, myId);
			return Ok(new { ok, id, errors = ok ? null : new Dictionary<string, string> { ["title"] = err ?? T("تعذّر الحفظ.", "Could not save.") } });
		}
	}
}
