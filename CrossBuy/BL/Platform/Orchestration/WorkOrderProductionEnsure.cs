using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// EVERY OPEN WORK ORDER HAS ITS PRODUCTION TASK  (Tasks hub §9.29)
	//
	// WorkOrderProductionOpenRule opens «تنفيذ أمر تشغيل» when an order is RELEASED. Orders that
	// were released before that rule existed - or by a path that recorded no event (seeded/imported
	// orders) - sit on the floor with no task, so they are invisible in the hub and in the team queue.
	//
	// This pass gives each such order its task from the order's CURRENT state. It does NOT record a
	// ManufWorkOrder.Released event: the release happened long ago (or outside the event platform), and
	// a fresh event would put a transition on the order's timeline that never happened now. Instead it
	// hands the SAME rule an in-memory envelope that is never stored - the task is identical to the one
	// a live release makes, and nothing pretends to be history.
	//
	// Idempotent twice over: an order whose ledger already holds any key under its prefix is skipped,
	// and the envelope's uid is derived from (company, order), so a repeat projects the same RuleKey and
	// TaskAutoLogs refuses the second task. An order that has produced part of its quantity gets its
	// progress the same way a live Produced event would set it.
	// =============================================================================================
	public static class WorkOrderProductionEnsure
	{
		public const int MaxPerPass = 200;
		private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);
		private static readonly string[] OpenStatuses = { "Released", "InProgress" };

		public static string LedgerPrefix => WorkOrderProductionKeys.Prefix(0)[..^2];   // "...WorkOrderProduction:"

		public static async Task<int> EnsureAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return 0;
			var orders = await db.ManufWorkOrders.AsNoTracking()
				.Where(w => w.CompanyID == companyId && OpenStatuses.Contains(w.Status))
				.OrderBy(w => w.ID).Take(MaxPerPass * 4)
				.Select(w => new { w.ID, w.WoNo, w.ItemId, w.Qty, w.ProducedQty, w.Status, w.PlannedStart, w.PlannedEnd })
				.ToListAsync(ct);
			if (orders.Count == 0) return 0;

			string prefix = LedgerPrefix;
			var keys = await db.TaskAutoLogs.AsNoTracking()
				.Where(l => l.CompanyId == companyId && l.RuleKey.StartsWith(prefix))
				.Select(l => l.RuleKey).ToListAsync(ct);
			var covered = new HashSet<int>();
			foreach (var k in keys)
			{
				string rest = k.Substring(prefix.Length);
				int colon = rest.IndexOf(':');
				if (colon > 0 && int.TryParse(rest.AsSpan(0, colon), out int id)) covered.Add(id);
			}

			var missing = orders.Where(o => !covered.Contains(o.ID)).Take(MaxPerPass).ToList();
			if (missing.Count == 0) return 0;

			var itemIds = missing.Select(o => o.ItemId).Distinct().ToList();
			var items = await db.Items.AsNoTracking()
				.Where(i => i.CompanyID == companyId && itemIds.Contains(i.ID))
				.Select(i => new { i.ID, i.ItemCode, i.Name, i.NameEn })
				.ToDictionaryAsync(i => i.ID, ct);

			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			int made = 0;
			foreach (var o in missing)
			{
				items.TryGetValue(o.ItemId, out var it);
				var payload = new ManufWorkOrderEventPayload
				{
					WorkOrderNumber = o.WoNo,
					ItemId = o.ItemId,
					ItemName = it == null ? null : (it.ItemCode ?? "") + " — " + it.Name,
					ItemNameEn = it == null ? null : (it.ItemCode ?? "") + " — " + (string.IsNullOrEmpty(it.NameEn) ? it.Name : it.NameEn),
					PlannedQuantity = o.Qty,
					CompletedQuantityAfter = o.ProducedQty,
					NewStatus = o.Status,
					PlannedStartDate = o.PlannedStart,
					PlannedEndDate = o.PlannedEnd,
				};
				var opened = await orchestration.ProjectAsync(Envelope(companyId, o.ID, ManufWorkOrderEvents.Released, "open", payload, now), ct);
				if (opened.Action != TaskProjectionAction.Create || opened.AlreadyProjected || opened.TaskId <= 0) continue;
				made++;
				if (o.ProducedQty > 0)
					await orchestration.ProjectAsync(Envelope(companyId, o.ID, ManufWorkOrderEvents.Produced, "progress", payload, now), ct);
			}
			return made;
		}

		private static BusinessEventEnvelope Envelope(int companyId, int workOrderId, string eventType, string part,
			ManufWorkOrderEventPayload payload, DateTime now) => new()
		{
			EventUid = StableUid($"{WorkOrderProductionKeys.Rule}:ensure:{companyId}:{workOrderId}:{part}"),
			EventType = eventType,
			Entity = new BusinessEventEntity { Code = EntityRegistry.ManufWorkOrder, Id = workOrderId },
			Actor = new BusinessEventActor { EmployeeId = null },
			Context = new BusinessEventContext { CompanyId = companyId },
			PayloadVersion = ManufWorkOrderEventPayload.Version,
			Visibility = BusinessEventVisibility.Internal,
			OccurredAt = now,
			Payload = JsonSerializer.SerializeToNode(payload, PayloadJson),
		};

		private static Guid StableUid(string seed) => new(MD5.HashData(Encoding.UTF8.GetBytes(seed)));
	}
}
