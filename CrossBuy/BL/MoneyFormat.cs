using CrossBuy.BL.Platform;

namespace CrossBuy.BL
{
	// =================================================================================================
	// HOW MANY DECIMALS A SCREEN SHOWS, ONCE PER REQUEST.
	//
	// The accounting screens printed every amount with ToString("N2"), so a Kuwaiti company saw 12.35 for
	// a ledger that holds 12.345 — the fils were stored, posted and balanced, then cut off on screen and in
	// every export of what the screen shows. The services already round at the company's FUNCTIONAL
	// currency decimals (ICurrencyRounding); this is the same number, for the views.
	//
	// Loaded once per request by Views/Accounting/_ViewStart.cshtml and injected into every view under
	// that folder as `Fmt` (Views/Accounting/_ViewImports.cshtml). Unresolved company: 2, the platform default.
	// =================================================================================================
	public sealed class MoneyFormat
	{
		private readonly IRequestCompanyResolver _company;
		private readonly ICurrencyRounding _rounding;
		private bool _loaded;

		public MoneyFormat(IRequestCompanyResolver company, ICurrencyRounding rounding) { _company = company; _rounding = rounding; }

		public int Decimals { get; private set; } = 2;

		/// "N3" for KWD: thousands separators and the functional decimals.
		public string N => "N" + Decimals;
		/// "F3" for KWD: no separators (input values, data attributes, exports).
		public string F => "F" + Decimals;
		/// "#,##0.000" for KWD, for places that build a custom pattern.
		public string Pattern => Decimals == 0 ? "#,##0" : "#,##0." + new string('0', Decimals);
		/// "0.001" for KWD: the step of an amount input, so a browser accepts fils (step 0.01 refused 0.005).
		public string Step => Decimals == 0 ? "1" : "0." + new string('0', Decimals - 1) + "1";

		public async Task LoadAsync()
		{
			if (_loaded) return;
			_loaded = true;
			var scope = await _company.ResolveAsync();
			if (scope.Ok) Decimals = await _rounding.DecimalsAsync(scope.CompanyId, null);
		}

		/// An amount for display: the company's decimals, and a minus that stays IN FRONT on an Arabic page.
		public string Money(decimal v) => Signed(v, N, Decimals);

		/// The Arabic cultures write a negative as U+061C ARABIC LETTER MARK + "-". That mark is a strong
		/// right-to-left character, so the browser draws the sign AFTER the digits («18,742.179-»), and no dir="ltr"
		/// around it helps, because the mark is inside the text. This formats the magnitude, then puts a plain "-"
		/// in front and wraps the whole in a left-to-right isolate (U+2066 … U+2069), so the number reads
		/// «-18,742.179» in Arabic and English alike. Rounds first, so a -0.0004 shows as 0.000, not -0.000.
		public static string Signed(decimal v, string format, int? decimals = null, string suffix = "")
		{
			var r = decimals is int d ? Math.Round(v, d, MidpointRounding.AwayFromZero) : v;
			var s = Math.Abs(r).ToString(format) + suffix;
			return r < 0 ? "\u2066-" + s + "\u2069" : s;
		}

		/// For a test or a caller that already knows the number.
		public void Use(int decimals) { Decimals = Math.Clamp(decimals, 0, 6); _loaded = true; }
	}
}
