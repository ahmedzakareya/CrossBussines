namespace CrossBuy.Models.Platform
{
    // SalesReturn.* / PurchaseReturn.* (PayloadVersion 1): Created, Updated (an edit re-posted it), Reversed
    // (one of its entries was reversed). The same facts the read-time history (LegacyReturnTimeline) already
    // shows: number, party, the invoice it was against, total, and the entries. Never its lines or costs.
    // Channel "Pos" marks a cashier's return — that is the shift's work, not a task of its own.
    public sealed class ReturnDocEventPayload
    {
        public const int Version = 1;

        public string? ReturnNo { get; init; }
        public decimal Total { get; init; }
        public string? PartyName { get; init; }
        public string? AgainstInvoiceNo { get; init; }
        public string? Channel { get; init; }
        public string? JournalNumber { get; init; }          // the entry posted (Created/Updated) or the reversing entry (Reversed)
        public string? ReversedJournalNumber { get; init; }  // Reversed only: the entry that was undone
        public string? Reason { get; init; }
    }
}
