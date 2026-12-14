using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 11): petty cash and custody (العُهد النقدية).
	// Schema: deploy/sql/accounting_phase1_petty_cash.sql (no EF migrations).
	// A fund is cash an employee holds for the company on its own asset account. Its balance is NEVER stored: it is
	// the ledger balance of that account. Nothing here writes the ledger: every top-up, approved claim and return is
	// an entry made by JournalEntryService (one of the two writers), in the same transaction as the movement's claim.
	// Employee advances are NOT here: they are HR loans (EmployeeLoans, kind Advance) and are only read and reconciled.

	/// عهدة نقدية — a petty-cash fund held by one employee, topped up to at most its float limit.
	public class PettyCashFund
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		[MaxLength(200)] public string Name { get; set; } = "";
		[MaxLength(200)] public string? NameEn { get; set; }
		public int CustodianEmployeeId { get; set; }
		/// The fund's own asset account; no other open fund, bank account or cash box may use it.
		public int AccountId { get; set; }
		/// The most the custodian may hold: a top-up may not take the balance above it.
		public decimal FloatLimit { get; set; }
		[MaxLength(20)] public string Status { get; set; } = PettyCashFundStatuses.Open;
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? ClosedBy { get; set; }
		public DateTime? ClosedAt { get; set; }
	}

	/// One movement of a fund: a top-up (Dr fund / Cr cash or bank), an expense claim (Dr expenses / Cr fund) or a
	/// return of cash (Dr cash or bank / Cr fund).
	public class PettyCashMovement
	{
		public int ID { get; set; }
		public int FundId { get; set; }
		[MaxLength(20)] public string Kind { get; set; } = PettyCashKinds.TopUp;
		[Column(TypeName = "date")] public DateTime MovementDate { get; set; }
		public decimal Amount { get; set; }
		/// The bank or cash-box account on the other side of a top-up or a return; null for a claim.
		public int? CashAccountId { get; set; }
		[MaxLength(400)] public string? Description { get; set; }
		[MaxLength(20)] public string Status { get; set; } = PettyCashMovementStatuses.Submitted;
		public int? JournalEntryId { get; set; }
		[MaxLength(400)] public string? RejectReason { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? DecidedBy { get; set; }
		public DateTime? DecidedAt { get; set; }

		// Named, not left to convention (see the amortization lesson): the key is FundId, not PettyCashFundID.
		[ForeignKey(nameof(FundId))]
		public PettyCashFund? Fund { get; set; }
		public ICollection<PettyCashClaimLine> Lines { get; set; } = new List<PettyCashClaimLine>();
	}

	/// One receipt of an expense claim: what was spent, on which expense account.
	public class PettyCashClaimLine
	{
		public int ID { get; set; }
		public int MovementId { get; set; }
		public int AccountId { get; set; }
		public decimal Amount { get; set; }
		public int? CostCenterId { get; set; }
		[MaxLength(400)] public string? Description { get; set; }
		[MaxLength(60)] public string? ReceiptNo { get; set; }

		[ForeignKey(nameof(MovementId))]
		public PettyCashMovement? Movement { get; set; }
	}

	public static class PettyCashFundStatuses
	{
		public const string Open = "Open";
		public const string Closed = "Closed";
	}

	public static class PettyCashKinds
	{
		public const string TopUp = "TopUp";
		public const string Claim = "Claim";
		public const string Return = "Return";
	}

	public static class PettyCashMovementStatuses
	{
		/// A claim waiting for the accountant's review. Top-ups and returns are never Submitted: they post at once.
		public const string Submitted = "Submitted";
		public const string Posted = "Posted";
		/// Above the approval threshold: its entry is a draft waiting for the chief accountant.
		public const string Draft = "Draft";
		public const string Rejected = "Rejected";
	}
}
