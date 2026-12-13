using System.Text.Json.Nodes;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// HOSPITAL AND PHARMACY WORK AS TASKS  (Tasks Hub step 4, design §7)
	//
	// Three rules, one per unit of work. A task POINTS AT the source record (EntityType/EntityId);
	// nothing clinical is copied, and a title carries the record's number, never a patient's name:
	// task lists are read by people who may not be on the patient's care team.
	//
	//   * A signed consultation        -> WORK DONE, created Done, for the doctor of the visit.
	//   * A specialty consult request  -> a QUEUE task for the type's default team (or the named
	//                                     doctor); accepting it CLAIMS it, answering it COMPLETES it,
	//                                     cancelling closes it without counting as anyone's work.
	//   * A dispense                   -> WORK DONE, created Done, for the pharmacist who dispensed.
	//
	// Times come from the payload, which the producer fills from the SOURCE record, so durations are
	// measured, never typed and never the time the dispatcher happened to run.
	// =============================================================================================
	public static class HospitalWorkEvents
	{
		// Entity codes are the registry's; the action follows the dot (BusinessEventTypes.Validate).
		public const string EncounterSigned = EntityRegistry.HospitalEncounter + ".Signed";
		public const string ConsultRequested = EntityRegistry.HospitalConsultRequest + ".Requested";
		public const string ConsultAccepted = EntityRegistry.HospitalConsultRequest + ".Accepted";
		public const string ConsultAnswered = EntityRegistry.HospitalConsultRequest + ".Answered";
		public const string ConsultCancelled = EntityRegistry.HospitalConsultRequest + ".Cancelled";
		public const string Dispensed = EntityRegistry.HospitalDispense + ".Dispensed";
		public const string Returned = EntityRegistry.HospitalDispense + ".Returned";
		public const string ReferralSent = EntityRegistry.HospitalReferral + ".Sent";
		public const string ReferralAccepted = EntityRegistry.HospitalReferral + ".Accepted";
		public const string ReferralCompleted = EntityRegistry.HospitalReferral + ".Completed";
		public const string ReferralDeclined = EntityRegistry.HospitalReferral + ".Declined";
		public const string ReferralCancelled = EntityRegistry.HospitalReferral + ".Cancelled";

		/// The producers' one call. INSIDE the source's transaction, before its commit, with no
		/// swallowing catch: a fact that cannot be recorded fails the business write with it, exactly
		/// as every other producer in the product. A service built without the event service (a unit
		/// test, an old composition) records nothing and behaves as before.
		///
		/// The dedup key carries the occurrence, so a redelivered call is one event while a second
		/// fill of the same prescription is a second fact.
		public static Task<long> RecordAsync(IBusinessEventService? events, string entityCode, int entityId, string eventType,
			object payload, int companyId, string occurrence, DateTime occurredAt, CancellationToken ct)
		{
			if (events == null || entityId <= 0) return Task.FromResult(0L);
			return events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = entityCode,
				EntityId = entityId,
				EventType = eventType,
				Payload = payload,
				PayloadVersion = 1,
				Visibility = BusinessEventVisibility.Internal,
				CompanyIdOverride = companyId,
				OccurredAt = occurredAt,
				DedupKey = $"{eventType}:{companyId}:{entityId}:{occurrence}",
			}, ct);
		}

		internal static int? IntOf(JsonNode? payload, string property)
		{
			var node = payload?[property];
			if (node == null) return null;
			try { return node.GetValue<int>(); }
			catch (FormatException) { return null; }
			catch (InvalidOperationException) { return null; }
		}

		internal static string? StringOf(JsonNode? payload, string property)
		{
			var node = payload?[property];
			if (node == null) return null;
			try { return node.GetValue<string>(); }
			catch (InvalidOperationException) { return null; }
		}

		internal static DateTime? DateOf(JsonNode? payload, string property)
		{
			var node = payload?[property];
			if (node == null) return null;
			try { return node.GetValue<DateTime>(); }
			catch (FormatException) { return null; }
			catch (InvalidOperationException) { return null; }
		}
	}

	/// Payload of HospitalEncounter.Signed.
	public sealed record HospitalEncounterSignedPayload(int DoctorEmployeeId, DateTime StartedAt, DateTime SignedAt);

	/// Payloads of HospitalConsultRequest.* — one shape; each event fills what it knows.
	public sealed record HospitalConsultRequestPayload(string RequestNo, int? DoctorEmployeeId, DateTime At, DateTime? DueAt, string? Urgency);

	/// Payload of HospitalDispense.Dispensed.
	public sealed record HospitalDispensedPayload(string RxNo, DateTime StartedAt, DateTime DispensedAt);

	/// Payload of HospitalDispense.Returned: one returned line, by its own return row.
	public sealed record HospitalDispenseReturnedPayload(int ReturnId, string RxNo, decimal Quantity, DateTime At);

	/// Payloads of HospitalReferral.* — one shape; each event fills what it knows. Kind decides
	/// whether there is internal work at all: an EXTERNAL referral leaves the hospital.
	public sealed record HospitalReferralPayload(string ReferralNo, string Kind, int? DoctorEmployeeId, DateTime At, DateTime? DueAt, string? Urgency);

	// ---------------------------------------------------------------------------------------------
	public sealed class HospitalConsultationWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "HospitalConsultation";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int encounterId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{encounterId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.EventType, HospitalWorkEvents.EncounterSigned, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int doctor = HospitalWorkEvents.IntOf(p, "doctorEmployeeId") ?? envelope.Actor.EmployeeId ?? 0;
			var signed = HospitalWorkEvents.DateOf(p, "signedAt") ?? envelope.OccurredAt;
			if (doctor <= 0) return TaskProjectionDecision.Ignore;   // work with nobody to credit is not a task
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = "كشف طبي: زيارة #" + envelope.Entity.Id,
				TitleEn = "Consultation: visit #" + envelope.Entity.Id,
				AssigneeEmployeeId = doctor,
				EntityType = EntityRegistry.HospitalEncounter,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.HospitalConsultation,
				Origin = TaskOrigins.WorkDone,
				StartedAt = HospitalWorkEvents.DateOf(p, "startedAt"),
				CompletedAt = signed,
			});
		}
	}

	// ---------------------------------------------------------------------------------------------
	public sealed class HospitalConsultRequestRule : ITaskOrchestrationRule
	{
		public const string Rule = "HospitalConsultRequest";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;
		public static string KeyFor(int requestId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{requestId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.Entity.Code, EntityRegistry.HospitalConsultRequest, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string key = KeyFor(envelope.Entity.Id);
			var at = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt;
			int? actor = envelope.Actor.EmployeeId;

			switch (envelope.EventType)
			{
				case HospitalWorkEvents.ConsultAccepted: return TaskProjectionDecision.Start(key, actor, at);
				case HospitalWorkEvents.ConsultAnswered: return TaskProjectionDecision.Complete(key, actor, at);
				case HospitalWorkEvents.ConsultCancelled: return TaskProjectionDecision.Complete(key, null, at, notWork: true);
				case HospitalWorkEvents.ConsultRequested: break;
				default: return TaskProjectionDecision.Ignore;
			}

			string no = HospitalWorkEvents.StringOf(p, "requestNo") ?? ("#" + envelope.Entity.Id);
			bool urgent = !string.Equals(HospitalWorkEvents.StringOf(p, "urgency"), "Routine", StringComparison.OrdinalIgnoreCase)
				&& HospitalWorkEvents.StringOf(p, "urgency") != null;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = (urgent ? "استشارة عاجلة: " : "طلب استشارة: ") + no,
				TitleEn = (urgent ? "Urgent consult: " : "Consult request: ") + no,
				// The named doctor when the asker chose one; otherwise 0 -> the type's team queue.
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(p, "doctorEmployeeId") ?? 0,
				SourceDueDate = HospitalWorkEvents.DateOf(p, "dueAt"),
				EntityType = EntityRegistry.HospitalConsultRequest,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.HospitalConsultRequest,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	// ---------------------------------------------------------------------------------------------
	public sealed class PharmacyDispenseWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "PharmacyDispense";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int dispenseId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{dispenseId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.EventType, HospitalWorkEvents.Dispensed, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string rx = HospitalWorkEvents.StringOf(p, "rxNo") ?? ("#" + envelope.Entity.Id);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = "صرف وصفة: " + rx,
				TitleEn = "Dispense prescription: " + rx,
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.HospitalDispense,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.PharmacyDispense,
				Origin = TaskOrigins.WorkDone,
				StartedAt = HospitalWorkEvents.DateOf(p, "startedAt"),
				CompletedAt = HospitalWorkEvents.DateOf(p, "dispensedAt") ?? envelope.OccurredAt,
			});
		}
	}

	// ---------------------------------------------------------------------------------------------
	// A referral between doctors. Same life as a consult request: queued to the receiving doctor
	// (or the type's team), claimed on accept, closed on completion; a decline or a cancellation
	// closes it without crediting anyone. EXTERNAL referrals are not hospital work and are ignored.
	public sealed class HospitalReferralRule : ITaskOrchestrationRule
	{
		public const string Rule = "HospitalReferral";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;
		public static string KeyFor(int referralId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{referralId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.Entity.Code, EntityRegistry.HospitalReferral, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			if (!string.Equals(HospitalWorkEvents.StringOf(p, "kind"), "Internal", StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			string key = KeyFor(envelope.Entity.Id);
			var at = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt;
			int? actor = envelope.Actor.EmployeeId;

			switch (envelope.EventType)
			{
				case HospitalWorkEvents.ReferralAccepted: return TaskProjectionDecision.Start(key, actor, at);
				case HospitalWorkEvents.ReferralCompleted: return TaskProjectionDecision.Complete(key, actor, at);
				case HospitalWorkEvents.ReferralDeclined:
				case HospitalWorkEvents.ReferralCancelled: return TaskProjectionDecision.Complete(key, null, at, notWork: true);
				case HospitalWorkEvents.ReferralSent: break;
				default: return TaskProjectionDecision.Ignore;
			}

			string no = HospitalWorkEvents.StringOf(p, "referralNo") ?? ("#" + envelope.Entity.Id);
			string? urgency = HospitalWorkEvents.StringOf(p, "urgency");
			bool urgent = urgency != null && !string.Equals(urgency, "Routine", StringComparison.OrdinalIgnoreCase);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = (urgent ? "إحالة عاجلة: " : "إحالة: ") + no,
				TitleEn = (urgent ? "Urgent referral: " : "Referral: ") + no,
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(p, "doctorEmployeeId") ?? 0,
				SourceDueDate = HospitalWorkEvents.DateOf(p, "dueAt"),
				EntityType = EntityRegistry.HospitalReferral,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.HospitalReferral,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	// ---------------------------------------------------------------------------------------------
	// A returned line at the pharmacy: WORK DONE for whoever took it back. One task per return row
	// (the ledger key carries the return id), linked to the prescription it came from.
	public sealed class PharmacyReturnWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "PharmacyReturn";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int returnId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{returnId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.EventType, HospitalWorkEvents.Returned, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int returnId = HospitalWorkEvents.IntOf(p, "returnId") ?? 0;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (returnId <= 0 || who <= 0 || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string rx = HospitalWorkEvents.StringOf(p, "rxNo") ?? ("#" + envelope.Entity.Id);
			var at = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(returnId),
				TitleAr = "مرتجع وصفة: " + rx,
				TitleEn = "Prescription return: " + rx,
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.HospitalDispense,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.PharmacyReturn,
				Origin = TaskOrigins.WorkDone,
				CompletedAt = at,
			});
		}
	}

	/// The ledger-key prefix every projection shares (TaskApprovalProjection.ProjectionPrefix),
	/// named here so these rules do not depend on the approval file's internals.
	internal static class TaskApprovalProjectionKeys
	{
		public const string Prefix = CrossBuy.BL.TasksCalendar.TaskApprovalProjection.ProjectionPrefix;
	}
}
