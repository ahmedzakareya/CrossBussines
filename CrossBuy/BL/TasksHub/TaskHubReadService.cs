using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// READ ROWS FOR THE ASK SURFACES  (Tasks Hub step 5, design §6)
	//
	// Two flat, primitive-only, bounded row sets the AI tab phrases. Tasks owns every number; the AI
	// tab never computes a duration and never decides who may see what.
	//
	//   * tasks.work      one row per task in the window: what it is, who holds it, how long it took
	//                     or has taken, against which baseline.
	//   * tasks.activity  who did what, aggregated server-side by (day, actor, event type, subject).
	//
	// AUTHORITY IS THE TASK READ AUTHORIZER, ONCE. Work rows are exactly the tasks the caller may list.
	// Activity rows are the business events ON those tasks or ON the records those tasks point at -
	// the same visibility, never a second rule. An event about a record no visible task points at is
	// not shown, however harmless it looks: "who did what" is the most sensitive thing this hub says.
	//
	// BILINGUAL PAIRS ARE NEVER COLLAPSED. Every display name comes as …Ar and …En; the reply language
	// follows the MESSAGE, which only the AI tab knows.
	//
	// THE ENVELOPE SAYS WHAT WAS SERVED. Clamping and truncation are always reported, because "nobody"
	// said from a clipped window is the failure this exists to prevent.
	// =============================================================================================
	public sealed record TaskHubEnvelope<T>(
		IReadOnlyList<T> Rows, DateTime ServedFrom, DateTime ServedTo, bool WindowClamped, bool Truncated, string DurationBasis);

	public sealed record TaskWorkRow
	{
		public int TaskId { get; init; }
		public string TitleAr { get; init; } = "";
		public string? TitleEn { get; init; }
		public string? TaskTypeCode { get; init; }
		public string? TaskTypeNameAr { get; init; }
		public string? TaskTypeNameEn { get; init; }
		public string? Module { get; init; }
		public string Status { get; init; } = "";
		public bool IsOverdue { get; init; }
		public bool IsOverrun { get; init; }
		public decimal? OverrunRatio { get; init; }
		/// Ids for the hub screen's filters and faces; never shown as text.
		public int? AssigneeEmployeeId { get; init; }
		public int? AssigneeTeamId { get; init; }
		public string? AssigneeNameAr { get; init; }
		public string? AssigneeNameEn { get; init; }
		public string? TeamNameAr { get; init; }
		public string? TeamNameEn { get; init; }
		/// The assignee's branch and department, for the hub's filters (the owner's "by branch, by department").
		public int? BranchId { get; init; }
		public string? BranchNameAr { get; init; }
		public string? BranchNameEn { get; init; }
		public int? DepartmentId { get; init; }
		public string? DepartmentNameAr { get; init; }
		public string? DepartmentNameEn { get; init; }
		public string Origin { get; init; } = TaskOrigins.Manual;
		public DateTime CreatedAt { get; init; }
		public DateTime? StartedAt { get; init; }
		public DateTime? CompletedAt { get; init; }
		public DateTime? DueDate { get; init; }
		public int ElapsedMinutes { get; init; }
		public int? MedianMinutes { get; init; }
		public int? P90Minutes { get; init; }
		public int SampleSize { get; init; }
		public string Baseline { get; init; } = TaskBaselines.None;
		public bool CountsForProductivity { get; init; } = true;
		public string? SourceType { get; init; }
		public string? SourceLabelAr { get; init; }
		public string? SourceLabelEn { get; init; }
	}

	public sealed record TaskActivityRow
	{
		public int ActorEmployeeId { get; init; }
		public DateTime Day { get; init; }
		public string? ActorNameAr { get; init; }
		public string? ActorNameEn { get; init; }
		public string EventType { get; init; } = "";
		public string EventLabelAr { get; init; } = "";
		public string EventLabelEn { get; init; } = "";
		public string? Module { get; init; }
		public string? SubjectLabelAr { get; init; }
		public string? SubjectLabelEn { get; init; }
		public int Count { get; init; }
		/// No generic quantity exists across event types; null rather than a guessed number.
		public decimal? Quantity { get; init; }
		public string SourceType { get; init; } = "";
	}

	public interface ITaskHubReadService
	{
		Task<TaskHubEnvelope<TaskWorkRow>> WorkAsync(AskScope scope, DateTime? from, DateTime? to, CancellationToken ct = default);
		Task<TaskHubEnvelope<TaskActivityRow>> ActivityAsync(AskScope scope, DateTime? from, DateTime? to, CancellationToken ct = default);
	}

	public sealed class TaskHubReadService : ITaskHubReadService
	{
		public const int DefaultWindowDays = 30;
		public const int MaxWindowDays = 366;
		public const int MaxRows = 500;
		/// Events read before aggregation. Beyond it the activity is reported Truncated.
		public const int MaxEvents = 20000;

		private readonly CrossDbContext _db;
		private readonly ITaskReadAuthorizer _authorizer;
		private readonly ITaskDurationStats _stats;
		private readonly IEntityRegistry _registry;
		private readonly Func<DateTime> _now;

		public TaskHubReadService(CrossDbContext db, ITaskReadAuthorizer authorizer, ITaskDurationStats stats, IEntityRegistry registry)
			: this(db, authorizer, stats, registry, () => DateTime.UtcNow) { }

		public TaskHubReadService(CrossDbContext db, ITaskReadAuthorizer authorizer, ITaskDurationStats stats, IEntityRegistry registry, Func<DateTime> utcNow)
		{ _db = db; _authorizer = authorizer; _stats = stats; _registry = registry; _now = utcNow; }

		/// The window actually served: default 30 days ending now, at most 366, reversed ends swapped.
		public static (DateTime From, DateTime To, bool Clamped) Window(DateTime? from, DateTime? to, DateTime now)
		{
			var end = to ?? now;
			var start = from ?? end.AddDays(-DefaultWindowDays);
			if (start > end) (start, end) = (end, start);
			bool clamped = false;
			if ((end - start).TotalDays > MaxWindowDays) { start = end.AddDays(-MaxWindowDays); clamped = true; }
			return (start, end, clamped);
		}

		private async Task<IQueryable<TaskItem>?> VisibleAsync(AskScope scope, CancellationToken ct)
		{
			var authorization = await _authorizer.ForListAsync(ct);
			if (authorization == null || scope.CompanyId <= 0 || authorization.Context.CompanyId != scope.CompanyId) return null;
			var q = await _authorizer.ApplyAsync(_db.TaskItems.AsNoTracking(), authorization, ct);
			return q.Where(t => t.CompanyId == scope.CompanyId);
		}

		// -----------------------------------------------------------------------------------------
		public async Task<TaskHubEnvelope<TaskWorkRow>> WorkAsync(AskScope scope, DateTime? from, DateTime? to, CancellationToken ct = default)
		{
			var now = _now();
			var (start, end, clamped) = Window(from, to, now);
			var visible = await VisibleAsync(scope, ct);
			if (visible == null) return new(Array.Empty<TaskWorkRow>(), start, end, clamped, false, TaskDurationBasis);

			// IN THE WINDOW: created in it, completed in it, or still open at its end (open work is
			// always current). Open first, then the most recently finished.
			var picked = await visible
				.Where(t => (t.CreatedAt >= start && t.CreatedAt < end)
					|| (t.CompletedAt >= start && t.CompletedAt < end)
					|| (t.Status != TaskStatuses.Done && t.CreatedAt < end))
				.OrderBy(t => t.Status == TaskStatuses.Done ? 1 : 0)
				.ThenByDescending(t => t.CompletedAt ?? t.CreatedAt)
				.ThenBy(t => t.ID)
				.Take(MaxRows + 1)
				.Select(t => new
				{
					t.ID, t.Title, t.TitleEn, t.TaskTypeCode, t.Status, t.AssigneeEmployeeId, t.AssigneeTeamId, t.Origin,
					t.CreatedAt, t.StartedAt, t.CompletedAt, t.DueDate, t.CountsForProductivity, t.EntityType, t.EntityId, t.HoldApprovedAtUtc,
				})
				.ToListAsync(ct);
			bool truncated = picked.Count > MaxRows;
			if (truncated) picked = picked.Take(MaxRows).ToList();

			var co = scope.CompanyId;
			var people = picked.Where(p => p.AssigneeEmployeeId > 0).Select(p => p.AssigneeEmployeeId).Distinct().ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => people.Contains(e.ID) && e.EmpCompanyID == co)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.BranchID, e.DepartmentID }).ToDictionaryAsync(e => e.ID, ct);
			// Branches: Name is ENGLISH and NameAr is Arabic (the table is inverted). Departments are org
			// nodes; the company filter on Hierarchicals keeps them to this company.
			var branchIds = names.Values.Where(e => e.BranchID != null).Select(e => e.BranchID!.Value).Distinct().ToList();
			var branches = await _db.Branches.AsNoTracking().Where(br => branchIds.Contains(br.ID) && br.CompanyID == co)
				.Select(br => new { br.ID, br.Name, br.NameAr }).ToDictionaryAsync(br => br.ID, ct);
			var deptIds = names.Values.Where(e => e.DepartmentID != null).Select(e => e.DepartmentID!.Value).Distinct().ToList();
			var depts = await _db.Hierarchicals.AsNoTracking().Where(h => deptIds.Contains(h.H_ID))
				.Select(h => new { h.H_ID, h.H_Name, h.H_NameEn }).ToDictionaryAsync(h => h.H_ID, ct);
			var teamIds = picked.Where(p => p.AssigneeTeamId != null).Select(p => p.AssigneeTeamId!.Value).Distinct().ToList();
			var teams = await _db.TaskTeams.AsNoTracking().Where(t => teamIds.Contains(t.ID) && t.CompanyId == co)
				.Select(t => new { t.ID, t.NameAr, t.NameEn }).ToDictionaryAsync(t => t.ID, ct);
			var codes = picked.Where(p => p.TaskTypeCode != null).Select(p => p.TaskTypeCode!).Distinct().ToList();
			var types = await _db.TaskTypes.AsNoTracking().Where(t => codes.Contains(t.Code) && t.CompanyId == co)
				.Select(t => new { t.Code, t.NameAr, t.NameEn, t.Module }).ToDictionaryAsync(t => t.Code, ct);

			// Open tasks: the duration service measures them (elapsed, overrun, baseline) in one call.
			var openIds = picked.Where(p => p.Status != TaskStatuses.Done).Select(p => p.ID).ToList();
			var open = openIds.Count == 0 ? new Dictionary<int, TaskOverrun>() : await _stats.ForOpenTasksAsync(co, openIds, ct);
			// Done tasks: elapsed from their own times; the baseline per (type, assignee, team), cached.
			var baselines = new Dictionary<(string?, int, int?), TaskDurationBaseline>();
			// Same basis as the baselines: hold time is taken out (TaskHoldTime).
			var doneHeld = await TaskHoldTime.MinutesAsync(_db, co, picked.Where(p => p.Status == TaskStatuses.Done)
				.Select(p => (p.ID, p.StartedAt ?? p.CreatedAt, p.CompletedAt ?? now, p.HoldApprovedAtUtc)).ToList(), ct);

			var rows = new List<TaskWorkRow>(picked.Count);
			foreach (var p in picked)
			{
				TaskDurationBaseline? b; int elapsed; bool overrun = false; decimal? ratio = null;
				bool overdue = TaskStatuses.IsOverdue(p.DueDate, p.Status, now);
				if (open.TryGetValue(p.ID, out var m))
				{
					b = m.Baseline; elapsed = m.ElapsedMinutes; overrun = m.IsOverrun; ratio = m.OverrunRatio; overdue = m.IsOverdue;
				}
				else
				{
					var finished = p.CompletedAt ?? now;
					elapsed = Math.Max(0, (int)(finished - (p.StartedAt ?? p.CreatedAt)).TotalMinutes - doneHeld.GetValueOrDefault(p.ID));
					var key = (p.TaskTypeCode, p.AssigneeEmployeeId, p.AssigneeTeamId);
					if (!baselines.TryGetValue(key, out b))
						baselines[key] = b = await _stats.BaselineAsync(co, p.TaskTypeCode, p.AssigneeEmployeeId > 0 ? p.AssigneeEmployeeId : null, p.AssigneeTeamId, ct);
					if (b.MedianMinutes is int med && med > 0) ratio = Math.Round((decimal)elapsed / med, 2);
					overrun = b.P90Minutes is int p90 && elapsed > p90;
				}
				names.TryGetValue(p.AssigneeEmployeeId, out var who);
				var br = who?.BranchID is int bid && branches.TryGetValue(bid, out var bx) ? bx : null;
				var dp = who?.DepartmentID is int did && depts.TryGetValue(did, out var dx) ? dx : null;
				var team = p.AssigneeTeamId is int tid && teams.TryGetValue(tid, out var tm) ? tm : null;
				var type = p.TaskTypeCode != null && types.TryGetValue(p.TaskTypeCode, out var ty) ? ty : null;
				var (srcAr, srcEn, module) = Source(p.EntityType, p.EntityId);
				rows.Add(new TaskWorkRow
				{
					TaskId = p.ID, TitleAr = p.Title, TitleEn = p.TitleEn,
					TaskTypeCode = p.TaskTypeCode, TaskTypeNameAr = type?.NameAr, TaskTypeNameEn = type?.NameEn,
					Module = type?.Module ?? module,
					Status = p.Status, IsOverdue = overdue, IsOverrun = overrun, OverrunRatio = ratio,
					AssigneeEmployeeId = p.AssigneeEmployeeId > 0 ? p.AssigneeEmployeeId : null, AssigneeTeamId = p.AssigneeTeamId,
					AssigneeNameAr = who?.FullName, AssigneeNameEn = who == null ? null : (who.FullNameEn ?? who.FullName),
					TeamNameAr = team?.NameAr, TeamNameEn = team == null ? null : (team.NameEn ?? team.NameAr),
					BranchId = br?.ID, BranchNameAr = br == null ? null : (br.NameAr ?? br.Name), BranchNameEn = br == null ? null : (br.Name ?? br.NameAr),
					DepartmentId = dp?.H_ID, DepartmentNameAr = dp == null ? null : (dp.H_Name ?? dp.H_NameEn), DepartmentNameEn = dp == null ? null : (dp.H_NameEn ?? dp.H_Name),
					Origin = TaskOrigins.IsKnown(p.Origin) ? p.Origin! : TaskOrigins.Manual,
					CreatedAt = p.CreatedAt, StartedAt = p.StartedAt, CompletedAt = p.CompletedAt, DueDate = p.DueDate,
					ElapsedMinutes = elapsed, MedianMinutes = b.MedianMinutes, P90Minutes = b.P90Minutes, SampleSize = b.SampleSize, Baseline = b.Baseline,
					CountsForProductivity = p.CountsForProductivity ?? true,
					SourceType = string.IsNullOrEmpty(p.EntityType) ? null : p.EntityType, SourceLabelAr = srcAr, SourceLabelEn = srcEn,
				});
			}
			return new(rows, start, end, clamped, truncated, TaskDurationBasis);
		}

		// -----------------------------------------------------------------------------------------
		public async Task<TaskHubEnvelope<TaskActivityRow>> ActivityAsync(AskScope scope, DateTime? from, DateTime? to, CancellationToken ct = default)
		{
			var (start, end, clamped) = Window(from, to, _now());
			var visible = await VisibleAsync(scope, ct);
			if (visible == null) return new(Array.Empty<TaskActivityRow>(), start, end, clamped, false, TaskDurationBasis);

			var co = scope.CompanyId;
			string taskCode = EntityRegistry.Task;
			// The events ON a visible task, or ON a record a visible task points at. EXISTS subqueries,
			// composed onto the authorizer's own query, so visibility is decided in one place.
			var events = await _db.BusinessEvents.AsNoTracking()
				.Where(e => e.CompanyID == co && e.CreatedAt >= start && e.CreatedAt < end && e.ActorEmployeeId != null)
				.Where(e => (e.EntityType == taskCode && visible.Any(t => t.ID == e.EntityId))
					|| visible.Any(t => t.EntityType == e.EntityType && t.EntityId == e.EntityId))
				.OrderByDescending(e => e.EventId)
				.Take(MaxEvents + 1)
				.Select(e => new { e.CreatedAt, Actor = e.ActorEmployeeId!.Value, e.EventType, e.EntityType, e.EntityId })
				.ToListAsync(ct);
			bool truncated = events.Count > MaxEvents;
			if (truncated) events = events.Take(MaxEvents).ToList();

			var groups = events
				.GroupBy(e => (Day: e.CreatedAt.Date, e.Actor, e.EventType, e.EntityType, e.EntityId))
				.Select(g => (g.Key, Count: g.Count()))
				.OrderByDescending(g => g.Key.Day).ThenByDescending(g => g.Count)
				.ToList();
			if (groups.Count > MaxRows) { groups = groups.Take(MaxRows).ToList(); truncated = true; }

			var actors = groups.Select(g => g.Key.Actor).Distinct().ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => actors.Contains(e.ID) && e.EmpCompanyID == co)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, ct);
			var taskIds = groups.Where(g => g.Key.EntityType == taskCode).Select(g => g.Key.EntityId).Distinct().ToList();
			var titles = await _db.TaskItems.AsNoTracking().Where(t => taskIds.Contains(t.ID) && t.CompanyId == co)
				.Select(t => new { t.ID, t.Title, t.TitleEn }).ToDictionaryAsync(t => t.ID, ct);

			var rows = groups.Select(g =>
			{
				names.TryGetValue(g.Key.Actor, out var who);
				string? subAr, subEn, module;
				if (g.Key.EntityType == taskCode && titles.TryGetValue(g.Key.EntityId, out var tt))
				{ subAr = tt.Title; subEn = tt.TitleEn ?? tt.Title; module = "Tasks"; }
				else (subAr, subEn, module) = Source(g.Key.EntityType, g.Key.EntityId);
				var (lAr, lEn) = EventLabel(g.Key.EventType);
				return new TaskActivityRow
				{
					Day = g.Key.Day, ActorEmployeeId = g.Key.Actor, ActorNameAr = who?.FullName, ActorNameEn = who == null ? null : (who.FullNameEn ?? who.FullName),
					EventType = g.Key.EventType, EventLabelAr = lAr, EventLabelEn = lEn, Module = module,
					SubjectLabelAr = subAr, SubjectLabelEn = subEn, Count = g.Count, Quantity = null, SourceType = g.Key.EntityType,
				};
			}).ToList();
			return new(rows, start, end, clamped, truncated, TaskDurationBasis);
		}

		private const string TaskDurationBasis = TaskHoldTime.Basis;

		/// A record's kind and number, from the registry: "طلب استشارة #4". Never a patient's name.
		private (string? Ar, string? En, string? Module) Source(string? entityType, int? entityId)
		{
			if (string.IsNullOrEmpty(entityType) || entityId is not int id || id <= 0) return (null, null, null);
			if (!_registry.TryGetDefinition(entityType, out var d) || d == null) return (entityType + " #" + id, entityType + " #" + id, null);
			return (d.DisplayNameAr + " #" + id, d.DisplayNameEn + " #" + id, d.Module);
		}

		/// Labels for the event types the hub produces; any other type falls back to its action word.
		public static (string Ar, string En) EventLabel(string eventType) => eventType switch
		{
			HospitalWorkEvents.EncounterSigned => ("وقّع الكشف", "Signed a consultation"),
			HospitalOrderWorkEvents.LabResulted => ("أدخل نتيجة تحليل", "Entered a lab result"),
			HospitalOrderWorkEvents.LabVerified => ("اعتمد نتيجة تحليل", "Verified a lab result"),
			HospitalOrderWorkEvents.RadScanned => ("أجرى فحص أشعة", "Performed an imaging scan"),
			HospitalOrderWorkEvents.RadSigned => ("وقّع تقرير أشعة", "Signed an imaging report"),
			HospitalOrderWorkEvents.RadDeviceArrived => ("سجّل جهاز الأشعة وصول المريض", "The imaging machine marked the patient arrived"),
			HospitalOrderWorkEvents.RadDeviceReturned => ("أعاد جهاز الأشعة الطلب إلى الانتظار", "The imaging machine returned the order to waiting"),
			HospitalStayWorkEvents.Admitted => ("قبِل مريضًا للتنويم", "Admitted a patient"),
			HospitalStayWorkEvents.Discharged => ("أخرج مريضًا", "Discharged a patient"),
			HospitalStayWorkEvents.SummarySigned => ("وقّع ملخص خروج", "Signed a discharge summary"),
			HospitalStayWorkEvents.PreauthRequested => ("طلب موافقة تأمين مسبقة", "Requested an insurance pre-authorization"),
			HospitalStayWorkEvents.PreauthDecided => ("سجّل ردّ التأمين على موافقة مسبقة", "Recorded the payer's pre-authorization answer"),
			HospitalWorkEvents.ConsultRequested => ("طلب استشارة", "Requested a consult"),
			HospitalWorkEvents.ConsultAccepted => ("قبل استشارة", "Accepted a consult"),
			HospitalWorkEvents.ConsultAnswered => ("ردّ على استشارة", "Answered a consult"),
			HospitalWorkEvents.ConsultCancelled => ("ألغى استشارة", "Cancelled a consult"),
			HospitalWorkEvents.ReferralSent => ("أرسل إحالة", "Sent a referral"),
			HospitalWorkEvents.ReferralAccepted => ("قبل إحالة", "Accepted a referral"),
			HospitalWorkEvents.ReferralCompleted => ("أنهى إحالة", "Completed a referral"),
			HospitalWorkEvents.ReferralDeclined => ("اعتذر عن إحالة", "Declined a referral"),
			HospitalWorkEvents.ReferralCancelled => ("ألغى إحالة", "Cancelled a referral"),
			HospitalWorkEvents.Dispensed => ("صرف وصفة", "Dispensed a prescription"),
			HospitalWorkEvents.Returned => ("استلم مرتجعًا", "Took back a return"),
			StockWorkEvents.TransferPosted => ("رحّل تحويلًا", "Posted a transfer"),
			StockWorkEvents.CountPosted => ("رحّل جردًا", "Posted a stock count"),
			StockWorkEvents.WriteOffPosted => ("رحّل إعدامًا", "Posted a write-off"),
			PosWorkEvents.ShiftClosed => ("أغلق وردية", "Closed a shift"),
			JournalEntryEvents.Posted => ("رحّل قيدًا يدويًّا", "Posted a manual entry"),
			JournalEntryEvents.PayrollPosted => ("رحّل مسير الرواتب", "Posted the payroll"),
			_ => ActionLabel(BusinessEventTypes.ActionOf(eventType)),
		};

		/// Any other event: its action word as a verb in both languages (the "On" column names the record).
		/// An action with no entry here reads as its words split ("FollowUpScheduled" -> "Follow up scheduled").
		public static (string Ar, string En) ActionLabel(string action) => action switch
		{
			"Created" => ("أنشأ", "Created"), "Updated" => ("عدّل", "Updated"), "Assigned" => ("أسند", "Assigned"),
			"AssignedToTeam" => ("أسند إلى فريق", "Assigned to a team"), "Claimed" => ("استلم من الطابور", "Took from the queue"),
			"StatusChanged" => ("غيّر الحالة", "Changed the status"), "Completed" => ("أنجز", "Completed"), "Cancelled" => ("ألغى", "Cancelled"),
			"Submitted" => ("قدّم", "Submitted"), "Approved" => ("اعتمد", "Approved"), "Rejected" => ("رفض", "Rejected"),
			"Requested" => ("طلب", "Requested"), "Accepted" => ("قبل", "Accepted"), "Declined" => ("اعتذر", "Declined"),
			"Posted" => ("رحّل", "Posted"), "Reversed" => ("عكس القيد", "Reversed"), "Released" => ("أطلق", "Released"),
			"Produced" => ("أنتج", "Produced"), "StageChanged" => ("نقل المرحلة", "Moved the stage"),
			"PriorityChanged" => ("غيّر الأولوية", "Changed the priority"),   // §15 0.2 (Task.PriorityChanged)
			"FollowUpScheduled" => ("جدول متابعة", "Scheduled a follow-up"), "BecameOverdue" => ("تأخرت", "Became overdue"),
			"HandoverRequested" => ("طلب تسليم المهمة", "Asked to hand over"), "HandoverWithdrawn" => ("سحب طلب التسليم", "Withdrew a handover"),
			"HandoverAccepted" => ("قبل استلام المهمة", "Accepted a handover"), "HandoverDeclined" => ("اعتذر عن الاستلام", "Declined a handover"),
			"Commented" => ("علّق", "Commented"), "Deleted" => ("حذف", "Deleted"), "Closed" => ("أغلق", "Closed"), "Reopened" => ("أعاد الفتح", "Reopened"),
			// §9.31 sweep: every action the product records today reads in Arabic on an Arabic screen (no "Responded" left in English)
			"Responded" => ("ردّ", "Responded"), "Rescheduled" => ("أعاد الجدولة", "Rescheduled"), "Resolved" => ("حلّ", "Resolved"),
			"Allocated" => ("خصّص", "Allocated"), "Maintained" => ("أجرى صيانة", "Maintained"), "MaintenanceScheduled" => ("جدول صيانة", "Scheduled maintenance"),
			"DocumentExpiryChanged" => ("حدّث انتهاء وثيقة", "Changed a document expiry"), "CashTransferred" => ("حوّل نقدية", "Transferred cash"),
			"Escalated" => ("صعّد", "Escalated"), "Answered" => ("أجاب", "Answered"), "Sent" => ("أرسل", "Sent"), "Signed" => ("وقّع", "Signed"),
			"Dispensed" => ("صرف", "Dispensed"), "Returned" => ("أرجع", "Returned"), "Verified" => ("اعتمد", "Verified"), "Decided" => ("قرّر", "Decided"),
			_ => (Words(action), Words(action)),
		};

		private static string Words(string action)
		{
			if (string.IsNullOrEmpty(action)) return action;
			var sb = new System.Text.StringBuilder(action.Length + 4);
			for (int i = 0; i < action.Length; i++)
			{
				if (i > 0 && char.IsUpper(action[i])) { sb.Append(' '); sb.Append(char.ToLowerInvariant(action[i])); }
				else sb.Append(action[i]);
			}
			return sb.ToString();
		}
	}
}
