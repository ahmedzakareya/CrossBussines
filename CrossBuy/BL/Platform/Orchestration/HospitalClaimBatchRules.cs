using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A CLAIM BATCH IS WORK TWICE: SENDING IT, THEN CHASING THE PAYER  (Tasks hub §9.34)
	//
	// A payer's monthly batch collects the insured bills (Draft), is submitted, then waits for the payer's answer.
	// Money owed by insurers sat in both states with nobody's name on it. So:
	//
	//   Draft      -> «إرسال دفعة مطالبات للتأمين CLB-…»   due the 5th of the month after the batch's period
	//   Submitted  -> that task closes CREDITED to SubmittedBy at SubmittedAt (both are columns: nothing invented),
	//                 and «متابعة رد التأمين CLB-…» opens, due 30 days after submission
	//   answered (Paid / Partial / Rejected) -> the follow-up closes at SettledAt. Rejected lines are NOT reopened
	//                 here: the denials worklist (HospitalDenialService) already owns them.
	//
	// A batch submitted before this rule existed gets only the follow-up: a submission task created and closed
	// after the fact would be a record of work nobody was ever asked to do.
	// A reconcile pass like §9.32/§9.33: HospitalInsuranceService (the claims writer) is not touched.
	// =============================================================================================
	public static class HospitalClaimBatchKeys
	{
		public const string Rule = "ClaimBatch";
		public const string Submit = "S", Answer = "A";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(string step, int batchId) => $"{Base}{step}:{batchId}:";   // the colon: 5 must not match 50
	}

	/// In-memory facts about a batch's CURRENT state. Never recorded.
	public static class HospitalClaimBatchFacts
	{
		public const string AwaitingSubmission = EntityRegistry.HospitalClaimBatch + ".AwaitingSubmission";
		public const string Submitted = EntityRegistry.HospitalClaimBatch + ".Submitted";
		public const string AwaitingAnswer = EntityRegistry.HospitalClaimBatch + ".AwaitingAnswer";
		public const string Answered = EntityRegistry.HospitalClaimBatch + ".Answered";
		public const string Gone = EntityRegistry.HospitalClaimBatch + ".Gone";
	}

	public sealed record HospitalClaimBatchPayload(string BatchNo, string? Period, DateTime? SubmittedAt, string? Step = null);

	public sealed class HospitalClaimBatchRule : ITaskOrchestrationRule
	{
		public const string Rule = HospitalClaimBatchKeys.Rule;
		public const int AnswerDays = 30;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		/// The 5th of the month after "yyyy-MM"; null when the period cannot be read.
		public static DateTime? SubmitDue(string? period) =>
			DateTime.TryParseExact(period + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var first)
				? first.AddMonths(1).AddDays(4) : null;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string submitKey = HospitalClaimBatchKeys.KeyFor(HospitalClaimBatchKeys.Submit, id), answerKey = HospitalClaimBatchKeys.KeyFor(HospitalClaimBatchKeys.Answer, id);
			switch (envelope.EventType)
			{
				case HospitalClaimBatchFacts.Submitted:
					return envelope.Actor.EmployeeId is int who && who > 0
						? TaskProjectionDecision.Complete(submitKey, who, envelope.OccurredAt)
						: TaskProjectionDecision.Complete(submitKey, null, envelope.OccurredAt, notWork: true);
				case HospitalClaimBatchFacts.Answered:
					return TaskProjectionDecision.Complete(answerKey, null, envelope.OccurredAt);
				case HospitalClaimBatchFacts.Gone:
					return TaskProjectionDecision.Complete(HospitalWorkEvents.StringOf(p, "step") == HospitalClaimBatchKeys.Answer ? answerKey : submitKey,
						null, envelope.OccurredAt, notWork: true);
				case HospitalClaimBatchFacts.AwaitingSubmission:
				case HospitalClaimBatchFacts.AwaitingAnswer:
					break;
				default:
					return TaskProjectionDecision.Ignore;
			}

			bool submit = envelope.EventType == HospitalClaimBatchFacts.AwaitingSubmission;
			string no = HospitalWorkEvents.StringOf(p, "batchNo") is { Length: > 0 } n ? n : "#" + id;
			DateTime due = submit
				? SubmitDue(HospitalWorkEvents.StringOf(p, "period")) ?? envelope.OccurredAt.AddDays(5).Date
				: (HospitalWorkEvents.DateOf(p, "submittedAt") ?? envelope.OccurredAt).AddDays(AnswerDays).Date;
			var spec = TaskTypeCatalogue.Find(submit ? TaskTypeCatalogue.InsuranceClaimSubmit : TaskTypeCatalogue.InsuranceClaimAnswer)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = submit ? submitKey : answerKey,
				TitleAr = $"{spec.NameAr}: {no}",
				TitleEn = $"{spec.NameEn}: {no}",
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = due,
				EntityType = EntityRegistry.HospitalClaimBatch,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record HospitalClaimBatchResult(int Opened, int Closed);

	public static class HospitalClaimBatchReconcile
	{
		public const int MaxPerPass = 300;

		public static async Task<HospitalClaimBatchResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = HospitalClaimBatchKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			// the batches that need a look: still waiting, or carrying a task that is still open
			var openIds = ledger.Where(kv => kv.Value.Status != TaskStatuses.Done)
				.Select(kv => int.TryParse(kv.Key[b.Length..].Split(':')[1], out int id) ? id : 0).Where(id => id > 0).Distinct().ToList();
			const string Draft = HospitalClaimBatchStatus.Draft, Submitted = HospitalClaimBatchStatus.Submitted;
			var batches = await db.Set<HospitalClaimBatch>().AsNoTracking()
				.Where(x => x.CompanyId == companyId && (x.Status == Draft || x.Status == Submitted || openIds.Contains(x.ID)))
				.OrderBy(x => x.ID).Take(MaxPerPass)
				.Select(x => new { x.ID, x.BatchNo, x.Period, x.Status, x.SubmittedAt, x.SubmittedByEmployeeId, x.SettledAt })
				.ToListAsync(ct);

			int opened = 0, closed = 0;
			bool IsOpen(string step, int id) => ledger.TryGetValue(HospitalClaimBatchKeys.KeyFor(step, id), out var r) && r.Status != TaskStatuses.Done;
			bool Has(string step, int id) => ledger.ContainsKey(HospitalClaimBatchKeys.KeyFor(step, id));
			Task<TaskProjectionResult> Fact(int id, string type, int? actor, DateTime at, HospitalClaimBatchPayload payload) =>
				orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.HospitalClaimBatch, id, type, actor, at, payload), ct);

			foreach (var x in batches)
			{
				var payload = new HospitalClaimBatchPayload(x.BatchNo, x.Period, x.SubmittedAt);
				if (x.Status == Draft)
				{
					if (!Has(HospitalClaimBatchKeys.Submit, x.ID) && StateReconcileKit.Opened(await Fact(x.ID, HospitalClaimBatchFacts.AwaitingSubmission, null, now, payload))) opened++;
					continue;
				}
				if (IsOpen(HospitalClaimBatchKeys.Submit, x.ID))
				{
					await Fact(x.ID, HospitalClaimBatchFacts.Submitted, x.SubmittedByEmployeeId, x.SubmittedAt ?? now, payload);
					closed++;
				}
				if (x.Status == Submitted)
				{
					if (!Has(HospitalClaimBatchKeys.Answer, x.ID) && StateReconcileKit.Opened(await Fact(x.ID, HospitalClaimBatchFacts.AwaitingAnswer, null, now, payload))) opened++;
				}
				else if (IsOpen(HospitalClaimBatchKeys.Answer, x.ID))
				{
					await Fact(x.ID, HospitalClaimBatchFacts.Answered, null, x.SettledAt ?? now, payload);
					closed++;
				}
			}

			// an open task whose batch no longer exists
			var seen = batches.Select(x => x.ID).ToHashSet();
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done) continue;
				var parts = key[b.Length..].Split(':');
				if (parts.Length < 2 || !int.TryParse(parts[1], out int id) || seen.Contains(id)) continue;
				if (await db.Set<HospitalClaimBatch>().AsNoTracking().AnyAsync(x => x.ID == id && x.CompanyId == companyId, ct)) continue;   // beyond the cap
				await Fact(id, HospitalClaimBatchFacts.Gone, null, now, new HospitalClaimBatchPayload("#" + id, null, null, parts[0]));
				closed++;
			}
			return new(opened, closed);
		}
	}
}
