using CrossBuy.Models.Platform;

namespace CrossBuy.BL
{
	// =============================================================================================
	// CANCELLING A WHOLE RESTAURANT ORDER (SYSTEM-GAPS-MASTER §10 0.1).
	//
	// RemoveLineAsync has always refused to delete a line already sent to the kitchen. Discarding the WHOLE
	// order went round that: PosAppController.DiscardOrder checked only CanOrder, so any waiter could make a
	// served order disappear with no reason and no name on it. That is the classic void-fraud path.
	//
	// NOW, when any line has reached the kitchen (the SAME guard RemoveLineAsync uses,
	// PosOrderService.ReachedKitchen): a manager must approve, a reason must be chosen, and
	// PosOrder.Voided records who cancelled, who approved and why, in the same commit as the status change.
	// An order with nothing sent cancels as before (a walk-in abandoned before anything was cooked), and it
	// is recorded too, because "who cancelled" is worth knowing either way.
	// =============================================================================================
	public static class PosDiscardReasons
	{
		public const string CustomerLeft = "CustomerLeft";
		public const string WrongOrder = "WrongOrder";
		public const string Complaint = "Complaint";
		public const string Duplicate = "Duplicate";
		public const string Other = "Other";

		public static readonly IReadOnlyList<string> All = new[] { CustomerLeft, WrongOrder, Complaint, Duplicate, Other };

		public static bool IsKnown(string? code) => code != null && All.Contains(code, StringComparer.Ordinal);
	}

	public static class PosDiscardPolicy
	{
		public const string VoidedEvent = "PosOrder.Voided";

		// Refusal messages are resource KEYS: the controller shows them through the localizer.
		public const string NoActor = "The person cancelling the order could not be identified";
		public const string NeedsManager = "Items of this order were already sent to the kitchen: a manager must approve the cancellation";
		public const string NeedsReason = "Choose the reason for cancelling the order";

		/// Decided before anything is written. `reachedKitchen` is whether any line has SentQty > 0.
		public static string? Refusal(bool reachedKitchen, int actorEmployeeId, int? approverEmployeeId, string? reasonCode)
		{
			if (actorEmployeeId <= 0) return NoActor;
			if (!reachedKitchen) return null;
			if (approverEmployeeId is not > 0) return NeedsManager;
			if (!PosDiscardReasons.IsKnown(reasonCode)) return NeedsReason;
			return null;
		}

		/// The event recorded with the status change. PosOrder has no timeline (SupportsTimeline = false), so
		/// this is the audit record; the payload holds codes and ids only, never free text.
		public static BusinessEventRecord VoidedRecord(int companyId, int orderId, int actorEmployeeId,
			int? approverEmployeeId, string? reasonCode, bool reachedKitchen) => new()
		{
			EntityCode = CrossBuy.BL.Platform.EntityRegistry.PosOrder,
			EntityId = orderId,
			EventType = VoidedEvent,
			Payload = new
			{
				reasonCode = PosDiscardReasons.IsKnown(reasonCode) ? reasonCode : null,
				reachedKitchen,
				approvedByEmployeeId = approverEmployeeId,
				sourceModule = "Pos",
			},
			PayloadVersion = 1,
			Visibility = BusinessEventVisibility.Internal,
			CompanyIdOverride = companyId,
			ActorEmployeeIdOverride = actorEmployeeId,
			OccurredAt = DateTime.UtcNow,
			DedupKey = $"{VoidedEvent}:{companyId}:{orderId}",
		};
	}
}
