using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (item 13): the supplier payment run (accounting_phase1_payment_runs.sql).
	public static class PaymentRunStatuses
	{
		public const string Draft = "Draft";
		public const string Approved = "Approved";
		public const string Paid = "Paid";
		public const string Cancelled = "Cancelled";
	}

	/// One batch of supplier payments from one bank account on one date. Draft -> Approved (by a second person) -> Paid,
	/// or Cancelled with a reason. Paying it posts one payment voucher per supplier through PayableService.
	public class PaymentRun
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string? RunNo { get; set; }
		public int BankAccountId { get; set; }
		public int? CurrencyId { get; set; }
		[Column(TypeName = "date")] public DateTime PayDate { get; set; }
		[Column(TypeName = "date")] public DateTime DueBy { get; set; }
		public string Status { get; set; } = PaymentRunStatuses.Draft;
		public decimal Total { get; set; }
		public string? Notes { get; set; }
		public int CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? ApprovedBy { get; set; }
		public DateTime? ApprovedAt { get; set; }
		public int? PaidBy { get; set; }
		public DateTime? PaidAt { get; set; }
		public int? CancelledBy { get; set; }
		public DateTime? CancelledAt { get; set; }
		public string? CancelReason { get; set; }
		public DateTime? FileExportedAt { get; set; }
	}

	/// One supplier invoice in a run. IsOpen holds the invoice while the run is open (one open run per invoice);
	/// paying or cancelling releases it, and a paid line names the payment voucher that settled it.
	public class PaymentRunLine
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int PaymentRunId { get; set; }
		public int VendorId { get; set; }
		public int PurchaseInvoiceId { get; set; }
		public decimal Amount { get; set; }
		public bool IsOpen { get; set; } = true;
		public int? PaymentId { get; set; }
	}

	/// The supplier's bank account for the transfer file: one per supplier.
	public class VendorBankAccount
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int VendorId { get; set; }
		public string BeneficiaryName { get; set; } = "";
		public string Iban { get; set; } = "";
		public string? BankName { get; set; }
		public string? SwiftCode { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime UpdatedAt { get; set; }
	}
}
