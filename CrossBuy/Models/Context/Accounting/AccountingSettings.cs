namespace CrossBuy.Models.Context.Accounting
{
	// per-company accounting governance settings
	public class AccountingSettings
	{
		[System.ComponentModel.DataAnnotations.Key]
		public int CompanyID { get; set; }
		public decimal ApprovalThreshold { get; set; }   // journals/payments ≥ this need ChiefAccountant approval (0 = off)
		public DateTime? CreatedAt { get; set; }
		// HM-D23: exchange-rate staleness policy (company level). 0 = no limit (default). Behavior when a looked-up rate is older
		// than MaxAgeDays vs the DOCUMENT date: "Warn" (proceed + on-screen notice + counted) or "Reject" (block the sale).
		public int RateMaxAgeDays { get; set; }
		public string RateStaleBehavior { get; set; } = "Warn";

		// Policy choices (owner 2026-12-18: a policy is a company setting, not a fixed answer). Each defaults to the
		// behaviour the product had before the setting existed; changing one never rewrites a posted document.
		// deploy/sql/accounting_policy_settings.sql (CHECK-constrained to the values below).

		// GAPS §13 0.2: the cost a purchase return leaves stock at. Average = the moving average (default);
		// Invoice = the cost the original invoice received the goods at.
		public string PurchaseReturnCostBasis { get; set; } = ReturnCostAverage;
		public const string ReturnCostAverage = "Average", ReturnCostInvoice = "Invoice";

		// GAPS §14 0.3b: the unit cost of a work order's partial receipts. DayEstimate = each receipt at that day's
		// estimate (default); FirstReceipt = every later receipt reuses the cost its first receipt was booked at.
		public string WoPartialReceiptCost { get; set; } = WoCostDayEstimate;
		public const string WoCostDayEstimate = "DayEstimate", WoCostFirstReceipt = "FirstReceipt";

		// GAPS section 8 P0-3 (deploy/sql/hr_payroll_policy_settings.sql). How the payroll entry debits salaries and employer
		// insurance: Grouped by cost center and branch (default, today) or one line PerEmployee.
		public string PayrollPostingDetail { get; set; } = PayrollGrouped;
		public const string PayrollGrouped = "Grouped", PayrollPerEmployee = "PerEmployee";

		// Whether a month whose payroll run was reversed may be run and posted again: Allowed (default) or Blocked.
		public string PayrollRerunAfterReversal { get; set; } = PayrollRerunAllowed;

		// GAPS §19 0.1 (deploy/sql/sales_rep_phase0.sql). Who may collect from a customer on the phone: Pay = only a holder
		// of the accounting "pay" right (default, today); OwnRoute = also the rep whose ACTIVE route visits that customer,
		// into a cash box in that rep's own custody only, without "pay" (which also opens supplier payments and payroll).
		public string RepCollectionRight { get; set; } = RepCollectPay;
		public const string RepCollectPay = "Pay", RepCollectOwnRoute = "OwnRoute";
		public const string PayrollRerunAllowed = "Allowed", PayrollRerunBlocked = "Blocked";
	}
}
