using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// AN OFFLINE SALE THAT DID NOT REPLAY CLEANLY IS A REVIEW NOBODY WAS ASKED FOR  (Tasks hub §9.38)
	//
	// POS-9e records a conflict when an offline order replays (negative stock, inactive item, price difference, receipt
	// number). The record is non-blocking; a manager is meant to review it on /Pos/SyncConflicts and press
	// "Acknowledge". Nothing told anyone: two conflicts from July were still open in December.
	// An open conflict → one queue task «مراجعة تعارض مزامنة نقطة البيع», due the day after it was recorded.
	// "Acknowledged" completes it as work, credited to the acknowledger when the screen recorded one; a vanished
	// conflict closes as not-work. A reconcile pass like §9.32: PosSetupService is not touched.
	// =============================================================================================
	public static class PosSyncConflictKeys
	{
		public const string Rule = "PosSyncConflict";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int conflictId) => $"{Base}{conflictId}:";   // the colon: 5 must not match 50
	}

	public static class PosSyncConflictFacts
	{
		public const string Open = EntityRegistry.PosSyncConflict + ".AwaitingReview";
		public const string Acknowledged = EntityRegistry.PosSyncConflict + ".Acknowledged";
		public const string Gone = EntityRegistry.PosSyncConflict + ".Gone";
	}

	public sealed record PosSyncConflictPayload(string ConflictType, string? ReceiptNo, int? OrderId, DateTime RecordedAt, string? Detail);

	public static class PosSyncConflictLabels
	{
		public static (string Ar, string En) Of(string? type) => type switch
		{
			"NegativeStock" => ("رصيد سالب", "negative stock"),
			"InactiveItem" => ("صنف موقوف", "inactive item"),
			"PriceDiff" => ("فرق سعر", "price difference"),
			"ReceiptNoDuplicate" => ("رقم إيصال مكرر", "duplicate receipt number"),
			"ReceiptNoMismatch" => ("رقم إيصال لا يطابق الجهاز", "receipt number mismatch"),
			_ => ("تعارض", "conflict"),
		};
	}

	public sealed class PosSyncConflictRule : ITaskOrchestrationRule
	{
		public const string Rule = PosSyncConflictKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			string key = PosSyncConflictKeys.KeyFor(id);
			if (envelope.EventType == PosSyncConflictFacts.Acknowledged)
				return TaskProjectionDecision.Complete(key, envelope.Actor?.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == PosSyncConflictFacts.Gone)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != PosSyncConflictFacts.Open) return TaskProjectionDecision.Ignore;

			var p = envelope.Payload;
			var (ar, en) = PosSyncConflictLabels.Of(HospitalWorkEvents.StringOf(p, "conflictType"));
			string what = HospitalWorkEvents.StringOf(p, "receiptNo") is { Length: > 0 } r ? r
				: KitchenWasteReviewRule.DecimalOf(p, "orderId") is decimal o ? "#" + (int)o : "#" + id;
			var recorded = HospitalWorkEvents.DateOf(p, "recordedAt") ?? envelope.OccurredAt;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.PosSyncConflictReview)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {ar} — {what}",
				TitleEn = $"{spec.NameEn}: {en} — {what}",
				Description = HospitalWorkEvents.StringOf(p, "detail"),
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = recorded.Date.AddDays(1),
				EntityType = EntityRegistry.PosSyncConflict,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record PosSyncConflictResult(int Opened, int Closed);

	public static class PosSyncConflictReconcile
	{
		public const int MaxPerPass = 300;
		private const string OpenStatus = "Open";

		public static async Task<PosSyncConflictResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = PosSyncConflictKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			var waiting = await (from c in db.PosSyncConflicts.AsNoTracking()
								 where c.CompanyId == companyId && c.Status == OpenStatus
								 orderby c.ID
								 select new { c.ID, c.ConflictType, c.OrderId, c.CreatedAt, c.Detail,
									 ReceiptNo = db.PosOrders.Where(o => o.ID == c.OrderId).Select(o => o.ReceiptNo).FirstOrDefault() })
								.Take(MaxPerPass).ToListAsync(ct);

			int opened = 0, closed = 0;
			foreach (var c in waiting)
			{
				if (ledger.ContainsKey(PosSyncConflictKeys.KeyFor(c.ID))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.PosSyncConflict, c.ID, PosSyncConflictFacts.Open, null, now,
					new PosSyncConflictPayload(c.ConflictType, c.ReceiptNo, c.OrderId, c.CreatedAt, c.Detail)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var stillWaiting = waiting.Select(c => PosSyncConflictKeys.KeyFor(c.ID)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || stillWaiting.Contains(key)) continue;
				if (!int.TryParse(key[b.Length..].TrimEnd(':'), out int id)) continue;
				var now2 = await db.PosSyncConflicts.AsNoTracking().Where(c => c.ID == id && c.CompanyId == companyId)
					.Select(c => new { c.Status, c.AckedByEmployeeId, c.AckedAt }).FirstOrDefaultAsync(ct);
				if (now2?.Status == OpenStatus) continue;   // beyond the cap, not proof of review
				bool acked = now2 != null;
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.PosSyncConflict, id,
					acked ? PosSyncConflictFacts.Acknowledged : PosSyncConflictFacts.Gone, acked ? now2!.AckedByEmployeeId : null, now2?.AckedAt ?? now,
					new PosSyncConflictPayload("", null, null, now, null)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
