using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (item 10): cheques WE write, and the due-date follow-up for every cheque, ours and our customers'.
	// Schema: deploy/sql/accounting_phase1_issued_cheques.sql (SQL-88).
	//
	// A cheque we write is a promise the bank keeps later, so it is booked in two steps, the mirror of ReceiptCheque:
	//   ISSUE  — to a supplier it is a payment voucher (PayableService.CreatePaymentAsync, unchanged: it settles the
	//            oldest open invoices) whose credit account is the company's «cheques payable» account instead of the bank;
	//            to anyone else it is an entry Dr the account it pays / Cr cheques payable.
	//   CLEAR  — the bank paid it: Dr cheques payable / Cr the bank account it was drawn on.
	//   VOID   — it was cancelled before the bank paid it: the issue entry is REVERSED (and a supplier payment's invoice
	//            allocations get equal and opposite rows, so those invoices are open again). Nothing is deleted.
	// The cheques-payable account is a SETTING the accountant picks; nothing in code names an account code.

	public static class IssuedChequeStatuses
	{
		public const string Outstanding = "Outstanding";
		public const string Cleared = "Cleared";
		public const string Voided = "Voided";
	}

	public class IssuedCheque
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		[MaxLength(40)] public string ChequeNo { get; set; } = "";
		/// The bank account the cheque is drawn on (the bank register, which carries its GL account).
		public int BankAccountId { get; set; }
		[MaxLength(200)] public string PayeeName { get; set; } = "";
		/// A supplier: the cheque is a payment voucher (PaymentId). Otherwise DebitAccountId says what it pays.
		public int? VendorId { get; set; }
		public int? PaymentId { get; set; }
		public int? DebitAccountId { get; set; }
		public decimal Amount { get; set; }
		[Column(TypeName = "date")] public DateTime IssueDate { get; set; }
		/// The date written on the cheque. Later than the issue date = a post-dated cheque.
		[Column(TypeName = "date")] public DateTime DueDate { get; set; }
		[MaxLength(400)] public string? Memo { get; set; }
		[MaxLength(20)] public string Status { get; set; } = IssuedChequeStatuses.Outstanding;
		public int? IssueEntryId { get; set; }
		/// The cheques-payable account the issue entry credited, frozen so clearing uses the same account even if the
		/// setting changes later.
		public int PayableAccountId { get; set; }
		[Column(TypeName = "date")] public DateTime? ClearedDate { get; set; }
		public int? ClearingEntryId { get; set; }
		public DateTime? VoidedAt { get; set; }
		[MaxLength(400)] public string? VoidReason { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
	}

	/// One row per company: the cheques-payable account, and how many days ahead a cheque's due date becomes a task.
	public class ChequeSetting
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int? IssuedPayableAccountId { get; set; }
		public int ReminderDays { get; set; } = 3;
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
	}
}
