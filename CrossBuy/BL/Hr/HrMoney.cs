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
	}
}
