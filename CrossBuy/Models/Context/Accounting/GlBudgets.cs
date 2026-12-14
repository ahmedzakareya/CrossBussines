using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 7): GL budgets.
	// Schema: deploy/sql/accounting_phase1_gl_budgets.sql (no EF migrations). A budget is a PLAN, never a ledger:
	// nothing here posts, and the actuals it is compared with are read from JournalEntryLines.

	/// موازنة — one version of a fiscal year's budget. A year may have many versions; one APPROVED version is the
	/// active one the reports and the over-budget notice use. An approved version is read-only: a change is made in a
	/// new version (copied from it), so what was approved stays on record.
	public class GlBudget
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int FiscalYearId { get; set; }
		[MaxLength(200)] public string Name { get; set; } = "";
		[MaxLength(200)] public string? NameEn { get; set; }
		public int Version { get; set; }                         // 1, 2, 3 ... per fiscal year
		[MaxLength(20)] public string Status { get; set; } = GlBudgetStatuses.Draft;
		/// The approved version in force for its year (at most one per year).
		public bool IsActive { get; set; }
		/// Show a notice on a posted entry that takes an expense account over its budget to date.
		public bool WarnOnPosting { get; set; } = true;
		public int? CopiedFromId { get; set; }
		public int? ApprovedBy { get; set; }
		public DateTime? ApprovedAt { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public DateTime? DeletedAt { get; set; }

		public ICollection<GlBudgetLine> Lines { get; set; } = new List<GlBudgetLine>();
	}

	/// One account (optionally one cost centre of it) across the twelve months of the fiscal year.
	/// Amounts are the expected MOVEMENT on the account's own normal side: an expense budget is a positive
	/// debit amount, a revenue budget a positive credit amount.
	/// CostCenterId null = the account as a whole; an account is budgeted EITHER as a whole OR by cost centre.
	public class GlBudgetLine
	{
		public int ID { get; set; }
		public int GlBudgetId { get; set; }
		public int AccountId { get; set; }
		public int? CostCenterId { get; set; }
		public decimal M01 { get; set; }
		public decimal M02 { get; set; }
		public decimal M03 { get; set; }
		public decimal M04 { get; set; }
		public decimal M05 { get; set; }
		public decimal M06 { get; set; }
		public decimal M07 { get; set; }
		public decimal M08 { get; set; }
		public decimal M09 { get; set; }
		public decimal M10 { get; set; }
		public decimal M11 { get; set; }
		public decimal M12 { get; set; }

		public decimal[] Months() => new[] { M01, M02, M03, M04, M05, M06, M07, M08, M09, M10, M11, M12 };
		public void SetMonths(IReadOnlyList<decimal> m)
		{
			if (m.Count != 12) throw new ArgumentException("twelve months", nameof(m));
			M01 = m[0]; M02 = m[1]; M03 = m[2]; M04 = m[3]; M05 = m[4]; M06 = m[5];
			M07 = m[6]; M08 = m[7]; M09 = m[8]; M10 = m[9]; M11 = m[10]; M12 = m[11];
		}
		public decimal Total => M01 + M02 + M03 + M04 + M05 + M06 + M07 + M08 + M09 + M10 + M11 + M12;
	}

	public static class GlBudgetStatuses
	{
		public const string Draft = "Draft";
		public const string Approved = "Approved";
	}
}
