using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 18): prepaid expenses and deferred revenue.
	// Schema: deploy/sql/accounting_phase1_amortization.sql (no EF migrations).
	// A schedule spreads an amount already sitting on a balance-sheet account over N months. Nothing here writes
	// the ledger: every monthly entry is made by JournalEntryService.CreateAndPostAsync (one of the two writers).

	/// جدول إطفاء — one prepaid expense (rent paid for a year) or one deferred revenue (a subscription collected in
	/// advance), released to profit and loss in equal monthly instalments.
	///   Prepaid : each month  Dr the expense account  / Cr the prepaid asset account.
	///   Deferred: each month  Dr the deferred revenue  / Cr the revenue account.
	public class AmortizationSchedule
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		[MaxLength(20)] public string Kind { get; set; } = AmortizationKinds.Prepaid;
		[MaxLength(200)] public string Name { get; set; } = "";
		[MaxLength(200)] public string? NameEn { get; set; }
		public decimal TotalAmount { get; set; }
		public int Months { get; set; }
		/// The first month released; each instalment is dated the LAST day of its month.
		[Column(TypeName = "date")] public DateTime StartDate { get; set; }
		/// The prepaid asset (Prepaid) or the deferred revenue liability (Deferred).
		public int BalanceAccountId { get; set; }
		/// The expense (Prepaid) or the revenue (Deferred) the amount is released to.
		public int PlAccountId { get; set; }
		public int? CostCenterId { get; set; }
		[MaxLength(20)] public string Status { get; set; } = AmortizationStatuses.Active;
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }

		public ICollection<AmortizationLine> Lines { get; set; } = new List<AmortizationLine>();
	}

	/// One month of a schedule. Posted once: the claim (Pending/Failed -> Posted) and the entry are one transaction.
	public class AmortizationLine
	{
		public int ID { get; set; }
		public int ScheduleId { get; set; }
		public int No { get; set; }
		[Column(TypeName = "date")] public DateTime PostingDate { get; set; }
		public decimal Amount { get; set; }
		[MaxLength(20)] public string Status { get; set; } = AmortizationLineStatuses.Pending;
		public int? JournalEntryId { get; set; }
		[MaxLength(400)] public string? Error { get; set; }
		public int? PostedBy { get; set; }
		public DateTime? PostedAt { get; set; }

		// Named, not left to convention: by convention EF looked for "AmortizationScheduleID", a column that does not exist.
		[ForeignKey(nameof(ScheduleId))]
		public AmortizationSchedule? Schedule { get; set; }
	}

	public static class AmortizationKinds
	{
		public const string Prepaid = "Prepaid";
		public const string Deferred = "Deferred";
		public static readonly string[] All = { Prepaid, Deferred };
	}

	public static class AmortizationStatuses
	{
		public const string Active = "Active";
		public const string Completed = "Completed";
		public const string Cancelled = "Cancelled";
	}

	public static class AmortizationLineStatuses
	{
		public const string Pending = "Pending";
		public const string Posted = "Posted";
		/// Above the approval threshold: saved as a draft entry for the chief accountant to approve.
		public const string Draft = "Draft";
		public const string Failed = "Failed";
		public const string Cancelled = "Cancelled";
	}
}
