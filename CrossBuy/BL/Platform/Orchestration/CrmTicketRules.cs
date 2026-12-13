using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A SUPPORT TICKET IS WORK  (Tasks hub, CRM support desk)
	//
	// Unlike a lead or a deal (CrmFollowUpRule explains why those are history, not work), a ticket
	// states the obligation itself: THIS owner must resolve THIS customer's problem by THIS deadline
	// (ResolutionDueAt, stamped from the SLA policy). So every ticket has exactly one OPEN task:
	//
	//   CrmTicket.Created   -> open a task for the owner (0 = the type's team queue), due = SLA deadline
	//   CrmTicket.Assigned  -> close the previous holder's task as not-work, open one for the new owner
	//   CrmTicket.Resolved  -> close it, credited to whoever resolved it
	//   CrmTicket.Reopened  -> open a new task with the NEW deadline (reopening restarts the SLA clock)
	//
	// One episode = one task, keyed "CrmTicket:<id>:<event uid>". The closer completes by the prefix
	// "CrmTicket:<id>:", which resolves to the LATEST ledger row - the open episode. Program.cs registers
	// the closer before the opener, so an assignment closes the old task before it opens the new one.
	// An overdue SLA needs no rule: the task is due on the deadline, so Workspace Attention escalates it.
	// CrmTicket has SupportsTimeline = false, so no presenter arm is needed.
	// =============================================================================================
	public static class CrmTicketEvents
	{
		public const string Created = EntityRegistry.CrmTicket + ".Created";
		public const string Assigned = EntityRegistry.CrmTicket + ".Assigned";
		public const string Resolved = EntityRegistry.CrmTicket + ".Resolved";
		public const string Reopened = EntityRegistry.CrmTicket + ".Reopened";
		public const string Responded = EntityRegistry.CrmTicket + ".Responded";      // the first reply reached the customer
		public const string Rescheduled = EntityRegistry.CrmTicket + ".Rescheduled";  // the SLA deadlines were re-stamped (priority)

		/// The one way a ticket fact is recorded - CrmService and the service desk both call it, inside the
		/// caller's transaction when there is one, in a transaction of its own otherwise.
		public static async Task RecordAsync(IBusinessEventService? events, CrossBuy.Models.Context.CrossDbContext db,
			CrossBuy.Models.Context.Crm.CrmTicket t, string type, string? dedup, int? previousOwner = null)
		{
			if (events == null || t.ID <= 0) return;
			await using var tx = await CrossBuy.BL.ScopedTx.BeginOrJoinAsync(db);
			await events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = EntityRegistry.CrmTicket, EntityId = t.ID, EventType = type,
				PayloadVersion = CrmTicketEventPayload.Version, Visibility = BusinessEventVisibility.Internal,
				DedupKey = dedup, CompanyIdOverride = t.CompanyID,
				Payload = new CrmTicketEventPayload
				{
					Subject = t.Subject, SubjectEn = t.SubjectEn, Priority = t.Priority, Status = t.Status,
					OwnerEmployeeId = t.OwnerEmployeeId, PreviousOwnerEmployeeId = previousOwner, ResolutionDueAt = t.ResolutionDueAt,
					FirstResponseDueAt = t.FirstResponseDueAt, FirstRespondedAt = t.FirstRespondedAt,
				},
			});
			await tx.CommitAsync();
		}
	}

	public sealed class CrmTicketEventPayload
	{
		public const int Version = 1;
		public string? Subject { get; init; }
		public string? SubjectEn { get; init; }
		public string? Priority { get; init; }
		public string? Status { get; init; }
		public int? OwnerEmployeeId { get; init; }
		public int? PreviousOwnerEmployeeId { get; init; }
		public DateTime? ResolutionDueAt { get; init; }
		public DateTime? FirstResponseDueAt { get; init; }
		public DateTime? FirstRespondedAt { get; init; }
	}

	internal static class CrmTicketKeys
	{
		public const string Rule = "CrmTicket";
		public static string Prefix(int ticketId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{ticketId}:";
		public const string ReplyRule = "CrmTicketReply";
		public static string ReplyPrefix(int ticketId) => $"{TaskApprovalProjectionKeys.Prefix}{ReplyRule}:{ticketId}:";
		public static bool Answered(BusinessEventEnvelope e) => HospitalWorkEvents.DateOf(e.Payload, "firstRespondedAt") != null;
	}

	public sealed class CrmTicketCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "CrmTicketClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string prefix = CrmTicketKeys.Prefix(envelope.Entity.Id);
			return envelope.EventType switch
			{
				CrmTicketEvents.Resolved => TaskProjectionDecision.Complete(prefix, envelope.Actor.EmployeeId, envelope.OccurredAt),
				CrmTicketEvents.Assigned => TaskProjectionDecision.Complete(prefix, null, envelope.OccurredAt, notWork: true),
				_ => TaskProjectionDecision.Ignore,
			};
		}
	}

	public sealed class CrmTicketOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmTicketKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType is not (CrmTicketEvents.Created or CrmTicketEvents.Assigned or CrmTicketEvents.Reopened)
				|| envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string no = "#" + envelope.Entity.Id;
			string subject = HospitalWorkEvents.StringOf(p, "subject") ?? "";
			string subjectEn = HospitalWorkEvents.StringOf(p, "subjectEn") is { Length: > 0 } en ? en : subject;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmTicket)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = CrmTicketKeys.Prefix(envelope.Entity.Id) + envelope.EventUid.ToString("N")[..16],
				TitleAr = $"{spec.NameAr} {no}" + (subject.Length > 0 ? $": {subject}" : ""),
				TitleEn = $"{spec.NameEn} {no}" + (subjectEn.Length > 0 ? $": {subjectEn}" : ""),
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(p, "ownerEmployeeId") ?? 0,   // 0 = the type's team queue
				SourceDueDate = HospitalWorkEvents.DateOf(p, "resolutionDueAt"),
				EntityType = EntityRegistry.CrmTicket, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.CrmTicket, Origin = TaskOrigins.Rule,
			});
		}
	}

	// ---------------------------------------------------------------------------------------------
	// THE FIRST REPLY. The SLA has two clocks: answer the customer by FirstResponseDueAt, resolve by
	// ResolutionDueAt. The second is the ticket task above; the first is its own short-lived task
	// «الرد الأول على تذكرة», open only until somebody answers (CrmTicket.Responded, credited to them).
	// It follows the owner on reassignment while unanswered, exactly like the ticket task.
	// ---------------------------------------------------------------------------------------------
	public sealed class CrmTicketReplyCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "CrmTicketReplyClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string prefix = CrmTicketKeys.ReplyPrefix(envelope.Entity.Id);
			if (envelope.EventType == CrmTicketEvents.Responded)
				return TaskProjectionDecision.Complete(prefix, envelope.Actor.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == CrmTicketEvents.Assigned && !CrmTicketKeys.Answered(envelope))
				return TaskProjectionDecision.Complete(prefix, null, envelope.OccurredAt, notWork: true);
			return TaskProjectionDecision.Ignore;
		}
	}

	public sealed class CrmTicketReplyOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmTicketKeys.ReplyRule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType is not (CrmTicketEvents.Created or CrmTicketEvents.Assigned) || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var due = HospitalWorkEvents.DateOf(envelope.Payload, "firstResponseDueAt");
			if (due == null || CrmTicketKeys.Answered(envelope)) return TaskProjectionDecision.Ignore;   // no first-response clock, or already answered
			string no = "#" + envelope.Entity.Id;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmTicketFirstReply)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = CrmTicketKeys.ReplyPrefix(envelope.Entity.Id) + envelope.EventUid.ToString("N")[..16],
				TitleAr = $"{spec.NameAr} {no}", TitleEn = $"{spec.NameEn} {no}",
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(envelope.Payload, "ownerEmployeeId") ?? 0,
				SourceDueDate = due,
				EntityType = EntityRegistry.CrmTicket, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.CrmTicketFirstReply, Origin = TaskOrigins.Rule,
			});
		}
	}

	/// The priority changed and CrmService re-stamped the SLA: the open ticket task takes the new
	/// resolution deadline (Reschedule writes the due date and nothing else).
	public sealed class CrmTicketRescheduleRule : ITaskOrchestrationRule
	{
		public const string Rule = "CrmTicketReschedule";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != CrmTicketEvents.Rescheduled || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var due = HospitalWorkEvents.DateOf(envelope.Payload, "resolutionDueAt");
			return due == null ? TaskProjectionDecision.Ignore : TaskProjectionDecision.Reschedule(CrmTicketKeys.Prefix(envelope.Entity.Id), due.Value);
		}
	}

	/// ... and the open first-reply task, while the customer is still unanswered, takes the new first-response deadline.
	public sealed class CrmTicketReplyRescheduleRule : ITaskOrchestrationRule
	{
		public const string Rule = "CrmTicketReplyReschedule";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != CrmTicketEvents.Rescheduled || envelope.Entity.Id <= 0 || CrmTicketKeys.Answered(envelope)) return TaskProjectionDecision.Ignore;
			var due = HospitalWorkEvents.DateOf(envelope.Payload, "firstResponseDueAt");
			return due == null ? TaskProjectionDecision.Ignore : TaskProjectionDecision.Reschedule(CrmTicketKeys.ReplyPrefix(envelope.Entity.Id), due.Value);
		}
	}
}
