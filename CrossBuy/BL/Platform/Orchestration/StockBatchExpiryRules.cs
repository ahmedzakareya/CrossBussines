using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A BATCH ABOUT TO EXPIRE IS STOCK SOMEBODY HAS TO MOVE, RETURN OR WRITE OFF  (Tasks hub §9.44)
	//
	// /Inventory/ExpiryAlerts and the inventory board SHOW expiring batches; nothing made them anybody's job, so a carton could
	// sit on the shelf past its date with every screen reporting it and nobody acting. On the live data a pharmacy batch had
	// expired on 7 Dec with 35 packs still in the store.
	// Per (batch, warehouse) with stock LEFT (the signed sum of its movements — the batch row carries no quantity) and an expiry
	// within NearDays → «التصرف في دفعة تنتهي صلاحيتها: <item> — <batch> · <warehouse> — <date>» for the warehouse's keeper (told
	// once), or the type's queue. Due a week before the expiry, never sooner than GraceDays from now (an expired one: GraceDays).
	// Nothing left of the batch in that warehouse (sold, issued, transferred, written off) → closed as NOT-work: the movement
	// that emptied it is the work, and a reminder must not count as a second piece of it. A reconcile pass: StockService untouched.
	// =============================================================================================
	public static class StockBatchExpiryKeys
	{
		public const string Rule = "StockBatchExpiry";
		public const int NearDays = 30;     // the ExpiryAlerts screen's own default window
		public const int LeadDays = 7;
		public const int GraceDays = 2;
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int batchId, int warehouseId) => $"{Base}{batchId}:{warehouseId}:";

		public static DateTime DueOf(DateTime expiry, DateTime now)
		{
			var due = expiry.Date.AddDays(-LeadDays);
			var floor = now.AddDays(GraceDays);
			return due > floor ? due : floor;
		}
	}

	public static class StockBatchExpiryFacts
	{
		public const string Expiring = EntityRegistry.StockBatch + ".Expiring";
		public const string Cleared = EntityRegistry.StockBatch + ".Cleared";
	}

	public sealed record StockBatchExpiryPayload(int WarehouseId, string? Item, string? ItemEn, string? BatchNo,
		string? Warehouse, string? WarehouseEn, DateTime Expiry, string? Qty, int KeeperEmployeeId);

	public sealed class StockBatchExpiryRule : ITaskOrchestrationRule
	{
		public const string Rule = StockBatchExpiryKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			var p = envelope.Payload;
			int wh = HospitalWorkEvents.IntOf(p, "warehouseId") ?? 0;
			if (id <= 0 || wh <= 0) return TaskProjectionDecision.Ignore;
			string key = StockBatchExpiryKeys.KeyFor(id, wh);
			if (envelope.EventType == StockBatchExpiryFacts.Cleared)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != StockBatchExpiryFacts.Expiring) return TaskProjectionDecision.Ignore;

			string item = HospitalWorkEvents.StringOf(p, "item") is { Length: > 0 } i ? i : "#" + id;
			string itemEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "itemEn"), item);
			string batch = HospitalWorkEvents.StringOf(p, "batchNo") is { Length: > 0 } bn ? bn : "#" + id;
			string place = HospitalWorkEvents.StringOf(p, "warehouse") is { Length: > 0 } w ? w : "#" + wh;
			string placeEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "warehouseEn"), place);
			var expiry = (HospitalWorkEvents.DateOf(p, "expiry") ?? envelope.OccurredAt).Date;
			bool gone = expiry < envelope.OccurredAt.Date;
			int keeper = HospitalWorkEvents.IntOf(p, "keeperEmployeeId") is int k && k > 0 ? k : 0;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.ExpiringStock)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {item} — {batch} · {place} — {(gone ? "انتهت" : "تنتهي")} {VatPeriods.DayAr(expiry)}",
				TitleEn = $"{spec.NameEn}: {itemEn} — {batch} · {placeEn} — {(gone ? "expired" : "expires")} {VatPeriods.DayEn(expiry)}",
				AssigneeEmployeeId = keeper,
				NotifyAssignee = keeper > 0,
				SourceDueDate = StockBatchExpiryKeys.DueOf(expiry, envelope.OccurredAt),
				EntityType = EntityRegistry.StockBatch,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record StockBatchExpiryResult(int Opened, int Closed);

	public static class StockBatchExpiryReconcile
	{
		public const int MaxPerPass = 300;

		public static async Task<StockBatchExpiryResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			DateTime horizon = now.Date.AddDays(StockBatchExpiryKeys.NearDays + 1);
			string b = StockBatchExpiryKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			// What is LEFT of each dated batch per warehouse: the same signed sum the inventory board and the pharmacy use.
			var near = db.StockBatches.AsNoTracking()
				.Where(x => x.CompanyID == companyId && x.ExpiryDate != null && x.ExpiryDate < horizon).Select(x => x.ID);
			var left = await db.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == companyId && m.BatchId != null && near.Contains(m.BatchId.Value))
				.GroupBy(m => new { m.BatchId, m.WarehouseId, m.ItemId })
				.Select(g => new { BatchId = g.Key.BatchId!.Value, g.Key.WarehouseId, g.Key.ItemId, Qty = g.Sum(m => m.Direction * m.QtyBase) })
				.Where(x => x.Qty > 0)
				.OrderBy(x => x.BatchId).ThenBy(x => x.WarehouseId).Take(MaxPerPass)
				.ToListAsync(ct);

			int opened = 0;
			var fresh = left.Where(x => !ledger.ContainsKey(StockBatchExpiryKeys.KeyFor(x.BatchId, x.WarehouseId))).ToList();
			if (fresh.Count > 0)
			{
				var batchIds = fresh.Select(x => x.BatchId).Distinct().ToList();
				var itemIds = fresh.Select(x => x.ItemId).Distinct().ToList();
				var whIds = fresh.Select(x => x.WarehouseId).Distinct().ToList();
				var batches = await db.StockBatches.AsNoTracking().Where(x => batchIds.Contains(x.ID))
					.Select(x => new { x.ID, x.BatchNo, x.ExpiryDate }).ToDictionaryAsync(x => x.ID, ct);
				var items = await db.Items.AsNoTracking().Where(x => x.CompanyID == companyId && x.IsActive && itemIds.Contains(x.ID))
					.Select(x => new { x.ID, x.Name, x.NameEn }).ToDictionaryAsync(x => x.ID, ct);
				var places = await db.Warehouses.AsNoTracking().Where(x => x.CompanyID == companyId && whIds.Contains(x.ID))
					.Select(x => new { x.ID, x.Name, x.NameEn, x.Code, x.KeeperEmployeeId }).ToDictionaryAsync(x => x.ID, ct);
				foreach (var x in fresh)
				{
					if (!items.TryGetValue(x.ItemId, out var it) || !batches.TryGetValue(x.BatchId, out var bt) || bt.ExpiryDate == null) continue;
					places.TryGetValue(x.WarehouseId, out var wh);
					var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.StockBatch, x.BatchId, StockBatchExpiryFacts.Expiring, null, now,
						new StockBatchExpiryPayload(x.WarehouseId, it.Name, it.NameEn, bt.BatchNo, wh?.Name ?? wh?.Code, wh?.NameEn, bt.ExpiryDate.Value,
							x.Qty.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), wh?.KeeperEmployeeId ?? 0)), ct);
					if (StateReconcileKit.Opened(r)) opened++;
				}
			}

			int closed = 0;
			var still = left.Select(x => StockBatchExpiryKeys.KeyFor(x.BatchId, x.WarehouseId)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || still.Contains(key)) continue;
				var parts = key[b.Length..].TrimEnd(':').Split(':');
				if (parts.Length != 2 || !int.TryParse(parts[0], out int batchId) || !int.TryParse(parts[1], out int whId)) continue;
				decimal qty = await db.StockMovements.AsNoTracking()
					.Where(m => m.CompanyID == companyId && m.BatchId == batchId && m.WarehouseId == whId)
					.SumAsync(m => (decimal?)(m.Direction * m.QtyBase), ct) ?? 0m;
				if (qty > 0) continue;   // beyond the cap, still on the shelf
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.StockBatch, batchId, StockBatchExpiryFacts.Cleared, null, now,
					new StockBatchExpiryPayload(whId, null, null, null, null, null, now, null, 0)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
