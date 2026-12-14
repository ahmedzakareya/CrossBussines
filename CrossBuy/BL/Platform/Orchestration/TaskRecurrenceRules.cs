using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// RECURRING TASKS  (Tasks hub §10.2, slice 003)
	//
	// A definition (TaskRecurrences) says WHAT repeats and WHEN: every N days, every N weeks on chosen weekdays, or every N
	// months on a day of the month. On each day the calendar names, the generator raises ONE ordinary task through the
	// orchestration path, so assignment, team queues, the assignee's notice, escalation and productivity all behave as for
	// any other task. Linked back as (TaskRecurrence, id); deduped per day by TaskProjection:Recurring:{id}:{yyyyMMdd}:.
	//
	// DELIBERATE: a day the generator did not run on (server down) is NOT back-filled. Raising last Sunday's «جرد» today
	// would fake a history nobody lived; the missed day simply has no occurrence. An occurrence still open when the next
	// one is due is left alone: escalation already tells its manager it is late.
	// =============================================================================================
	public static class TaskRecurrenceSchedule
	{
		public static IReadOnlyList<int> WeekDaysOf(TaskRecurrence r)
		{
			var days = (r.WeekDays ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(x => int.TryParse(x, out var d) ? d : -1).Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList();
			return days.Count > 0 ? days : new[] { (int)r.StartDate.DayOfWeek };
		}

		private static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(int)d.DayOfWeek);   // Sunday

		/// Does the calendar raise an occurrence on this day?
		public static bool IsDue(TaskRecurrence r, DateTime day)
		{
			day = day.Date;
			var start = r.StartDate.Date;
			if (day < start || (r.EndDate is DateTime end && day > end.Date)) return false;
			int every = Math.Max(1, r.IntervalCount);
			switch (r.Frequency)
			{
				case TaskRecurrenceFrequencies.Daily:
					return (day - start).Days % every == 0;
				case TaskRecurrenceFrequencies.Weekly:
					if (!WeekDaysOf(r).Contains((int)day.DayOfWeek)) return false;
					return ((WeekStart(day) - WeekStart(start)).Days / 7) % every == 0;
				case TaskRecurrenceFrequencies.Monthly:
					int months = (day.Year - start.Year) * 12 + day.Month - start.Month;
					if (months % every != 0) return false;
					int want = Math.Min(r.MonthDay ?? start.Day, DateTime.DaysInMonth(day.Year, day.Month));
					return day.Day == want;
				default:
					return false;
			}
		}

		/// The first day on or after `from` that raises an occurrence, within a year and a bit; null when none.
		public static DateTime? NextOn(TaskRecurrence r, DateTime from)
		{
			var d = from.Date < r.StartDate.Date ? r.StartDate.Date : from.Date;
			for (int i = 0; i < 400; i++, d = d.AddDays(1))
			{
				if (r.EndDate is DateTime end && d > end.Date) return null;
				if (IsDue(r, d)) return d;
			}
			return null;
		}
	}

	public static class TaskRecurrenceKeys
	{
		public const string Rule = "Recurring";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string Base1(int id) => $"{Base}{id}:";
		public static string KeyFor(int id, DateTime day) => $"{Base}{id}:{day:yyyyMMdd}:";
	}

	public static class TaskRecurrenceFacts
	{
		public const string Due = EntityRegistry.TaskRecurrence + ".Due";
	}

	public sealed record TaskRecurrencePayload(DateTime Day, string? Title, string? TitleEn, string? Description, string? Priority,
		int AssigneeEmployeeId, string? TaskTypeCode, int DueAfterDays);

	public sealed class TaskRecurrenceRule : ITaskOrchestrationRule
	{
		public const string Rule = TaskRecurrenceKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0 || envelope.EventType != TaskRecurrenceFacts.Due) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			var day = (HospitalWorkEvents.DateOf(p, "day") ?? envelope.OccurredAt).Date;
			string title = HospitalWorkEvents.StringOf(p, "title") is { Length: > 0 } t ? t : "#" + id;
			string titleEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "titleEn"), title);
			int assignee = HospitalWorkEvents.IntOf(p, "assigneeEmployeeId") is int a && a > 0 ? a : 0;
			int after = Math.Clamp(HospitalWorkEvents.IntOf(p, "dueAfterDays") ?? 0, 0, 60);
			string? type = HospitalWorkEvents.StringOf(p, "taskTypeCode") is { Length: > 0 } tc ? tc : null;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = TaskRecurrenceKeys.KeyFor(id, day),
				TitleAr = $"{title} — {VatPeriods.DayAr(day)}",
				TitleEn = $"{titleEn} — {VatPeriods.DayEn(day)}",
				Description = HospitalWorkEvents.StringOf(p, "description"),
				Priority = HospitalWorkEvents.StringOf(p, "priority"),
				AssigneeEmployeeId = assignee,
				NotifyAssignee = assignee > 0,
				// §10.14: «due after N days» counts WORKING days when the company's calendar is on.
				SourceDueDate = day.AddHours(23).AddMinutes(59),
				DueAfterWorkingDays = after,
				EntityType = EntityRegistry.TaskRecurrence,
				EntityId = id,
				TaskTypeCode = type,
				Origin = TaskOrigins.Manual,   // planned by a person, not inferred by a rule
			});
		}
	}

	public sealed record TaskRecurrenceResult(int Raised);

	public static class TaskRecurrenceReconcile
	{
		public const int MaxPerPass = 500;

		/// `today` is the company's calendar day (the host passes the server's local date).
		public static async Task<TaskRecurrenceResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? today = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0);
			var day = (today ?? (() => DateTime.Now))().Date;
			var defs = await db.TaskRecurrences.AsNoTracking()
				.Where(r => r.CompanyId == companyId && r.IsActive && r.StartDate <= day && (r.EndDate == null || r.EndDate >= day))
				.OrderBy(r => r.ID).Take(MaxPerPass).ToListAsync(ct);
			var due = defs.Where(r => TaskRecurrenceSchedule.IsDue(r, day)).ToList();
			if (due.Count == 0) return new(0);

			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, TaskRecurrenceKeys.Base, ct);
			int raised = 0;
			foreach (var r in due)
			{
				if (ledger.ContainsKey(TaskRecurrenceKeys.KeyFor(r.ID, day))) continue;
				var res = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.TaskRecurrence, r.ID, TaskRecurrenceFacts.Due, null, day,
					new TaskRecurrencePayload(day, r.Title, r.TitleEn, r.Description, r.Priority, r.AssigneeEmployeeId ?? 0, r.TaskTypeCode, r.DueAfterDays)), ct);
				if (!StateReconcileKit.Opened(res)) continue;
				raised++;
				await db.TaskRecurrences.Where(x => x.ID == r.ID && x.CompanyId == companyId)
					.ExecuteUpdateAsync(u => u.SetProperty(x => x.LastRunDate, day), ct);
			}
			return new(raised);
		}
	}
}
