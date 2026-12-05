namespace CrossBuy.Models.Context.Loyalty
{
	// GIFT CARDS / STORED VALUE. A sellable prepaid balance the guest can spend later.
	//
	// THE BALANCE IS DERIVED — Σ of the signed GiftCardMovement.Amount, NEVER a stored column. Same discipline as
	// PointsMovement and batch on-hand: no stored-balance lost-update. A sale, top-up or redemption is one movement.
	//
	// MONEY, NOT MEMO. Unlike loyalty points, a gift card is REAL MONEY the shop owes the bearer. Selling one is
	// NOT revenue — it is cash received against a LIABILITY (Dr cash / Cr gift-card liability), settled only when the
	// card is spent. The GL is posted by GiftCardService through JournalEntryService (the sole GL writer) at issue;
	// at redemption the liability is drawn down by the sale-settlement tender, exactly as the loyalty «Points» tender
	// draws down its liability. This ledger records the per-card balance; the GL records the company's obligation.
	public class GiftCard
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string Code { get; set; } = "";              // unique per company — what the bearer presents
		public int? CustomerId { get; set; }                // optional: a card registered to a known guest
		public int? CurrencyId { get; set; }                // the card's currency (null → company functional)
		public decimal InitialAmount { get; set; }          // the face value sold (for display; the live balance is derived)
		public string Status { get; set; } = "Active";      // Active | Void
		public DateTime? ExpiryDate { get; set; }           // optional; a card past expiry cannot be redeemed
		public int? IssuedByEmployeeId { get; set; }
		public int? IssueJournalEntryId { get; set; }       // the Dr cash / Cr liability entry (for reversal on void)
		public DateTime CreatedAt { get; set; }
		public int? CreatedBy { get; set; }
	}

	// One movement on a card. The balance is Σ Amount. Reverse-never-delete: a void/refund posts a NEGATIVE movement.
	public class GiftCardMovement
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int GiftCardId { get; set; }
		// Issue | TopUp | Redeem | RedeemReversal | Void
		// Issue/TopUp are POSITIVE; Redeem/Void are NEGATIVE. Redeem is negative but is NOT a reversal — anything
		// deciding "how much was spent" must filter on Kind, not on the sign (same trap as PointsMovement).
		public string Kind { get; set; } = "Issue";
		public decimal Amount { get; set; }                 // SIGNED money: +issue/+topup, −redeem/−void
		public int? SourceInvoiceId { get; set; }           // the sale a Redeem paid toward (trace + reversal anchor)
		public string? SourceDocType { get; set; }
		public int? SourceDocId { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedBy { get; set; }
	}
}
