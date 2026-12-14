using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (item 2): the Kuwaiti levies on company profit -- Zakat (Law 46/2006), the National Labour
	// Support Tax (Law 19/2000) and the KFAS contribution. Schema: deploy/sql/accounting_phase1_kw_levies.sql (SQL-87).
	// Every rate, base switch, account and due date is a ROW the accountant edits; nothing in code fixes a rate. The
	// defaults come from published sources (C:\CrossBuy\ACCOUNTING-KW-LEVIES-RESEARCH.md) and no accountant has
	// reviewed them, which the settings screen says until a reviewer's name is recorded.

	public static class KwLevyCodes
	{
		public const string Zakat = "Zakat";
		public const string Nlst = "Nlst";
		public const string Kfas = "Kfas";
		public static readonly IReadOnlyList<string> All = new[] { Zakat, Nlst, Kfas };
	}

	public static class KwLevyStatuses
	{
		public const string Posted = "Posted";
		public const string Draft = "Draft";
		public const string Reversed = "Reversed";
	}

	/// One row per company: who reviewed the rules, and the board-remuneration account (excluded from the profit
	/// figure, because every base is measured before the board's remuneration).
	public class KwLevySetting
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int? BoardRemunerationAccountId { get; set; }
		public string? ReviewedByName { get; set; }
		public DateTime? ReviewedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
	}

	/// One row per company and levy: whether it applies, its rate, its accounts and how its base and due date are found.
	public class KwLevyRule
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string LevyCode { get; set; } = "";
		public bool IsApplicable { get; set; }
		[Column(TypeName = "decimal(9,4)")] public decimal RatePct { get; set; }
		public int? ExpenseAccountId { get; set; }
		public int? PayableAccountId { get; set; }
		public bool DeductStatutoryReserve { get; set; }
		[Column(TypeName = "decimal(9,4)")] public decimal StatutoryReservePct { get; set; } = 10m;
		public bool OffsetLossesBroughtForward { get; set; }
		public int DueMonths { get; set; } = 4;
		public int DueDay { get; set; } = 15;
		public string? Sources { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
	}

	/// One computed levy for one fiscal year. The figures are frozen as computed; a correction reverses the row
	/// (and its journal) and computes again. Inputs keeps the typed deductions as JSON so the working can be re-read.
	public class KwLevyComputation
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public string LevyCode { get; set; } = "";
		public int FiscalYearId { get; set; }
		public decimal ProfitBeforeLevies { get; set; }
		public decimal Deductions { get; set; }
		public decimal Base { get; set; }
		[Column(TypeName = "decimal(9,4)")] public decimal RatePct { get; set; }
		public decimal Credits { get; set; }
		public decimal Amount { get; set; }
		public string Inputs { get; set; } = "{}";
		[Column(TypeName = "date")] public DateTime DueDate { get; set; }
		public string Status { get; set; } = KwLevyStatuses.Posted;
		public int? JournalEntryId { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? ReversedBy { get; set; }
		public DateTime? ReversedAt { get; set; }
	}
}
