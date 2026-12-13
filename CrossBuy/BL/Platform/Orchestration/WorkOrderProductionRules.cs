using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A RELEASED WORK ORDER IS WORK  (Tasks hub, manufacturing)
	//
	// A work order is planned in Draft and committed to the floor when it is RELEASED. From that moment
	// it states an obligation: produce THIS quantity of THIS item by PlannedEnd. So a release opens one
	// task «تنفيذ أمر تشغيل» in the manufacturing team queue, due on PlannedEnd -
	// a late order therefore shows as overdue in the hub with no rule of its own. Always the queue: a
	// work-order payload carries no employee data by contract (Slice2ProducerTests), and OwnerEmployeeId
	// is never set by any writer today, so the floor supervisor hands the task out from the queue.
	//
	//   ManufWorkOrder.Released  -> open the production task
	//   ManufWorkOrder.Produced  -> move its progress to producedQty / plannedQty
	//   ManufWorkOrder.Completed -> close it (see below)
	//   ManufWorkOrder.Cancelled -> close it as not-work
	//
	// WHY COMPLETION CLOSES AS NOT-WORK: BusinessDocumentWorkRule already gives whoever completes the order
	// a WorkDone task «إنجاز أمر تشغيل», and that is the one productivity counts. Crediting this task as
	// well would count the same order twice. The completer is still recorded on the task.
	// An order completed straight from Draft (Immediate mode) never had a production task: the close finds
	// no ledger row and does nothing.
	// =============================================================================================
	internal static class WorkOrderProductionKeys
	{
		public const string Rule = "WorkOrderProduction";
		public static string Prefix(int workOrderId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{workOrderId}:";
	}

	public sealed class WorkOrderProductionCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "WorkOrderProductionClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			string prefix = WorkOrderProductionKeys.Prefix(envelope.Entity.Id);
			switch (envelope.EventType)
			{
				case ManufWorkOrderEvents.Completed:
					return TaskProjectionDecision.Complete(prefix, envelope.Actor.EmployeeId, envelope.OccurredAt, notWork: true);
				case ManufWorkOrderEvents.Cancelled:
					return TaskProjectionDecision.Complete(prefix, null, envelope.OccurredAt, notWork: true);
				case ManufWorkOrderEvents.Produced:
					var planned = KitchenWasteReviewRule.DecimalOf(envelope.Payload, "plannedQuantity");
					var done = KitchenWasteReviewRule.DecimalOf(envelope.Payload, "completedQuantityAfter");
					if (planned is not > 0 || done == null) return TaskProjectionDecision.Ignore;
					int pct = (int)Math.Clamp(Math.Floor(done.Value / planned.Value * 100m), 0m, 99m);   // 100 is Completed's
					return TaskProjectionDecision.SyncProgress(prefix, pct);
				default:
					return TaskProjectionDecision.Ignore;
			}
		}
	}

	public sealed class WorkOrderProductionOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = WorkOrderProductionKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != ManufWorkOrderEvents.Released || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string no = HospitalWorkEvents.StringOf(p, "workOrderNumber") is { Length: > 0 } n ? n : "#" + envelope.Entity.Id;
			string item = HospitalWorkEvents.StringOf(p, "itemName") ?? "";
			string itemEn = HospitalWorkEvents.StringOf(p, "itemNameEn") is { Length: > 0 } en ? en : item;
			string qty = KitchenWasteReviewRule.DecimalOf(p, "plannedQuantity") is decimal q
				? q.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "";
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.WorkOrderProduction)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = WorkOrderProductionKeys.Prefix(envelope.Entity.Id) + envelope.EventUid.ToString("N")[..16],
				TitleAr = $"{spec.NameAr} {no}" + (item.Length > 0 ? $": {item}" : "") + (qty.Length > 0 ? $" × {qty}" : ""),
				TitleEn = $"{spec.NameEn} {no}" + (itemEn.Length > 0 ? $": {itemEn}" : "") + (qty.Length > 0 ? $" × {qty}" : ""),
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = HospitalWorkEvents.DateOf(p, "plannedEndDate")?.Date,
				EntityType = EntityRegistry.ManufWorkOrder, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.WorkOrderProduction, Origin = TaskOrigins.Rule,
			});
		}
	}
}
