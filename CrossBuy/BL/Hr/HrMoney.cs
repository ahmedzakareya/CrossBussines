namespace CrossBuy.BL.Hr
{
	/// HR money at the company currency's own precision (KWD 3, EGP 2), never a baked-in 2 or 3 (§8 PHASE 0 item 1).
	/// Resolved once per run through ICurrencyRounding, the single source of currency precision, then applied
	/// synchronously to every figure, so the payroll entry, payslips, provisions and settlement agree to the last fils.
	/// It has no default: a caller that does not know the currency cannot round, and CurrencyRounding refuses loudly
	/// when a company has no functional currency.
	public readonly record struct HrMoney(int Decimals)
	{
		public decimal R(decimal v) => Math.Round(v, Decimals, MidpointRounding.AwayFromZero);
		/// Toward zero at the currency's precision: a deduction never rounds up past what is owed or available.
		public decimal Down(decimal v) => Math.Round(v, Decimals, MidpointRounding.ToZero);
		public static async Task<HrMoney> ForCompanyAsync(ICurrencyRounding rounding, int companyId) =>
			new(await rounding.DecimalsAsync(companyId, null));
		/// No rounding at all (28 is decimal's full scale, so R is the identity). ONLY for a reporting data source: those
		/// emit raw decimals and the Viewer rounds to the currency (HyperDatasets.cs rule), and a reporting source must not
		/// inject a module service such as ICurrencyRounding, or the reporting pack cannot be built on its own.
		public static HrMoney Raw => new(28);
	}
}
