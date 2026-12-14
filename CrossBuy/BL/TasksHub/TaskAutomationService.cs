using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// NO-CODE AUTOMATION RULES (docs/CrossBuy_Tasks_Hub_Design.md §10.17; market gap #1).
	//
	// WHERE RULES RUN — two doors, one engine (RunForEventAsync):
	//   · TaskAutomationConsumer, the fifth outbox consumer, hands it every committed Task.* event.
	//   · TaskOrchestrationConsumer hands it «Created» for tasks it projects from operations and requests,
	//     because those tasks raise no Task.Created event (only the manual form does). Without this door
	//     a «when a task is created» rule would never see most of the work in the system.
	//
	// THE ACTIONS WRITE THROUGH THE EXISTING PATHS ONLY: status, priority, assignee and due date go through
	// TaskBulkService (the §10.13 path: TaskService.ChangeStatusAsync for status, the same Task.* events and
	// post-commit notifications as the edit form for the rest); the notice goes through TaskNotificationService.
	// No second write path, so holds, durations, timeline and followers behave exactly as by hand.
	//
	// AUTHORITY: saving a rule needs Tasks.Manage (the controller). At run time there is no signed-in person; the
	// rule acts as the system (actor 0) on tasks of ITS OWN company only, and every value it writes was checked
	// against that company when the rule was saved and is checked again by the bulk path when it runs.
	//
	// SAFETY:
	//   · idempotent: one TaskAutomationRuns row per (rule, event), UNIQUE in the database. A redelivered event
	//     finds the row and does nothing.
	//   · loop guard: a rule's actions raise Task.* events that can meet rules again (A sets status → B reacts →
	//     A reacts ...). A rule acts on one task at most once per LoopWindow and at most MaxPerTask times in all;
	//     past that it writes a LoopGuard row instead of acting, so the chain stops and the owner can see why.
	//   · a rule whose conditions do not match leaves no row — the log shows what rules DID, not every event.
	// ==========================================================================================

	public sealed class TaskAutomationInput
	{
		public int? Id { get; set; }
		public string? NameAr { get; set; }
		public string? NameEn { get; set; }
		public bool IsActive { get; set; }
		public string? Trigger { get; set; }
		public string? CondTaskTypeCode { get; set; }
		public string? CondPriority { get; set; }
		public int? CondTeamId { get; set; }
		public string? CondStatus { get; set; }
		public string? ActStatus { get; set; }
		public string? ActPriority { get; set; }
		public int? ActAssigneeEmployeeId { get; set; }
		/// Text on purpose: «abc» must come back as a message under the field, not as a binder null.
		public string? ActDueWorkingDays { get; set; }
		public int? ActNotifyEmployeeId { get; set; }
	}

	public sealed class TaskAutomationSaveResult
	{
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
		public int Id { get; set; }
		public bool Ok => Errors.Count == 0;
		public TaskAutomationSaveResult Add(string field, string ar, string en) { Errors.TryAdd(field, (ar, en)); return this; }
	}

	public sealed record TaskAutomationView(TaskAutomationRule Rule, string? TypeAr, string? TypeEn, string? TeamAr, string? TeamEn,
		string? AssigneeAr, string? AssigneeEn, string? NotifyAr, string? NotifyEn, int Applied, DateTime? LastRunAt);

	public sealed record TaskAutomationRunRow(int Id, int RuleId, string RuleNameAr, string? RuleNameEn, int TaskId, string? TaskTitle,
		string? TaskTitleEn, string EventType, string Outcome, string? DetailAr, string? DetailEn, DateTime At);

	public sealed record TaskAutomationOption(string Value, string Ar, string En);
	public sealed record TaskAutomationOptions(List<TaskAutomationOption> Types, List<TaskAutomationOption> Teams, List<TaskAutomationOption> Employees);

	/// One committed fact about one task, as the engine needs it.
	public sealed record TaskAutomationEvent(int CompanyId, int TaskId, string Trigger, string EventType, Guid EventUid);

	public interface ITaskAutomationService
	{
		Task<(List<TaskAutomationView> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default);
		Task<TaskAutomationRule?> GetAsync(int companyId, int id, CancellationToken ct = default);
		/// The choices the form offers: active types and teams, and the company's employees.
		Task<TaskAutomationOptions> OptionsAsync(int companyId, CancellationToken ct = default);
		Task<TaskAutomationSaveResult> SaveAsync(int companyId, TaskAutomationInput input, int actorEmployeeId, CancellationToken ct = default);
		Task<bool> DeleteAsync(int companyId, int id, int actorEmployeeId, CancellationToken ct = default);
		Task<(List<TaskAutomationRunRow> Rows, int Total)> RunsAsync(int companyId, int? ruleId, int page, int pageSize, CancellationToken ct = default);
		/// Runs every active rule of the event's company and trigger against the task. Returns how many rules ACTED.
		Task<int> RunForEventAsync(TaskAutomationEvent e, CancellationToken ct = default);
	}

	public sealed class TaskAutomationService : ITaskAutomationService
	{
		public const int MaxRulesPerCompany = 100, NameMax = 150, MaxDueDays = 365, MaxPerTask = 10;
		public static readonly TimeSpan LoopWindow = TimeSpan.FromMinutes(10);
		public static readonly string[] Priorities = { "Low", "Normal", "High", "Urgent" };
		public static readonly string[] Statuses = { TaskStatuses.New, TaskStatuses.InProgress, TaskStatuses.Done };

		private readonly CrossDbContext _db;
		private readonly ITaskBulkService _bulk;
		private readonly ITaskNotificationService _notify;
		private readonly Func<DateTime> _utcNow;

		public TaskAutomationService(CrossDbContext db, ITaskBulkService bulk, ITaskNotificationService notify)
			: this(db, bulk, notify, () => DateTime.UtcNow) { }

		public TaskAutomationService(CrossDbContext db, ITaskBulkService bulk, ITaskNotificationService notify, Func<DateTime> utcNow)
		{ _db = db; _bulk = bulk; _notify = notify; _utcNow = utcNow; }

		/// Which trigger a Task.* event is, or null when no rule listens to it.
		public static string? TriggerFor(string? eventType) => eventType switch
		{
			TaskEvents.Created => TaskAutomationTriggers.Created,
			TaskEvents.StatusChanged => TaskAutomationTriggers.StatusChanged,
			TaskEvents.Completed => TaskAutomationTriggers.Completed,
			TaskEvents.BecameOverdue => TaskAutomationTriggers.BecameOverdue,
			TaskEvents.Assigned or TaskEvents.Reassigned or TaskEvents.AssignedToTeam or TaskEvents.Claimed => TaskAutomationTriggers.Assigned,
			_ => null,
		};

		// ------------------------------------------------------------------ reads
		public async Task<(List<TaskAutomationView> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			if (companyId <= 0) return (new(), 0);
			var src = _db.TaskAutomationRules.AsNoTracking().Where(r => r.CompanyId == companyId && r.DeletedAt == null);
			string term = (q ?? "").Trim();
			if (term.Length > 0)
				src = src.Where(r => r.NameAr.Contains(term) || (r.NameEn != null && r.NameEn.Contains(term)));
			int total = await src.CountAsync(ct);
			page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
			var rules = await src.OrderByDescending(r => r.IsActive).ThenBy(r => r.NameAr).ThenBy(r => r.ID)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			if (rules.Count == 0) return (new(), total);

			var ruleIds = rules.Select(r => r.ID).ToList();
			var typeCodes = rules.Where(r => r.CondTaskTypeCode != null).Select(r => r.CondTaskTypeCode!).Distinct().ToList();
			var teamIds = rules.Where(r => r.CondTeamId != null).Select(r => r.CondTeamId!.Value).Distinct().ToList();
			var empIds = rules.SelectMany(r => new[] { r.ActAssigneeEmployeeId, r.ActNotifyEmployeeId }).Where(i => i != null).Select(i => i!.Value).Distinct().ToList();

			var types = await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && typeCodes.Contains(t.Code))
				.Select(t => new { t.Code, t.NameAr, t.NameEn }).ToDictionaryAsync(t => t.Code, ct);
			var teams = await _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == companyId && teamIds.Contains(t.ID))
				.Select(t => new { t.ID, t.NameAr, t.NameEn }).ToDictionaryAsync(t => t.ID, ct);
			var emps = await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && empIds.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, ct);
			var stats = await _db.TaskAutomationRuns.AsNoTracking().Where(r => r.CompanyId == companyId && ruleIds.Contains(r.RuleId))
				.GroupBy(r => r.RuleId)
				.Select(g => new { g.Key, Applied = g.Count(x => x.Outcome == TaskAutomationOutcomes.Applied), Last = g.Max(x => x.At) })
				.ToDictionaryAsync(g => g.Key, ct);

			var rows = rules.Select(r =>
			{
				var ty = r.CondTaskTypeCode != null && types.TryGetValue(r.CondTaskTypeCode, out var t) ? t : null;
				var tm = r.CondTeamId is int tid && teams.TryGetValue(tid, out var m) ? m : null;
				var asg = r.ActAssigneeEmployeeId is int aid && emps.TryGetValue(aid, out var a) ? a : null;
				var ntf = r.ActNotifyEmployeeId is int nid && emps.TryGetValue(nid, out var n) ? n : null;
				var st = stats.TryGetValue(r.ID, out var s) ? s : null;
				return new TaskAutomationView(r,
					ty?.NameAr ?? r.CondTaskTypeCode, DisplayName.Or(ty?.NameEn, ty?.NameAr ?? r.CondTaskTypeCode),
					tm?.NameAr, tm == null ? null : DisplayName.Or(tm.NameEn, tm.NameAr),
					asg?.FullName, asg == null ? null : DisplayName.Or(asg.FullNameEn, asg.FullName),
					ntf?.FullName, ntf == null ? null : DisplayName.Or(ntf.FullNameEn, ntf.FullName),
					st?.Applied ?? 0, st?.Last);
			}).ToList();
			return (rows, total);
		}

		public async Task<TaskAutomationOptions> OptionsAsync(int companyId, CancellationToken ct = default)
		{
			var types = (await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && t.IsActive)
				.Select(t => new { t.Code, t.NameAr, t.NameEn }).ToListAsync(ct))
				.Select(t => new TaskAutomationOption(t.Code, t.NameAr, DisplayName.Or(t.NameEn, t.NameAr))).OrderBy(o => o.Ar).ToList();
			var teams = (await _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == companyId && t.IsActive)
				.Select(t => new { t.ID, t.NameAr, t.NameEn }).ToListAsync(ct))
				.Select(t => new TaskAutomationOption(t.ID.ToString(System.Globalization.CultureInfo.InvariantCulture), t.NameAr, DisplayName.Or(t.NameEn, t.NameAr)))
				.OrderBy(o => o.Ar).ToList();
			var emps = (await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.FullName != null && e.FullName != "")
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct))
				.Select(e => new TaskAutomationOption(e.ID.ToString(System.Globalization.CultureInfo.InvariantCulture), e.FullName!, DisplayName.Or(e.FullNameEn, e.FullName)))
				.OrderBy(o => o.Ar).ToList();
			return new TaskAutomationOptions(types, teams, emps);
		}

		public Task<TaskAutomationRule?> GetAsync(int companyId, int id, CancellationToken ct = default) =>
			_db.TaskAutomationRules.AsNoTracking().FirstOrDefaultAsync(r => r.CompanyId == companyId && r.ID == id && r.DeletedAt == null, ct);

		public async Task<(List<TaskAutomationRunRow> Rows, int Total)> RunsAsync(int companyId, int? ruleId, int page, int pageSize, CancellationToken ct = default)
		{
			if (companyId <= 0) return (new(), 0);
			var src = _db.TaskAutomationRuns.AsNoTracking().Where(r => r.CompanyId == companyId);
			if (ruleId is int rid) src = src.Where(r => r.RuleId == rid);
			int total = await src.CountAsync(ct);
			page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
			var rows = await (from r in src
							  join rule in _db.TaskAutomationRules.AsNoTracking() on r.RuleId equals rule.ID
							  join t in _db.TaskItems.AsNoTracking() on r.TaskId equals t.ID into tj
							  from t in tj.DefaultIfEmpty()
							  orderby r.ID descending
							  select new TaskAutomationRunRow(r.ID, r.RuleId, rule.NameAr, rule.NameEn, r.TaskId,
								  t != null ? t.Title : null, t != null ? t.TitleEn : null,
								  r.EventType, r.Outcome, r.DetailAr, r.DetailEn, r.At))
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			return (rows, total);
		}

		// ------------------------------------------------------------------ writes
		public async Task<TaskAutomationSaveResult> SaveAsync(int companyId, TaskAutomationInput input, int actorEmployeeId, CancellationToken ct = default)
		{
			var res = new TaskAutomationSaveResult();
			if (companyId <= 0) return res.Add("form", "لم تُحدَّد الشركة.", "The company is not resolved.");

			string nameAr = (input.NameAr ?? "").Trim();
			string? nameEn = string.IsNullOrWhiteSpace(input.NameEn) ? null : input.NameEn.Trim();
			if (nameAr.Length == 0) res.Add("nameAr", "اكتب اسم القاعدة.", "Write the rule's name.");
			else if (nameAr.Length > NameMax) res.Add("nameAr", $"الاسم أطول من {NameMax} حرفًا.", $"The name is longer than {NameMax} characters.");
			if (nameEn != null && nameEn.Length > NameMax) res.Add("nameEn", $"الاسم أطول من {NameMax} حرفًا.", $"The name is longer than {NameMax} characters.");

			string trigger = (input.Trigger ?? "").Trim();
			if (!TaskAutomationTriggers.IsKnown(trigger)) res.Add("trigger", "اختر متى تعمل القاعدة.", "Choose when the rule runs.");

			string? condType = Blank(input.CondTaskTypeCode);
			if (condType != null && !await _db.TaskTypes.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.Code == condType && t.IsActive, ct))
				res.Add("condType", "نوع المهمة غير موجود في هذه الشركة.", "The task type does not exist in this company.");
			string? condPriority = Blank(input.CondPriority);
			if (condPriority != null && !Priorities.Contains(condPriority)) res.Add("condPriority", "اختر الأولوية.", "Choose the priority.");
			int? condTeam = input.CondTeamId > 0 ? input.CondTeamId : null;
			if (condTeam != null && !await _db.TaskTeams.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.ID == condTeam && t.IsActive, ct))
				res.Add("condTeam", "الفريق غير موجود في هذه الشركة.", "The team does not exist in this company.");
			string? condStatus = Blank(input.CondStatus);
			if (condStatus != null)
			{
				if (trigger != TaskAutomationTriggers.StatusChanged)
					res.Add("condStatus", "شرط الحالة يخص «عند تغيّر الحالة» فقط.", "The status condition belongs to «when the status changes» only.");
				else if (!Statuses.Contains(condStatus)) res.Add("condStatus", "اختر الحالة.", "Choose the status.");
			}

			string? actStatus = Blank(input.ActStatus);
			if (actStatus != null && !Statuses.Contains(actStatus)) res.Add("actStatus", "اختر الحالة.", "Choose the status.");
			else if (actStatus != null && trigger == TaskAutomationTriggers.StatusChanged && condStatus == actStatus)
				res.Add("actStatus", "الحالة المطلوبة هي نفسها التي تُشغّل القاعدة.", "The status to set is the one that starts the rule.");
			string? actPriority = Blank(input.ActPriority);
			if (actPriority != null && !Priorities.Contains(actPriority)) res.Add("actPriority", "اختر الأولوية.", "Choose the priority.");
			int? actAssignee = input.ActAssigneeEmployeeId > 0 ? input.ActAssigneeEmployeeId : null;
			if (actAssignee != null && !await EmployeeInCompanyAsync(companyId, actAssignee.Value, ct))
				res.Add("actAssignee", "الموظف غير موجود في هذه الشركة.", "The employee is not in this company.");
			int? actNotify = input.ActNotifyEmployeeId > 0 ? input.ActNotifyEmployeeId : null;
			if (actNotify != null && !await EmployeeInCompanyAsync(companyId, actNotify.Value, ct))
				res.Add("actNotify", "الموظف غير موجود في هذه الشركة.", "The employee is not in this company.");
			int? actDue = null;
			string dueText = (input.ActDueWorkingDays ?? "").Trim();
			if (dueText.Length > 0)
			{
				if (!int.TryParse(dueText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int d) || d > MaxDueDays)
					res.Add("actDue", $"عدد أيام العمل من 0 إلى {MaxDueDays}، أو اتركه فارغًا.", $"Working days from 0 to {MaxDueDays}, or leave it empty.");
				else actDue = d;
			}
			if (actStatus == null && actPriority == null && actAssignee == null && actDue == null && actNotify == null && !res.Errors.Keys.Any(k => k.StartsWith("act", StringComparison.Ordinal)))
				res.Add("actions", "اختر إجراءً واحدًا على الأقل.", "Choose at least one action.");

			TaskAutomationRule? rule = null;
			if (input.Id is int id && id > 0)
			{
				rule = await _db.TaskAutomationRules.FirstOrDefaultAsync(r => r.CompanyId == companyId && r.ID == id && r.DeletedAt == null, ct);
				if (rule == null) res.Add("form", "القاعدة غير موجودة.", "The rule does not exist.");
			}
			else if (await _db.TaskAutomationRules.CountAsync(r => r.CompanyId == companyId && r.DeletedAt == null, ct) >= MaxRulesPerCompany)
				res.Add("form", $"بلغت الشركة الحد الأقصى: {MaxRulesPerCompany} قاعدة.", $"The company has reached the limit of {MaxRulesPerCompany} rules.");
			if (!res.Ok) return res;

			var now = _utcNow();
			if (rule == null)
			{
				rule = new TaskAutomationRule { CompanyId = companyId, CreatedByEmployeeId = actorEmployeeId, CreatedAt = now };
				_db.TaskAutomationRules.Add(rule);
			}
			else { rule.UpdatedByEmployeeId = actorEmployeeId; rule.UpdatedAt = now; }

			rule.NameAr = nameAr; rule.NameEn = nameEn; rule.IsActive = input.IsActive; rule.TriggerEvent = trigger;
			rule.CondTaskTypeCode = condType; rule.CondPriority = condPriority; rule.CondTeamId = condTeam; rule.CondStatus = condStatus;
			rule.ActStatus = actStatus; rule.ActPriority = actPriority; rule.ActAssigneeEmployeeId = actAssignee;
			rule.ActDueWorkingDays = actDue; rule.ActNotifyEmployeeId = actNotify;
			await _db.SaveChangesAsync(ct);
			res.Id = rule.ID;
			return res;
		}

		public async Task<bool> DeleteAsync(int companyId, int id, int actorEmployeeId, CancellationToken ct = default)
		{
			var rule = await _db.TaskAutomationRules.FirstOrDefaultAsync(r => r.CompanyId == companyId && r.ID == id && r.DeletedAt == null, ct);
			if (rule == null) return false;
			rule.DeletedAt = _utcNow(); rule.IsActive = false; rule.UpdatedByEmployeeId = actorEmployeeId; rule.UpdatedAt = rule.DeletedAt;
			await _db.SaveChangesAsync(ct);
			return true;
		}

		// ------------------------------------------------------------------ engine
		public async Task<int> RunForEventAsync(TaskAutomationEvent e, CancellationToken ct = default)
		{
			if (e.CompanyId <= 0 || e.TaskId <= 0 || !TaskAutomationTriggers.IsKnown(e.Trigger)) return 0;
			var rules = await _db.TaskAutomationRules.AsNoTracking()
				.Where(r => r.CompanyId == e.CompanyId && r.IsActive && r.DeletedAt == null && r.TriggerEvent == e.Trigger)
				.OrderBy(r => r.ID).ToListAsync(ct);
			if (rules.Count == 0) return 0;

			int acted = 0;
			foreach (var rule in rules)
			{
				// Read the task FRESH for every rule: an earlier rule may just have changed it.
				var task = await _db.TaskItems.AsNoTracking().FirstOrDefaultAsync(t => t.ID == e.TaskId && t.CompanyId == e.CompanyId, ct);
				if (task == null) return acted;
				if (await _db.TaskAutomationRuns.AsNoTracking().AnyAsync(r => r.RuleId == rule.ID && r.EventUid == e.EventUid, ct)) continue;
				if (!Matches(rule, task)) continue;

				var now = _utcNow();
				var since = now - LoopWindow;
				var applied = _db.TaskAutomationRuns.AsNoTracking()
					.Where(r => r.RuleId == rule.ID && r.TaskId == task.ID && r.Outcome == TaskAutomationOutcomes.Applied);
				if (await applied.AnyAsync(r => r.At >= since, ct) || await applied.CountAsync(ct) >= MaxPerTask)
				{
					await LogAsync(rule, e, TaskAutomationOutcomes.LoopGuard,
						"توقفت القاعدة عن هذه المهمة لتجنّب حلقة متكررة.", "The rule stopped on this task to avoid a loop.", now, ct);
					continue;
				}

				var (changed, refusedAr, refusedEn) = await ApplyAsync(rule, task, e, ct);
				string outcome = changed ? TaskAutomationOutcomes.Applied
					: refusedAr.Count > 0 ? TaskAutomationOutcomes.Refused : TaskAutomationOutcomes.Unchanged;
				await LogAsync(rule, e, outcome,
					refusedAr.Count > 0 ? Clip(string.Join(" ", refusedAr)) : null,
					refusedEn.Count > 0 ? Clip(string.Join(" ", refusedEn)) : null, now, ct);
				if (changed) acted++;
			}
			return acted;
		}

		public static bool Matches(TaskAutomationRule rule, TaskItem task) =>
			(rule.CondTaskTypeCode == null || string.Equals(rule.CondTaskTypeCode, task.TaskTypeCode, StringComparison.Ordinal))
			&& (rule.CondPriority == null || string.Equals(rule.CondPriority, task.Priority, StringComparison.Ordinal))
			&& (rule.CondTeamId == null || rule.CondTeamId == task.AssigneeTeamId)
			&& (rule.CondStatus == null || string.Equals(rule.CondStatus, task.Status, StringComparison.Ordinal));

		private async Task<(bool Changed, List<string> Ar, List<string> En)> ApplyAsync(TaskAutomationRule rule, TaskItem task, TaskAutomationEvent e, CancellationToken ct)
		{
			bool changed = false; var ar = new List<string>(); var en = new List<string>();
			Task<bool> Always(int _, string __) => Task.FromResult(true);

			async Task Op(string op, string value)
			{
				var r = await _bulk.ApplyAsync(e.CompanyId, new TaskBulkInput { Ids = new() { task.ID }, Op = op, Value = value }, 0, Always, ct);
				foreach (var err in r.Errors.Values) { ar.Add(err.Ar); en.Add(err.En); }
				foreach (var item in r.Items)
				{
					if (item.Ok && !item.Unchanged) changed = true;
					else if (!item.Ok) { ar.Add(item.ErrorAr ?? "تعذّر الإجراء."); en.Add(item.ErrorEn ?? "The action failed."); }
				}
			}

			if (rule.ActStatus != null) await Op(TaskBulkOps.Status, rule.ActStatus);
			if (rule.ActPriority != null) await Op(TaskBulkOps.Priority, rule.ActPriority);
			if (rule.ActAssigneeEmployeeId is int asg) await Op(TaskBulkOps.Assignee, asg.ToString(System.Globalization.CultureInfo.InvariantCulture));
			if (rule.ActDueWorkingDays is int days)
			{
				var cal = await TaskWorkCalendar.LoadAsync(_db, e.CompanyId, ct);
				var today = DateTime.Today;
				var due = days == 0 ? (cal.IsWorkingDay(today) ? today : cal.NextWorkingDay(today)) : cal.AddWorkingDays(today, days);
				await Op(TaskBulkOps.Due, due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
			}
			if (rule.ActNotifyEmployeeId is int who)
			{
				var sent = await _notify.TaskAutomationNoticeAsync(task.ID, who, rule.ID, rule.NameAr, rule.NameEn ?? rule.NameAr, e.EventUid, ct);
				if (sent.Any(o => o.Delivered)) changed = true;
				else if (sent.Any(o => o.Result == "NotAuthorized"))
				{ ar.Add("لم يُرسَل التنبيه: الموظف ليس من هذه الشركة أو غير نشط."); en.Add("The notice was not sent: the employee is not active in this company."); }
			}
			return (changed, ar, en);
		}

		private async Task LogAsync(TaskAutomationRule rule, TaskAutomationEvent e, string outcome, string? detailAr, string? detailEn, DateTime at, CancellationToken ct)
		{
			var row = new TaskAutomationRun
			{
				CompanyId = e.CompanyId, RuleId = rule.ID, TaskId = e.TaskId, EventUid = e.EventUid, EventType = Clip(e.EventType, 80)!,
				Outcome = outcome, DetailAr = detailAr, DetailEn = detailEn, At = at,
			};
			_db.TaskAutomationRuns.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				_db.Entry(row).State = EntityState.Detached;
				// A second worker logged the same (rule, event) first: UX_TaskAutomationRuns_Rule_Event did its job.
				// Anything else is a real failure and goes back to the dispatcher, which retries.
				if (!await _db.TaskAutomationRuns.AsNoTracking().AnyAsync(r => r.RuleId == rule.ID && r.EventUid == e.EventUid, ct)) throw;
				return;
			}
			_db.Entry(row).State = EntityState.Detached;
		}

		private async Task<bool> EmployeeInCompanyAsync(int companyId, int id, CancellationToken ct) =>
			await _db.Employee.AsNoTracking().AnyAsync(x => x.ID == id && x.EmpCompanyID == companyId, ct);

		private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
		private static string? Clip(string? s, int max = 400) => s == null ? null : s.Length <= max ? s : s[..max];
	}
}
