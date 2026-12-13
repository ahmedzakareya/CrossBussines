using System.Globalization;
using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// THE KITCHEN'S EXCEPTIONS BECOME WORK  (Tasks hub, restaurant step)
	//
	// Sending a dish to the kitchen is not a task: a service has hundreds (the cashier's unit of work is
	// the SHIFT, PosShiftWorkRule). What the kitchen produces that somebody must ACT on are its two
	// exceptions, both already recorded by PosPreparationService:
	//
	//   * PosOrder.ShortageRecorded - an ingredient ran out while the line was prepared (ShortageAllowed
	//     let service continue). ONE restock task per item per warehouse per DAY, however many orders hit
	//     the same empty shelf - the key carries the date, so the second shortage joins the first task.
	//     It goes to the type's team queue, due the same day, and links to the ITEM, which is what the
	//     storekeeper opens to reorder.
	//   * PosOrder.WasteRecorded - a cooked order was cancelled and its cost moved to waste. One review
	//     task per order for the manager's queue, due the next day: waste is money, and a pattern of it
	//     is a training or a theft question.
	//
	// ConsumptionRecorded stays silent: it is per line and is the normal path.
	// PosOrder has SupportsTimeline = false, so no presenter arm is needed for these events.
	// =============================================================================================
	public sealed class KitchenShortageRule : ITaskOrchestrationRule
	{
		public const string Rule = "KitchenShortage";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;
		public static string KeyFor(int warehouseId, int itemId, DateTime day) =>
			$"{TaskApprovalProjectionKeys.Prefix}{Rule}:{warehouseId}:{itemId}:{day:yyyyMMdd}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType == KitchenRestockReconcile.Restocked)
			{
				// The shelf has stock again (KitchenRestockReconcile). The restock IS the work: credited to whoever posted it when
				// the movement names a company employee, otherwise closed uncounted. A reminder never credits a guess.
				int? rw = HospitalWorkEvents.IntOf(envelope.Payload, "warehouseId");
				var rday = HospitalWorkEvents.DateOf(envelope.Payload, "day");
				if (envelope.Entity.Id <= 0 || rw is not > 0 || rday == null) return TaskProjectionDecision.Ignore;
				int? by = envelope.Actor.EmployeeId is > 0 ? envelope.Actor.EmployeeId : null;
				return TaskProjectionDecision.Complete(KeyFor(rw.Value, envelope.Entity.Id, rday.Value.Date), by, envelope.OccurredAt, notWork: by == null);
			}
			if (envelope.EventType != PosPrepEvents.ShortageRecorded) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int? item = HospitalWorkEvents.IntOf(p, "itemId");
			int? wh = HospitalWorkEvents.IntOf(p, "warehouseId");
			if (item is not > 0 || wh is not > 0) return TaskProjectionDecision.Ignore;

			string code = HospitalWorkEvents.StringOf(p, "itemCode") ?? ("#" + item);
			string name = HospitalWorkEvents.StringOf(p, "itemName") ?? code;
			string nameEn = HospitalWorkEvents.StringOf(p, "itemNameEn") ?? name;
			string? whAr = HospitalWorkEvents.StringOf(p, "warehouseName");
			string? whEn = HospitalWorkEvents.StringOf(p, "warehouseNameEn") ?? whAr;
			var day = envelope.OccurredAt.Date;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.KitchenShortage)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(wh.Value, item.Value, day),
				TitleAr = $"{spec.NameAr}: {name}" + (string.IsNullOrWhiteSpace(whAr) ? "" : $" — {whAr}"),
				TitleEn = $"{spec.NameEn}: {nameEn}" + (string.IsNullOrWhiteSpace(whEn) ? "" : $" — {whEn}"),
				AssigneeEmployeeId = 0,   // the type's team queue (the storekeepers)
				SourceDueDate = day,
				EntityType = EntityRegistry.Item, EntityId = item.Value,
				TaskTypeCode = TaskTypeCatalogue.KitchenShortage, Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed class KitchenWasteReviewRule : ITaskOrchestrationRule
	{
		public const string Rule = "KitchenWaste";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;
		public static string KeyFor(int orderId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{orderId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != PosPrepEvents.WasteRecorded || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			decimal value = DecimalOf(p, "value") ?? 0m;
			if (value <= 0) return TaskProjectionDecision.Ignore;   // nothing was wasted, nothing to review
			string no = HospitalWorkEvents.StringOf(p, "receiptNo") ?? ("#" + envelope.Entity.Id);
			string amount = value.ToString("#,0.###", CultureInfo.InvariantCulture);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.KitchenWaste)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = $"{spec.NameAr}: الطلب {no} — بقيمة {amount}",
				TitleEn = $"{spec.NameEn}: order {no} — value {amount}",
				AssigneeEmployeeId = 0,   // the type's team queue (the restaurant managers)
				SourceDueDate = envelope.OccurredAt.Date.AddDays(1),
				EntityType = EntityRegistry.PosOrder, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.KitchenWaste, Origin = TaskOrigins.Rule,
			});
		}

		internal static decimal? DecimalOf(JsonNode? payload, string property)
		{
			var node = payload?[property];
			if (node == null) return null;
			try { return node.GetValue<decimal>(); }
			catch (FormatException) { return null; }
			catch (InvalidOperationException) { return null; }
		}
	}
}
