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

		/// For a test or a caller that already knows the number.
		public void Use(int decimals) { Decimals = Math.Clamp(decimals, 0, 6); _loaded = true; }
	}
}
