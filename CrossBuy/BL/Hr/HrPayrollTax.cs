using CrossBuy.Models.Context.Accounting;

namespace CrossBuy.BL.Hr
{
	/// §8 item 5b: how monthly income tax is withheld. The METHOD is country law, so it is rule-pack data
	/// (HrRules.TaxWithholdingMethod), never a branch in code.
	///   "annualisedMonthly" (default) - each month on its own: this month's taxable income x 12 on the annual brackets, / 12.
	///   "cumulative" - year to date: the annual brackets on the year's taxable income so far, annualised over the CALENDAR
	///                  months elapsed, less what earlier payslips of the year withheld. In December the withholding totals
	///                  exactly the tax on the actual annual income, so a joiner, a leaver's part month and an overtime
	///                  spike all come out right with no year-end adjustment.
	/// A pack without the field keeps "annualisedMonthly", so no company silently changes method.
	public static class HrTaxWithholding
	{
		public const string AnnualisedMonthly = "annualisedMonthly";
		public const string Cumulative = "cumulative";

		public static bool IsKnown(string? method) =>
			string.Equals(method, AnnualisedMonthly, StringComparison.Ordinal) || string.Equals(method, Cumulative, StringComparison.Ordinal);

		public static bool IsCumulative(HrRules? rules) =>
			rules != null && string.Equals(rules.TaxWithholdingMethod, Cumulative, StringComparison.Ordinal);
	}

	/// One month's withholding and how it was reached. Every amount is at the company currency's precision except DueYtd,
	/// which stays unrounded so that rounding never accumulates across the year.
	public sealed record HrTaxResult(
		decimal Tax,             // withheld this month (never negative)
		decimal TaxableMonth,    // this month's taxable income
		bool Cumulative,         // which method produced it
		decimal YtdTaxable,      // cumulative only: taxable income of the year so far, this month included
		decimal PriorWithheld,   // cumulative only: tax withheld by the year's earlier payslips
		decimal DueYtd,          // cumulative only: the tax due on the year so far (unrounded)
		decimal OverWithheld,    // cumulative only: earlier months withheld more than is now due (this month is then 0)
		int Months)              // cumulative only: the calendar month the year is annualised over
	{
		public static HrTaxResult None(decimal taxableMonth) => new(0m, taxableMonth, false, 0m, 0m, 0m, 0m, 0);
	}

	public static class HrPayrollTax
	{
		/// This month's taxable income: what the month actually pays. Overtime is income; a late or absence penalty and
		/// the unpaid part of tiered sick leave are salary NOT paid, so they reduce it; the employee's social insurance
		/// share is excluded when the company's settings say so. Never below zero.
		public static decimal TaxableMonth(decimal gross, decimal overtimePay, decimal latePenalty, decimal absencePenalty,
			decimal sickLeaveCut, decimal siEmployee, bool excludesEmployeeSi)
			=> Math.Max(0m, gross + overtimePay - latePenalty - absencePenalty - sickLeaveCut - (excludesEmployeeSi ? siEmployee : 0m));

		/// The same rule over a payslip already posted, from its stored columns (GrossEarnings = gross + overtime).
		/// LIMIT: the SI exclusion is read under TODAY's company setting, so a setting flipped mid-year re-reads earlier months.
		public static decimal TaxableOfPayslip(CrossBuy.Models.Context.Admin.Payslip s, bool excludesEmployeeSi)
			=> Math.Max(0m, s.GrossEarnings - s.LatePenalty - s.AbsencePenalty - s.SickLeaveDeduction - (excludesEmployeeSi ? s.SiEmployee : 0m));

		/// Whether a payslip of an earlier month still counts toward the year to date. A payslip is only ever written after
		/// its payroll entry posted (PostPayrollAsync, after CreateAndPostAsync succeeds), but that entry can later be
		/// REVERSED, and the payslip stays behind: its tax was then never withheld. So a payslip counts only while its
		/// entry is still Posted. postedEntryIds = the ids of the entries that are Posted right now.
		public static bool StillPosted(CrossBuy.Models.Context.Admin.Payslip s, IReadOnlySet<int> postedEntryIds)
			=> s.JournalEntryId is int id && postedEntryIds.Contains(id);

		/// The earlier months with no posted payroll matter only to an employee whose tax this run worked out cumulatively.
		/// When nobody in the run is taxed that way (no tax-applicable salary policy, e.g. a Kuwait company), there is
		/// nothing for the gap to distort, so none are reported and the payroll run shows no notice.
		public static List<int> GapMonthsToReport(IReadOnlyCollection<int> gapMonths, IEnumerable<bool> linesTaxedCumulatively)
			=> linesTaxedCumulatively.Any(c => c) ? gapMonths.ToList() : new List<int>();

		/// "annualisedMonthly": this month's taxable income x 12, less the annual exemption, on the annual brackets, / 12.
		public static HrTaxResult Annualised(IReadOnlyList<PayrollTaxBracket> brackets, decimal exemptionAnnual, decimal taxableMonth, HrMoney money)
		{
			var annual = taxableMonth * 12m - exemptionAnnual;
			return new(money.R(AccountingPostingService.ProgressiveAnnualTax(annual, brackets) / 12m), taxableMonth, false, 0m, 0m, 0m, 0m, 0);
		}

		/// "cumulative": dueYtd = brackets(max(0, ytdTaxable x 12 / month - exemption)) x month / 12, unrounded; this month
		/// withholds dueYtd less what earlier payslips withheld, rounded once, and never below zero.
		public static HrTaxResult CumulativeMonth(IReadOnlyList<PayrollTaxBracket> brackets, decimal exemptionAnnual, int month,
			decimal taxableMonth, decimal priorTaxable, decimal priorWithheld, HrMoney money)
		{
			if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month), month, "A calendar month is 1 to 12.");
			var ytd = priorTaxable + taxableMonth;
			var annualised = Math.Max(0m, ytd * 12m / month - exemptionAnnual);
			var dueYtd = AccountingPostingService.ProgressiveAnnualTax(annualised, brackets) * month / 12m;
			var owed = money.R(dueYtd - priorWithheld);
			return owed >= 0m
				? new(owed, taxableMonth, true, ytd, priorWithheld, dueYtd, 0m, month)
				: new(0m, taxableMonth, true, ytd, priorWithheld, dueYtd, -owed, month);
		}

		/// No brackets: the salary policy's flat rate on this month's taxable income (a flat rate needs no cumulation).
		public static HrTaxResult Flat(decimal ratePct, decimal taxableMonth, HrMoney money)
			=> new(money.R(taxableMonth * ratePct / 100m), taxableMonth, false, 0m, 0m, 0m, 0m, 0);
	}
}
