using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// AN HR RENEWAL TASK CLOSES WHEN THE DOCUMENT IS RENEWED  (Tasks hub, HR step)
	//
	// HrExpiryFollowUp (HR2, the daily scan) opens «تجديد …» one task per (instrument, expiry date),
	// keyed in TaskAutoLogs as "HrDocExpiry:<Document|Contract>:<id>:<yyyy-MM-dd>". Until now nothing
	// ever closed it: a passport renewed in time left its old task open, and on the old expiry date it
	// turned overdue in front of the person who had already done the work.
	//
	// HrDocumentService now records Employee.DocumentExpiryChanged when an EXISTING instrument's expiry
	// moves, or when it is deleted. This rule closes the task of the OLD date:
	//   * renewed (a later date)          -> done, credited to whoever saved it (the event's actor);
	//   * shortened, cleared or deleted   -> done as not-work (a correction, nobody renewed anything).
	// The next window's task is the scan's job, as before: one opener, one closer.
	// Employee has SupportsTimeline = false, so no presenter arm is needed.
	// =============================================================================================
	public static class HrRenewalEvents
	{
		public const string ExpiryChanged = EntityRegistry.Employee + ".DocumentExpiryChanged";

		public static async Task RecordAsync(IBusinessEventService? events, CrossDbContext db, int employeeId, HrExpiryChangedPayload payload)
		{
			if (events == null || employeeId <= 0) return;
			await using var tx = await CrossBuy.BL.ScopedTx.BeginOrJoinAsync(db);
			await events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = EntityRegistry.Employee, EntityId = employeeId, EventType = ExpiryChanged,
				PayloadVersion = HrExpiryChangedPayload.Version, Visibility = BusinessEventVisibility.Confidential,
				DedupKey = $"{ExpiryChanged}:{payload.Kind}:{payload.RefId}:{payload.PreviousExpiry:yyyyMMdd}>{(payload.Removed ? "x" : payload.NewExpiry?.ToString("yyyyMMdd") ?? "none")}",
				Payload = payload,
			});
			await tx.CommitAsync();
		}
	}

	public sealed class HrExpiryChangedPayload
	{
		public const int Version = 1;
		public string Kind { get; init; } = "";          // "Document" | "Contract" - the HrExpiryFollowUp key's kind
		public int RefId { get; init; }
		public string? Label { get; init; }              // DocType / ContractType code
		public DateTime? PreviousExpiry { get; init; }
		public DateTime? NewExpiry { get; init; }
		public bool Removed { get; init; }
	}

	public sealed class HrRenewalCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "HrRenewalClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != HrRenewalEvents.ExpiryChanged) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string? kind = HospitalWorkEvents.StringOf(p, "kind");
			int? refId = HospitalWorkEvents.IntOf(p, "refId");
			var prev = HospitalWorkEvents.DateOf(p, "previousExpiry");
			if (kind is not ("Document" or "Contract") || refId is not > 0 || prev == null) return TaskProjectionDecision.Ignore;
			var next = HospitalWorkEvents.DateOf(p, "newExpiry");
			bool removed = p?["removed"]?.GetValue<bool>() ?? false;
			if (!removed && next?.Date == prev.Value.Date) return TaskProjectionDecision.Ignore;   // date unchanged: same task
			bool renewed = !removed && next != null && next.Value.Date > prev.Value.Date;
			string key = CrossBuy.BL.Hr.HrExpiryFollowUp.Key(kind, refId.Value, prev.Value.Date);
			return renewed
				? TaskProjectionDecision.Complete(key, envelope.Actor.EmployeeId, envelope.OccurredAt)
				: TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
		}
	}
}
