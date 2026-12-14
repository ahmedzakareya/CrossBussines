using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// REQUEST FORMS  (Tasks hub §10.15, slice 009)
	//
	// A person asks for a kind of work (a task type a manager opened for requests): an employee from Tasks → «طلب خدمة»,
	// or a customer from the client portal. The request is stored (TaskRequests) and raises ONE ordinary task through the
	// orchestration path, so the type's default team queue, skill routing, the deadline policy (counted in working days
	// when the calendar is on), escalation and productivity all apply exactly as for any other task. Linked back as
	// (TaskRequest, id); deduped per request by TaskProjection:Request:{id}:, so a retried submit cannot raise twice.
	// =============================================================================================
	public static class TaskRequestKeys
	{
		public const string Rule = "Request";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int id) => $"{Base}{id}:";
	}

	public static class TaskRequestFacts
	{
		public const string Submitted = EntityRegistry.TaskRequest + ".Submitted";
	}

	/// `by` is the requester as staff should read it («عميل: شركة الأفق — أحمد»), already resolved by the service.
	public sealed record TaskRequestPayload(string Subject, string? Details, string TaskTypeCode, string Channel, string? By);

	public sealed class TaskRequestRule : ITaskOrchestrationRule
	{
		public const string Rule = TaskRequestKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.OffsetFromEvent;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0 || envelope.EventType != TaskRequestFacts.Submitted) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string? type = HospitalWorkEvents.StringOf(p, "taskTypeCode") is { Length: > 0 } tc ? tc : null;
			if (type == null) return TaskProjectionDecision.Ignore;
			string subject = HospitalWorkEvents.StringOf(p, "subject") is { Length: > 0 } s ? s : "#" + id;
			string? details = HospitalWorkEvents.StringOf(p, "details");
			string? by = HospitalWorkEvents.StringOf(p, "by");
			string description = string.Join("\n\n", new[] { details, by }.Where(x => !string.IsNullOrWhiteSpace(x)));
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = TaskRequestKeys.KeyFor(id),
				TitleAr = subject,
				TitleEn = subject,
				Description = description.Length > 0 ? description : null,
				// Nobody is named: the type's default team takes it as a queue (or its auto-assign hands it out).
				AssigneeEmployeeId = 0,
				EntityType = EntityRegistry.TaskRequest,
				EntityId = id,
				TaskTypeCode = type,
				Origin = TaskOrigins.Manual,   // a person asked for it, not inferred by a rule
			});
		}
	}
}
