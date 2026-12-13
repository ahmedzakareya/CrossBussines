using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// CONSTRUCTION DAILY SITE REPORT -> TASKS  (Tasks hub: "every module works through tasks")
	//
	// The report's own workflow is Draft -> Submitted -> Reviewed -> Approved, with a SEPARATE person at
	// each step (ConstructionDailySiteReportService refuses self-review and self-approval). Three facts,
	// three rules — the orchestrator applies one decision per rule per event, and Reviewed both closes
	// one piece of work and opens the next:
	//
	//   SiteReportWorkRule      Submitted -> WorkDone for the site engineer who wrote it.
	//   SiteReportReviewRule    Submitted -> "review" task (team queue);  Reviewed -> done, by the reviewer.
	//   SiteReportApprovalRule  Reviewed  -> "approve" task (team queue); Approved -> done, by the approver.
	//
	// Nobody is named in advance: review and approval are ROLE rights on the project, so the tasks go
	// to the type's team queue (assignee 0), as project billing approval does. No deadline: the report
	// carries none. Each report revision is its own row, so its own id keys its own round.
	// =============================================================================================
	public static class SiteReportEvents
	{
		public const string Submitted = "DailySiteReport.Submitted";
		public const string Reviewed = "DailySiteReport.Reviewed";
		public const string Approved = "DailySiteReport.Approved";
	}

	public sealed class SiteReportEventPayload
	{
		public const int Version = 1;
		public string? ProjectCode { get; init; }
		public string? ProjectName { get; init; }
		public string? SiteName { get; init; }
		public DateTime ReportDate { get; init; }
		public int RevisionNo { get; init; }
		public DateTime? At { get; init; }
	}

	internal static class SiteReportText
	{
		public static string Label(BusinessEventEnvelope e)
		{
			var p = e.Payload;
			string date = HospitalWorkEvents.DateOf(p, "reportDate")?.ToString("yyyy-MM-dd") ?? ("#" + e.Entity.Id);
			string project = HospitalWorkEvents.StringOf(p, "projectCode") ?? "";
			int rev = HospitalWorkEvents.IntOf(p, "revisionNo") ?? 1;
			return (project.Length > 0 ? project + " · " : "") + date + (rev > 1 ? " (r" + rev + ")" : "");
		}
		public static DateTime At(BusinessEventEnvelope e) => HospitalWorkEvents.DateOf(e.Payload, "at") ?? e.OccurredAt;
	}

	public sealed class SiteReportWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "SiteReportWork";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int reportId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{reportId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != SiteReportEvents.Submitted || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;
			string label = SiteReportText.Label(envelope);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = "تقرير موقع يومي: " + label,
				TitleEn = "Daily site report: " + label,
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.DailySiteReport,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.SiteReport,
				Origin = TaskOrigins.WorkDone,
				CompletedAt = SiteReportText.At(envelope),
			});
		}
	}

	public sealed class SiteReportReviewRule : ITaskOrchestrationRule
	{
		public const string Rule = "SiteReportReview";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int reportId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{reportId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Code != EntityRegistry.DailySiteReport || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string key = KeyFor(envelope.Entity.Id);
			switch (envelope.EventType)
			{
				case SiteReportEvents.Reviewed: return TaskProjectionDecision.Complete(key, envelope.Actor.EmployeeId, SiteReportText.At(envelope));
				case SiteReportEvents.Submitted: break;
				default: return TaskProjectionDecision.Ignore;
			}
			string label = SiteReportText.Label(envelope);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = "مراجعة تقرير موقع: " + label,
				TitleEn = "Review site report: " + label,
				AssigneeEmployeeId = 0,   // a role right on the project: the type's team queue
				EntityType = EntityRegistry.DailySiteReport,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.SiteReportReview,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed class SiteReportApprovalRule : ITaskOrchestrationRule
	{
		public const string Rule = "SiteReportApproval";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int reportId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{reportId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Code != EntityRegistry.DailySiteReport || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string key = KeyFor(envelope.Entity.Id);
			switch (envelope.EventType)
			{
				case SiteReportEvents.Approved: return TaskProjectionDecision.Complete(key, envelope.Actor.EmployeeId, SiteReportText.At(envelope));
				case SiteReportEvents.Reviewed: break;
				default: return TaskProjectionDecision.Ignore;
			}
			string label = SiteReportText.Label(envelope);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = "اعتماد تقرير موقع: " + label,
				TitleEn = "Approve site report: " + label,
				AssigneeEmployeeId = 0,
				EntityType = EntityRegistry.DailySiteReport,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.SiteReportApproval,
				Origin = TaskOrigins.Rule,
			});
		}
	}
}
