using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// GOODS THAT LEFT WITHOUT AN INVOICE ARE REVENUE NOBODY IS CHASING  (Tasks hub §9.35)
	//
	// A posted delivery note whose InvoiceId is null - the Selling board's own definition of "uninvoiced"
	// (SellingBoardService) - is one queue task «فوترة إذن تسليم DN-…», due the day after the delivery. When the note is
	// billed (SellingService sets InvoiceId) or stops being Posted, the task closes as NOT-WORK: the invoice already
	// creates its own work-done task for whoever issued it, and crediting this reminder too would count the sale twice.
	// A reconcile pass like §9.32: the selling writer is not touched.
	// =============================================================================================
	public static class DeliveryInvoicingKeys
	{
		public const string Rule = "DeliveryInvoicing";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int deliveryId) => $"{Base}{deliveryId}:";   // the colon: 5 must not match 50
	}

	public static class DeliveryInvoicingFacts
	{
		public const string Uninvoiced = EntityRegistry.DeliveryNote + ".AwaitingInvoice";
		public const string Settled = EntityRegistry.DeliveryNote + ".InvoicedOrGone";
	}

	public sealed record DeliveryInvoicingPayload(string DeliveryNo, DateTime DeliveryDate);

	public sealed class DeliveryInvoicingRule : ITaskOrchestrationRule
	{
		public const string Rule = DeliveryInvoicingKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			string key = DeliveryInvoicingKeys.KeyFor(id);
			if (envelope.EventType == DeliveryInvoicingFacts.Settled)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != DeliveryInvoicingFacts.Uninvoiced) return TaskProjectionDecision.Ignore;

			var p = envelope.Payload;
			string no = HospitalWorkEvents.StringOf(p, "deliveryNo") is { Length: > 0 } n ? n : "#" + id;
			var delivered = HospitalWorkEvents.DateOf(p, "deliveryDate") ?? envelope.OccurredAt;
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.SalesDeliveryInvoicing)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {no}",
				TitleEn = $"{spec.NameEn}: {no}",
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = delivered.Date.AddDays(1),
				EntityType = EntityRegistry.DeliveryNote,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record DeliveryInvoicingResult(int Opened, int Closed);

	public static class DeliveryInvoicingReconcile
	{
		public const int MaxPerPass = 300;
		private const string Posted = "Posted";

		public static async Task<DeliveryInvoicingResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = DeliveryInvoicingKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			var waiting = await db.DeliveryNotes.AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.Status == Posted && d.InvoiceId == null)
				.OrderBy(d => d.ID).Take(MaxPerPass)
				.Select(d => new { d.ID, d.DeliveryNo, d.DeliveryDate }).ToListAsync(ct);

			int opened = 0, closed = 0;
			foreach (var d in waiting)
			{
				if (ledger.ContainsKey(DeliveryInvoicingKeys.KeyFor(d.ID))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.DeliveryNote, d.ID, DeliveryInvoicingFacts.Uninvoiced, null, now,
					new DeliveryInvoicingPayload(d.DeliveryNo ?? "#" + d.ID, d.DeliveryDate)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var stillWaiting = waiting.Select(d => DeliveryInvoicingKeys.KeyFor(d.ID)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || stillWaiting.Contains(key)) continue;
				if (!int.TryParse(key[b.Length..].TrimEnd(':'), out int id)) continue;
				// the waiting list is capped: a note beyond the cap is not proof that it was billed
				if (await db.DeliveryNotes.AsNoTracking().AnyAsync(d => d.ID == id && d.CompanyID == companyId && d.Status == Posted && d.InvoiceId == null, ct)) continue;
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.DeliveryNote, id, DeliveryInvoicingFacts.Settled, null, now,
					new DeliveryInvoicingPayload("#" + id, now)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
