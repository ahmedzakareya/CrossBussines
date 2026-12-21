using System.Globalization;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-122 — the cash limit (owner 2026-12-20: «سقف النقد علي حسب الدولة ... لازم اعداد»). A country may
	// forbid a health facility to take more than a set amount in cash (Kuwait: 10 KWD, Ministerial Decision 110/2026,
	// in force since 13 July 2026; the penalty is closure). The limit is a billing setting of the company, in the
	// facility's currency, because each company works in its own country:
	//   · empty (the default): no limit, as before;
	//   · a bill takes cash up to the limit in all (the cash already taken on it counts: splitting a payment does not
	//     get round it); a deposit takes cash up to the limit a patient in one ward day;
	//   · the rest is taken by card, transfer or wallet. Refunds pay money out and are not limited.
	// The settings screen names the legal limit of the company's country when it is known; it never sets it alone.
	// ==========================================================================================
	public static class HospitalCashLimitRules
	{
		public const decimal Max = 1_000_000_000m;
		public const string OnBill = "Cash on one bill is limited to {0}: {1} more can be taken in cash, the rest by card or transfer";
		public const string OnDeposit = "Cash deposits are limited to {0} a patient a day: {1} more can be taken in cash today, the rest by card or transfer";

		/// A country's known legal limit, by its name in the country list (null: none known).
		public static (decimal Amount, string Source)? Known(string? countryName) => (countryName ?? "").Trim().ToLowerInvariant() switch
		{
			"kuwait" => (10m, "Ministerial Decision 110/2026 (in force since 13 July 2026)"),
			_ => null,
		};

		public static string? LimitRefusal(decimal? limit) => limit is < 0 or > Max ? "The cash limit is zero or more" : null;

		private static string N(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);

		/// Why this cash cannot be taken, with its values (the limit, what can still be taken in cash), or null.
		public static (string Key, object[] Args)? Refusal(decimal? limit, decimal cashAlready, decimal cashNow, bool deposit)
		{
			if (limit is not decimal l || cashNow <= 0) return null;
			if (cashAlready + cashNow <= l) return null;
			return (deposit ? OnDeposit : OnBill, new object[] { N(l), N(Math.Max(0, l - cashAlready)) });
		}
	}
}
