using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// ADMISSION, DISCHARGE AND PRE-AUTHORIZATION ARE WORK  (Tasks hub §9.31)
	//
	// The owner's walk-through runs every case through admission and insurance, yet neither left a fact:
	//
	//   HospitalAdmission.Admitted        -> «قبول مريض للتنويم»   done, for the person who admitted
	//   HospitalAdmission.Discharged      -> «إخراج مريض»          done, for the person who discharged
	//   HospitalAdmission.SummarySigned   -> «كتابة ملخص الخروج»   done, for the doctor who signed it
	//   HospitalPreauth.Requested         -> «متابعة موافقة التأمين» OPEN in the insurance queue, due the next day:
	//                                        somebody has to chase the payer until it answers
	//   HospitalPreauth.Decided           -> closes it, credited to whoever recorded the payer's answer
	//
	// Titles name the stay or the request number, never the patient.
	// =============================================================================================
	public static class HospitalStayWorkEvents
	{
		public const string Admitted = EntityRegistry.HospitalAdmission + ".Admitted";
		public const string Discharged = EntityRegistry.HospitalAdmission + ".Discharged";
		public const string SummarySigned = EntityRegistry.HospitalAdmission + ".SummarySigned";
		public const string PreauthRequested = EntityRegistry.HospitalPreauth + ".Requested";
		public const string PreauthDecided = EntityRegistry.HospitalPreauth + ".Decided";
	}

	/// Payload of every HospitalAdmission event: the step's two times (the stay's admission time is the discharge's start).
	public sealed record HospitalStayWorkPayload(DateTime? StartedAt, DateTime At);

	/// Payload of HospitalPreauth.*: the request number, and on a decision whether the payer approved.
	public sealed record HospitalPreauthPayload(string RequestNo, DateTime At, bool? Approved = null);

	public abstract class HospitalStayDoneRule : ITaskOrchestrationRule
	{
		protected abstract string EventType { get; }
		protected abstract string TypeCode { get; }
		public abstract string RuleType { get; }
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public string KeyFor(int admissionId) => $"{TaskApprovalProjectionKeys.Prefix}{RuleType}:{admissionId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.EventType, EventType, StringComparison.Ordinal) || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;
			var spec = TaskTypeCatalogue.Find(TypeCode)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = RuleType,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = $"{spec.NameAr}: تنويم #{envelope.Entity.Id}",
				TitleEn = $"{spec.NameEn}: admission #{envelope.Entity.Id}",
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.HospitalAdmission,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TypeCode,
				Origin = TaskOrigins.WorkDone,
				StartedAt = HospitalWorkEvents.DateOf(envelope.Payload, "startedAt"),
				CompletedAt = HospitalWorkEvents.DateOf(envelope.Payload, "at") ?? envelope.OccurredAt,
			});
		}
	}

	public sealed class HospitalAdmitWorkRule : HospitalStayDoneRule
	{
		public const string Rule = "HospitalAdmit";
		public override string RuleType => Rule;
		protected override string EventType => HospitalStayWorkEvents.Admitted;
		protected override string TypeCode => TaskTypeCatalogue.HospitalAdmit;
	}

	public sealed class HospitalDischargeWorkRule : HospitalStayDoneRule
	{
		public const string Rule = "HospitalDischarge";
		public override string RuleType => Rule;
		protected override string EventType => HospitalStayWorkEvents.Discharged;
		protected override string TypeCode => TaskTypeCatalogue.HospitalDischarge;
	}

	public sealed class HospitalDischargeSummaryWorkRule : HospitalStayDoneRule
	{
		public const string Rule = "HospitalDischargeSummary";
		public override string RuleType => Rule;
		protected override string EventType => HospitalStayWorkEvents.SummarySigned;
		protected override string TypeCode => TaskTypeCatalogue.HospitalDischargeSummary;
	}

	public sealed class HospitalPreauthRule : ITaskOrchestrationRule
	{
		public const string Rule = "HospitalPreauth";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;
		public static string KeyFor(int preauthId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{preauthId}:";   // the colon: 5 must not match 50

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			var at = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt;
			if (string.Equals(envelope.EventType, HospitalStayWorkEvents.PreauthDecided, StringComparison.Ordinal))
				return TaskProjectionDecision.Complete(KeyFor(envelope.Entity.Id), envelope.Actor.EmployeeId, at);
			if (!string.Equals(envelope.EventType, HospitalStayWorkEvents.PreauthRequested, StringComparison.Ordinal)) return TaskProjectionDecision.Ignore;
			string no = HospitalWorkEvents.StringOf(p, "requestNo") is { Length: > 0 } n ? n : "#" + envelope.Entity.Id;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.InsurancePreauth)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = $"{spec.NameAr}: {no}",
				TitleEn = $"{spec.NameEn}: {no}",
				AssigneeEmployeeId = 0,   // the insurance desk queue (the type's team), not the requester
				SourceDueDate = at.AddDays(1).Date,
				EntityType = EntityRegistry.HospitalPreauth,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.InsurancePreauth,
				Origin = TaskOrigins.Rule,
			});
		}
	}
}

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// EVERY WAITING PRE-AUTHORIZATION HAS ITS FOLLOW-UP TASK  (Tasks hub §9.31)
	//
	// Requests made before HospitalPreauthRule existed wait for the payer with nobody chasing them. Like the
	// work-order pass (§9.29) this hands the SAME rule an in-memory, never-stored Requested envelope built from
	// the row - no event appears on the request's history - and the ledger key (one per request) makes it
	// idempotent. Due the day after the request, so an old one shows as overdue at once.
	// =============================================================================================
	public static class HospitalPreauthEnsure
	{
		public const int MaxPerPass = 200;
		private static readonly System.Text.Json.JsonSerializerOptions PayloadJson = new(System.Text.Json.JsonSerializerDefaults.Web);

		public static async Task<int> EnsureAsync(CrossBuy.Models.Context.CrossDbContext db, ITaskOrchestrationService orchestration, int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return 0;
			var waiting = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
				db.Set<CrossBuy.Models.Context.Hospital.HospitalPreauth>()
					.Where(a => a.CompanyId == companyId && a.Status == CrossBuy.Models.Context.Hospital.HospitalPreauthStatus.Pending)
					.OrderBy(a => a.ID).Take(MaxPerPass)
					.Select(a => new { a.ID, a.RequestNo, a.RequestedAt }), ct);
			if (waiting.Count == 0) return 0;
			var keys = waiting.Select(a => HospitalPreauthRule.KeyFor(a.ID)).ToList();
			var have = (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
				db.TaskAutoLogs.Where(l => l.CompanyId == companyId && keys.Contains(l.RuleKey)).Select(l => l.RuleKey), ct)).ToHashSet(StringComparer.Ordinal);
			int made = 0;
			foreach (var a in waiting)
			{
				if (have.Contains(HospitalPreauthRule.KeyFor(a.ID))) continue;
				var r = await orchestration.ProjectAsync(new BusinessEventEnvelope
				{
					EventUid = Guid.NewGuid(),   // the ledger key is per request, so the uid plays no part in idempotency
					EventType = HospitalStayWorkEvents.PreauthRequested,
					Entity = new BusinessEventEntity { Code = EntityRegistry.HospitalPreauth, Id = a.ID },
					Actor = new BusinessEventActor { EmployeeId = null },
					Context = new BusinessEventContext { CompanyId = companyId },
					PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = a.RequestedAt,
					Payload = System.Text.Json.JsonSerializer.SerializeToNode(new HospitalPreauthPayload(a.RequestNo, a.RequestedAt), PayloadJson),
				}, ct);
				if (r.Action == TaskProjectionAction.Create && !r.AlreadyProjected && r.TaskId > 0) made++;
			}
			return made;
		}
	}
}
