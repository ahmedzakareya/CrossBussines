using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// STOCK DOCUMENTS AS WORK DONE  (Tasks Hub step 4, design §7)
	//
	// One task per DOCUMENT a person posts - a transfer between warehouses, a stock count, a write-off -
	// never per line and never per movement. PostMovementAsync runs under every sale, receipt and
	// dispense; turning it into tasks would bury real work under noise, so it produces nothing here.
	//
	// The three entities are timeline-enabled, so each event type has its arm in
	// TimelineEventPresenter (one shared arm, one payload) - without it every event would strand a
	// TimelineProjection dispatch row.
	// =============================================================================================
	public static class StockWorkEvents
	{
		public const string TransferPosted = EntityRegistry.StockTransfer + ".Posted";
		public const string CountPosted = EntityRegistry.StockCount + ".Posted";
		public const string WriteOffPosted = EntityRegistry.StockWriteOff + ".Posted";

		public static IReadOnlyList<string> All { get; } = new[] { TransferPosted, CountPosted, WriteOffPosted };
	}

	/// Payload of every StockWorkEvents type. ByEmployeeId is the posting user's employee (the
	/// service knows the user id, not the employee); null when the user has no employee row.
	public sealed record StockDocumentPostedPayload(string? DocNo, int Lines, decimal? Value, int? ByEmployeeId, DateTime At)
	{
		public const int Version = 1;
	}

	public sealed class StockDocumentWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "StockDocument";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(string entityCode, int id) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{entityCode}:{id}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			string? type = envelope.EventType switch
			{
				StockWorkEvents.TransferPosted => TaskTypeCatalogue.InventoryTransfer,
				StockWorkEvents.CountPosted => TaskTypeCatalogue.InventoryCount,
				StockWorkEvents.WriteOffPosted => TaskTypeCatalogue.InventoryWriteOff,
				_ => null,
			};
			if (type == null || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int who = HospitalWorkEvents.IntOf(p, "byEmployeeId") ?? envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;   // nobody to credit, no task invented
			string no = HospitalWorkEvents.StringOf(p, "docNo") ?? ("#" + envelope.Entity.Id);
			var spec = TaskTypeCatalogue.Find(type)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Code, envelope.Entity.Id),
				TitleAr = spec.NameAr + ": " + no,
				TitleEn = spec.NameEn + ": " + no,
				AssigneeEmployeeId = who,
				EntityType = envelope.Entity.Code,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = type,
				Origin = TaskOrigins.WorkDone,
				CompletedAt = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt,
			});
		}
	}
}
