namespace CrossBuy.Models.Platform
{
    // Receipt.Created / Payment.Created / Receipt.Reversed / Payment.Reversed (PayloadVersion 1).
    //
    // The same facts the read-time history (MoneyDocLegacyTimeline) already shows to anyone who may open the
    // voucher: its number, amount, method and party. Nothing from the journal lines. Channel marks a voucher
    // a cashier's till raised by itself (SalesInvoiceEventPayload.ChannelPos) — that money is the shift's
    // work, already credited by PosShift.Closed, so no person gets a second task for it.
    public sealed class MoneyDocEventPayload
    {
        public const int Version = 1;

        // A settlement another document raised by itself (retention / advance recovery of a progress
        // bill). The person's work is the bill, not this voucher.
        public const string ChannelProjectBilling = "ProjectBilling";

        public string? DocNo { get; init; }
        public decimal Amount { get; init; }
        public string? Method { get; init; }
        public string? PartyName { get; init; }
        public string? Channel { get; init; }
        public string? JournalNumber { get; init; }
        public string? Reason { get; init; }        // Reversed only

        // Allocated only: the invoice this amount settled (Amount is then the allocated part, not the voucher).
        public int? AppliedToId { get; init; }
        public string? AppliedToNo { get; init; }
    }
}
