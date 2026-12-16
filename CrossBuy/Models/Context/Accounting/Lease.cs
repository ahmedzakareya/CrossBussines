using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING item 22 (ACCOUNTING-GAPS-BRIEF): IFRS 16 leases, lessee side.
	// Schema: deploy/sql/accounting_item22_leases.sql (no EF migrations). The arithmetic is BL/LeaseMath.cs; every entry
	// is made by JournalEntryService (one of the two writers) from LeaseService.

	/// عقد إيجار — fixed monthly payments over TermMonths, discounted at AnnualRate.
	///   Activation: Dr right-of-use asset (RouAmount) / Cr lease liability (InitialLiability) / Cr payment account (initial direct costs).
	///   Each month: Dr interest / Dr lease liability (principal) / Cr payment account (payment);
	///               Dr depreciation expense / Cr accumulated depreciation of the right-of-use asset.
	public class Lease
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		[MaxLength(40)] public string LeaseNo { get; set; } = "";
		[MaxLength(200)] public string Name { get; set; } = "";
		[MaxLength(200)] public string? NameEn { get; set; }
		public int? VendorId { get; set; }
		public int? BranchId { get; set; }
		public int? CostCenterId { get; set; }
		[Column(TypeName = "date")] public DateTime StartDate { get; set; }
		public int TermMonths { get; set; }
		public decimal PaymentAmount { get; set; }
		[MaxLength(10)] public string PaymentTiming { get; set; } = CrossBuy.BL.LeaseTimings.Arrears;
		[Column(TypeName = "decimal(9,6)")] public decimal AnnualRate { get; set; }
		public decimal InitialDirectCosts { get; set; }
		public int RouAssetAccountId { get; set; }
		public int RouAccumDepAccountId { get; set; }
		public int LiabilityAccountId { get; set; }
		public int InterestAccountId { get; set; }
		public int DepreciationAccountId { get; set; }
		/// Cash or bank, or a payable: chosen per lease, never defaulted.
		public int PaymentAccountId { get; set; }
		/// Frozen at activation; NULL while Draft.
		public decimal? InitialLiability { get; set; }
		public decimal? RouAmount { get; set; }
		public int? RecognitionJournalEntryId { get; set; }
		[MaxLength(20)] public string Status { get; set; } = LeaseStatuses.Draft;
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }

		public ICollection<LeaseScheduleLine> Lines { get; set; } = new List<LeaseScheduleLine>();
	}

	/// One month of a lease. Posted once: the claim (Pending/Failed -> Posted) and the entry are one transaction.
	public class LeaseScheduleLine
	{
		public int ID { get; set; }
		public int LeaseId { get; set; }
		public int No { get; set; }
		[Column(TypeName = "date")] public DateTime PeriodDate { get; set; }
		public decimal OpeningLiability { get; set; }
		public decimal Interest { get; set; }
		public decimal Payment { get; set; }
		public decimal Principal { get; set; }
		public decimal ClosingLiability { get; set; }
		public decimal Depreciation { get; set; }
		[MaxLength(20)] public string Status { get; set; } = LeaseLineStatuses.Pending;
		public int? JournalEntryId { get; set; }
		[MaxLength(400)] public string? Error { get; set; }
		public int? PostedBy { get; set; }
		public DateTime? PostedAt { get; set; }

		// Named, not left to convention (EF would look for "LeaseID" on the navigation; the column is LeaseId).
		[ForeignKey(nameof(LeaseId))]
		public Lease? Lease { get; set; }
	}

	public static class LeaseStatuses
	{
		public const string Draft = "Draft";
		public const string Active = "Active";
		public const string Completed = "Completed";
		public const string Cancelled = "Cancelled";
	}

	public static class LeaseLineStatuses
	{
		public const string Pending = "Pending";
		public const string Posted = "Posted";
		/// Above the approval threshold: saved as a draft entry for the chief accountant to approve.
		public const string Draft = "Draft";
		public const string Failed = "Failed";
		public const string Cancelled = "Cancelled";
	}
}
