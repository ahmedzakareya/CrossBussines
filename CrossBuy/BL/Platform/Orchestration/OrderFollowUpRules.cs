using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// AN OPEN ORDER IS WORK UNTIL IT IS FULFILLED  (Tasks hub §9.32)
	//
	// An approved sales order states an obligation to deliver; an approved purchase order, one to receive.
	// The product already notified warehouse roles when a sales order was created, then forgot it: nothing
	// tracked whether it was delivered, by when, or how far it had got. So each open order is one queue task:
	//
	//   sales order Approved     -> «تسليم أمر بيع SO-…»     due its expected date (else 3 days after the order)
	//   purchase order Approved  -> «استلام أمر شراء PO-…»   due its expected date (else 3 days after the order)
	//   progress                 -> delivered (received) quantity / ordered quantity, capped at 99
	//   the order leaves Approved (closed, fully billed) -> the task closes as NOT-WORK: the person who
	//                                delivered, received or billed is already credited by that document's own
	//                                task, and crediting this reminder too would count the order twice.
	//
	// WHY A RECONCILE PASS AND NOT EVENTS IN THE WRITERS. SellingService and ProcurementService are the
	// commercial writers (stock and GL run through them into StockService / JournalEntryService). This pass
	// only READS their tables every 15 minutes and hands this rule in-memory, never-stored envelopes - the same
	// pattern as §9.29 - so no writer changes and no event pretends to be history. The ledger key is one per
	// order, so every step is idempotent.
	// =============================================================================================
	public static class OrderFollowUpKeys
	{
		public const string Rule = "OrderFollowUp";
		public const string Sales = "SO", Purchase = "PO";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(string kind, int orderId) => $"{Base}{kind}:{orderId}:";   // the colon: 5 must not match 50
	}

	/// The in-memory facts this rule reads. Never recorded: they describe an order's CURRENT state.
	public static class OrderFollowUpFacts
	{
		public const string SalesOpen = EntityRegistry.SalesOrder + ".AwaitingDelivery";
		public const string SalesProgress = EntityRegistry.SalesOrder + ".DeliveryProgress";
		public const string SalesDone = EntityRegistry.SalesOrder + ".Fulfilled";
		public const string PurchaseOpen = EntityRegistry.PurchaseOrder + ".AwaitingReceipt";
		public const string PurchaseProgress = EntityRegistry.PurchaseOrder + ".ReceiptProgress";
		public const string PurchaseDone = EntityRegistry.PurchaseOrder + ".Fulfilled";
	}

	public sealed record OrderFollowUpPayload(string OrderNo, DateTime OrderDate, DateTime? ExpectedDate, int Pct);

	public sealed class OrderFollowUpRule : ITaskOrchestrationRule
	{
		public const string Rule = OrderFollowUpKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			bool sales;
			switch (envelope.EventType)
			{
				case OrderFollowUpFacts.SalesOpen: case OrderFollowUpFacts.SalesProgress: case OrderFollowUpFacts.SalesDone: sales = true; break;
				case OrderFollowUpFacts.PurchaseOpen: case OrderFollowUpFacts.PurchaseProgress: case OrderFollowUpFacts.PurchaseDone: sales = false; break;
				default: return TaskProjectionDecision.Ignore;
			}
			string key = OrderFollowUpKeys.KeyFor(sales ? OrderFollowUpKeys.Sales : OrderFollowUpKeys.Purchase, envelope.Entity.Id);
			var p = envelope.Payload;
			if (envelope.EventType is OrderFollowUpFacts.SalesDone or OrderFollowUpFacts.PurchaseDone)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType is OrderFollowUpFacts.SalesProgress or OrderFollowUpFacts.PurchaseProgress)
				return TaskProjectionDecision.SyncProgress(key, Math.Clamp(HospitalWorkEvents.IntOf(p, "pct") ?? 0, 0, 99));

			string no = HospitalWorkEvents.StringOf(p, "orderNo") is { Length: > 0 } n ? n : "#" + envelope.Entity.Id;
			var ordered = HospitalWorkEvents.DateOf(p, "orderDate") ?? envelope.OccurredAt;
			var due = (HospitalWorkEvents.DateOf(p, "expectedDate") ?? ordered.AddDays(3)).Date;
			var spec = TaskTypeCatalogue.Find(sales ? TaskTypeCatalogue.SalesOrderDelivery : TaskTypeCatalogue.PurchaseOrderReceipt)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {no}",
				TitleEn = $"{spec.NameEn}: {no}",
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = due,
				EntityType = sales ? EntityRegistry.SalesOrder : EntityRegistry.PurchaseOrder,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record OrderFollowUpResult(int Opened, int Progressed, int Closed);

	public static class OrderFollowUpReconcile
	{
		public const int MaxPerPass = 300;
		private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);
		private const string Open = "Approved";

		private sealed record Order(int Id, string? No, DateTime OrderDate, DateTime? Expected, decimal Ordered, decimal Done);

		public static async Task<OrderFollowUpResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();

			var sales = await db.SalesOrders.AsNoTracking().Where(o => o.CompanyID == companyId && o.Status == Open)
				.OrderBy(o => o.ID).Take(MaxPerPass)
				.Select(o => new Order(o.ID, o.OrderNo, o.OrderDate, o.ExpectedDate, o.Lines.Sum(l => l.Qty), o.Lines.Sum(l => l.DeliveredQty)))
				.ToListAsync(ct);
			var purchases = await db.PurchaseOrders.AsNoTracking().Where(o => o.CompanyID == companyId && o.Status == Open)
				.OrderBy(o => o.ID).Take(MaxPerPass)
				.Select(o => new Order(o.ID, o.OrderNo, o.OrderDate, o.ExpectedDate, o.Lines.Sum(l => l.Qty), o.Lines.Sum(l => l.ReceivedQty)))
				.ToListAsync(ct);

			// every follow-up this rule ever opened, with the task's state now
			string b = OrderFollowUpKeys.Base;
			var ledger = await (from l in db.TaskAutoLogs.AsNoTracking()
								join t in db.TaskItems.AsNoTracking() on l.TaskId equals t.ID
								where l.CompanyId == companyId && l.RuleKey.StartsWith(b)
								select new { l.RuleKey, t.Status, t.ProgressPct }).ToListAsync(ct);
			var byKey = ledger.GroupBy(x => x.RuleKey).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

			int opened = 0, progressed = 0, closed = 0;
			async Task SyncAsync(IReadOnlyList<Order> orders, string kind, string openFact, string progressFact, string entity)
			{
				foreach (var o in orders)
				{
					string key = OrderFollowUpKeys.KeyFor(kind, o.Id);
					int pct = o.Ordered > 0 ? (int)Math.Clamp(Math.Floor(o.Done / o.Ordered * 100m), 0m, 99m) : 0;
					var payload = new OrderFollowUpPayload(o.No ?? "#" + o.Id, o.OrderDate, o.Expected, pct);
					if (!byKey.TryGetValue(key, out var have))
					{
						var r = await orchestration.ProjectAsync(Envelope(companyId, entity, o.Id, openFact, payload, now), ct);
						if (r.Action == TaskProjectionAction.Create && !r.AlreadyProjected && r.TaskId > 0) opened++;
						if (pct > 0) await orchestration.ProjectAsync(Envelope(companyId, entity, o.Id, progressFact, payload, now), ct);
					}
					else if (have.Status != TaskStatuses.Done && have.ProgressPct != pct)
					{
						await orchestration.ProjectAsync(Envelope(companyId, entity, o.Id, progressFact, payload, now), ct);
						progressed++;
					}
				}
			}
			await SyncAsync(sales, OrderFollowUpKeys.Sales, OrderFollowUpFacts.SalesOpen, OrderFollowUpFacts.SalesProgress, EntityRegistry.SalesOrder);
			await SyncAsync(purchases, OrderFollowUpKeys.Purchase, OrderFollowUpFacts.PurchaseOpen, OrderFollowUpFacts.PurchaseProgress, EntityRegistry.PurchaseOrder);

			// an open follow-up whose order is no longer open (closed, billed, or gone) is finished
			var openSales = sales.Select(o => OrderFollowUpKeys.KeyFor(OrderFollowUpKeys.Sales, o.Id)).ToHashSet(StringComparer.Ordinal);
			var openPurchases = purchases.Select(o => OrderFollowUpKeys.KeyFor(OrderFollowUpKeys.Purchase, o.Id)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in byKey)
			{
				if (row.Status == TaskStatuses.Done || openSales.Contains(key) || openPurchases.Contains(key)) continue;
				var parts = key[b.Length..].Split(':');
				if (parts.Length < 2 || !int.TryParse(parts[1], out int id)) continue;
				// The open lists are capped: an order beyond the cap is not proof that it closed.
				bool salesKind = parts[0] == OrderFollowUpKeys.Sales;
				bool stillOpen = salesKind
					? await db.SalesOrders.AsNoTracking().AnyAsync(o => o.ID == id && o.CompanyID == companyId && o.Status == Open, ct)
					: await db.PurchaseOrders.AsNoTracking().AnyAsync(o => o.ID == id && o.CompanyID == companyId && o.Status == Open, ct);
				if (stillOpen) continue;
				await orchestration.ProjectAsync(Envelope(companyId, salesKind ? EntityRegistry.SalesOrder : EntityRegistry.PurchaseOrder, id,
					salesKind ? OrderFollowUpFacts.SalesDone : OrderFollowUpFacts.PurchaseDone, new OrderFollowUpPayload("#" + id, now, null, 100), now), ct);
				closed++;
			}
			return new(opened, progressed, closed);
		}

		private static BusinessEventEnvelope Envelope(int companyId, string entity, int id, string type, OrderFollowUpPayload payload, DateTime now) => new()
		{
			EventUid = Guid.NewGuid(),   // the ledger key is one per order: the uid plays no part in idempotency
			EventType = type,
			Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor { EmployeeId = null },
			Context = new BusinessEventContext { CompanyId = companyId },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = now,
			Payload = JsonSerializer.SerializeToNode(payload, PayloadJson),
		};
	}
}
