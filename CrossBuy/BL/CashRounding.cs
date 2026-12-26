namespace CrossBuy.BL
{
	// ==========================================================================================
	// sg99 - cash is taken in the coins a drawer holds.
	//
	// A bill computed to the fils (KWD 1.686) cannot be paid in coins when the smallest coin is 0.005: the cashier takes
	// 1.685 or 1.690, and the drawer is then counted short or over at the end of the shift. Each currency names its
	// smallest coin (Currencies.CashStep, NULL = no rounding); cash that settles what is due is rounded to it, and the
	// difference is posted as rounding by the module that takes the cash. Card and transfer stay exact.
	//
	// This is a COMMERCIAL rounding, like the retail price step: it never goes through ICurrencyRounding, and it reuses
	// PricingService.PriceRound (away from zero) rather than a second formula.
	// ==========================================================================================
	public static class CashRounding
	{
		/// The notes and coins a till is counted in, per currency (largest first). Unknown currencies get a generic set.
		/// The one list: the hospital's shift count reads it, and a currency's CashStep must be one of its coins.
		public static IReadOnlyList<decimal> Coins(string? currencyCode) => (currencyCode ?? "").ToUpperInvariant() switch
		{
			"KWD" => new[] { 20m, 10m, 5m, 1m, 0.5m, 0.25m, 0.1m, 0.05m, 0.02m, 0.01m, 0.005m },
			"SAR" or "AED" => new[] { 500m, 200m, 100m, 50m, 20m, 10m, 5m, 1m, 0.5m, 0.25m },
			"EGP" => new[] { 200m, 100m, 50m, 20m, 10m, 5m, 1m, 0.5m, 0.25m },
			"JOD" => new[] { 50m, 20m, 10m, 5m, 1m, 0.5m, 0.25m, 0.1m, 0.05m },
			_ => new[] { 100m, 50m, 20m, 10m, 5m, 1m, 0.5m, 0.25m, 0.1m },
		};

		/// What is due, rounded to the coin (away from zero, as every house rounding).
		public static decimal ToCoin(decimal due, decimal step) => PricingService.PriceRound(due, step);

		/// True when the amount is a whole number of coins.
		public static bool OnStep(decimal amount, decimal step) => step <= 0m || amount % step == 0m;

		/// Why a currency's smallest coin cannot be saved, or null. Empty is allowed (no rounding). The step must be one of
		/// the coins the till is counted in, and no finer than the currency's decimals.
		public static (string Key, object[] Args)? StepRefusal(decimal? step, string? currencyCode, int decimals)
		{
			if (step == null) return null;
			if (step <= 0m) return ("The smallest coin is above zero", Array.Empty<object>());
			decimal unit = 1m; for (int i = 0; i < decimals; i++) unit /= 10m;
			if (step.Value % unit != 0m) return ("The smallest coin is a whole number of the currency's units ({0})", new object[] { unit.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) });
			var coins = Coins(currencyCode);
			if (!coins.Contains(step.Value))
				return ("The smallest coin is one of the coins the till is counted in: {0}", new object[] { string.Join(", ", coins.Reverse().Select(c => c.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture))) });
			return null;
		}

		/// What a cash payment of <paramref name="amount"/> against <paramref name="due"/> settles, with step <paramref name="step"/>:
		/// the rounding (due - amount) when the amount is the due rounded to the coin, else 0 for an amount that is a whole
		/// number of coins, else a refusal. Rounding is positive when the patient pays less than due (rounded down), negative
		/// when more (rounded up). Amounts in a refusal are written in the currency's <paramref name="decimals"/> (1.280, as the
		/// bill screen shows it, never 1.28); the coin keeps its own form (0.005, 0.25).
		public static (decimal Rounding, string? Key, object[]? Args) ForCash(decimal due, decimal amount, decimal step, int decimals = 3)
		{
			string Amt(decimal v) => v.ToString("F" + Math.Clamp(decimals, 0, 6), System.Globalization.CultureInfo.InvariantCulture);
			decimal toCoin = ToCoin(due, step);
			if (toCoin <= 0m) return (0m, "What is due ({0}) is less than half the smallest coin; take it by card or transfer", new object[] { Amt(due) });
			if (amount == toCoin) return (due - amount, null, null);
			if (!OnStep(amount, step)) return (0m, "Cash is taken in whole coins of {0}; to settle the bill take {1}", new object[] { Fmt(step), Amt(toCoin) });
			if (amount > due) return (0m, "The amount is more than the patient owes ({0})", new object[] { Amt(due) });
			return (0m, null, null);
		}

		static string Fmt(decimal v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
	}
}
