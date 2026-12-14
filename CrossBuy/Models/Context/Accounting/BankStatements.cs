using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 9): bank statement import and matching.
	// Schema: deploy/sql/accounting_phase1_bank_statements.sql (no EF migrations).
	// A statement is what the BANK says happened; the ledger is what WE recorded. Matching pairs one statement line
	// with one posted ledger line of the bank's GL account (a filtered UNIQUE index keeps a ledger line on one
	// statement line). Nothing here is posted: a line the ledger does not have becomes a journal through
	// JournalEntryService, and closing a statement writes the existing BankReconciliations row.

	public static class BankStatementFormats
	{
		public const string Excel = "Excel";
		public const string Csv = "Csv";
		public const string Mt940 = "Mt940";
	}

	public static class BankMatchKinds
	{
		/// Found by the rules: the same amount, a date within the window, and (when several fit) the same reference.
		public const string Auto = "Auto";
		/// Chosen by a person from the ledger lines of the same amount.
		public const string Manual = "Manual";
		/// The ledger line of a journal made from this statement line (a bank charge, interest, a transfer not yet recorded).
		public const string Journal = "Journal";
	}

	/// كشف حساب بنكي مستورد — one imported statement file of one bank account.
	public class BankStatement
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int BankAccountId { get; set; }
		[MaxLength(260)] public string FileName { get; set; } = "";
		[MaxLength(10)] public string Format { get; set; } = BankStatementFormats.Excel;
		/// SHA-256 of the file's bytes, hex: the same file cannot be imported twice for one bank.
		[MaxLength(64)][Column(TypeName = "char(64)")] public string FileHash { get; set; } = "";
		[Column(TypeName = "date")] public DateTime PeriodFrom { get; set; }
		[Column(TypeName = "date")] public DateTime PeriodTo { get; set; }
		public decimal? OpeningBalance { get; set; }
		public decimal? ClosingBalance { get; set; }
		public int LineCount { get; set; }
		/// Set when the statement is closed: the reconciliation it produced. A closed statement's matches are history.
		public int? BankReconciliationId { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? ClosedBy { get; set; }
		public DateTime? ClosedAt { get; set; }
	}

	/// One line of a statement. Amount is signed as the bank sees it: positive = money in, negative = money out.
	public class BankStatementLine
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int BankStatementId { get; set; }
		public int RowNo { get; set; }
		[Column(TypeName = "date")] public DateTime ValueDate { get; set; }
		public decimal Amount { get; set; }
		[MaxLength(100)] public string? Reference { get; set; }
		[MaxLength(400)] public string? Description { get; set; }
		public int? JournalEntryLineId { get; set; }
		[MaxLength(10)] public string? MatchKind { get; set; }
		public int? MatchedBy { get; set; }
		public DateTime? MatchedAt { get; set; }

		// Named, not left to convention (EF would look for "BankStatementID").
		[ForeignKey(nameof(BankStatementId))]
		public BankStatement? Statement { get; set; }
	}
}
