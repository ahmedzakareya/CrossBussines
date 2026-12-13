namespace CrossBuy.Models.Context.Accounting
{
	// Phase-9 Year-end closing record (one per closed fiscal year).
	public class YearEndClosing
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int FiscalYearId { get; set; }
		public DateTime CloseDate { get; set; }
		public decimal TotalRevenue { get; set; }
		public decimal TotalExpense { get; set; }
		public decimal NetResult { get; set; }   // Revenue - Expense (>0 profit)
		public int RetainedEarningsAccountId { get; set; }
		public int? JournalEntryId { get; set; }
		public string Status { get; set; } = "Closed";   // Closed / Reopened
		public DateTime? CreatedAt { get; set; }
		// Who closed the year, and who reopened it, when and why (deploy/sql/accounting_phase0_controls.sql).
		// The period audit rows record each month's transition; these record the YEAR's own decision.
		public int? ClosedBy { get; set; }
		public int? ReopenedBy { get; set; }
		public DateTime? ReopenedAt { get; set; }
		public string? ReopenReason { get; set; }   // nvarchar(500), the same width as FiscalPeriods.ReopenReason
	}
}
