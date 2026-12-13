namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF items 3 and 4): recurring journals and auto-reversing accruals.
	// Schema: deploy/sql/accounting_phase1_recurring_journals.sql (no EF migrations). None of these tables is
	// a ledger: every amount reaches the GL only through JournalEntryService, as a normal entry.

	/// قيد متكرر — a journal template posted on a schedule (rent, depreciation of a lease, a monthly accrual).
	/// It is made FROM a posted manual entry, whose lines it copies, so there is one line editor in the product.
	public class RecurringJournal
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public string Frequency { get; set; } = RecurringFrequencies.Monthly;   // Monthly / Quarterly / Yearly
		/// Day of the month the entry is dated on: 1..28, or 0 for the month's LAST day.
		public byte DayOfMonth { get; set; }
		public DateTime StartDate { get; set; }
		public DateTime? EndDate { get; set; }
		/// The next date an entry is due. Advanced only after that date's entry was written.
		public DateTime NextRunDate { get; set; }
		public DateTime? LastRunDate { get; set; }
		/// Post each entry, or leave it a draft for review. Above the approval threshold it is a draft anyway.
		public bool AutoPost { get; set; } = true;
		/// An ACCRUAL: each entry is reversed automatically on the first day after its period.
		public bool ReverseNextPeriod { get; set; }
		public bool IsActive { get; set; } = true;
		public int? SourceEntryId { get; set; }      // the posted entry it was made from (information only)
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public DateTime? DeletedAt { get; set; }

		public ICollection<RecurringJournalLine> Lines { get; set; } = new List<RecurringJournalLine>();
	}

	public class RecurringJournalLine
	{
		public int ID { get; set; }
		public int RecurringJournalId { get; set; }
		public int LineNo { get; set; }
		public int AccountId { get; set; }
		public decimal Debit { get; set; }
		public decimal Credit { get; set; }
		public int? CostCenterId { get; set; }
		public int? ProjectId { get; set; }
		public string? Description { get; set; }
		public string? DescriptionEn { get; set; }
	}

	/// One due date of a template, written once (unique per template and date), whatever happened.
	public class RecurringJournalRun
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int RecurringJournalId { get; set; }
		public DateTime RunDate { get; set; }
		public int? JournalEntryId { get; set; }
		public string Status { get; set; } = "";     // Posted / Draft / Failed
		public string? Error { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// عكس تلقائي — a posted entry that is reversed automatically on a date (an accrual).
	public class JournalAutoReversal
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int JournalEntryId { get; set; }
		public DateTime ReverseOn { get; set; }
		public string Status { get; set; } = JournalAutoReversalStatuses.Pending;   // Pending / Done / Cancelled
		public int? ReversalEntryId { get; set; }
		public string? LastError { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? DoneBy { get; set; }
		public DateTime? DoneAt { get; set; }
	}

	public static class RecurringFrequencies
	{
		public const string Monthly = "Monthly";
		public const string Quarterly = "Quarterly";
		public const string Yearly = "Yearly";
		public static readonly IReadOnlyList<string> All = new[] { Monthly, Quarterly, Yearly };
		public static int Months(string f) => f == Quarterly ? 3 : f == Yearly ? 12 : 1;
	}

	public static class JournalAutoReversalStatuses
	{
		public const string Pending = "Pending";
		public const string Done = "Done";
		public const string Cancelled = "Cancelled";
	}
}
