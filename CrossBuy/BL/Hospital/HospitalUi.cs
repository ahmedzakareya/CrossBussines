namespace CrossBuy.BL.Hospital
{
	/// Small presentation helpers the hospital views share.
	public static class HospitalUi
	{
		/// Two initials from a name (the English one reads best on the brand tint), for a person with no photo.
		public static string Initials(string? name)
		{
			// The first LETTER of the first two words that have one: "Test — death cert" was "T—" before, and "د. أحمد" was "دأ".
			var p = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => w.Any(char.IsLetter) && !w.EndsWith('.'))
				.Select(w => w.First(char.IsLetter).ToString()).Take(2);
			return string.Concat(p).ToUpperInvariant();
		}

		/// A span of minutes as a person reads it: «45 min», «2 h 10 min», «43 d 15 h». `t` is the view's localizer, so
		/// every screen that shows a wait says it the same way (the approvals card printed «62170 min»).
		/// Batch 2b: one digit system on screen — the house writes Latin digits (0.750, 45.000), so a name typed with
		/// Arabic-Indic digits («باراسيتامول ٥٠٠ ملغ») is shown with Latin ones. The stored text is not changed.
		public static string LatinDigits(string? s)
		{
			if (string.IsNullOrEmpty(s)) return s ?? "";
			var c = s.ToCharArray();
			for (int i = 0; i < c.Length; i++)
				if (c[i] >= '\u0660' && c[i] <= '\u0669') c[i] = (char)('0' + (c[i] - '\u0660'));
				else if (c[i] >= '\u06F0' && c[i] <= '\u06F9') c[i] = (char)('0' + (c[i] - '\u06F0'));
			return new string(c);
		}

		/// Batch 2b: which form of a counted noun Arabic needs — 1 «بند واحد», 2 «بندان», 3–10 «بنود», 11+ «بندًا»
		/// (0 reads with the plural). The view's localizer holds one key per form.
		public static string CountForm(int n) { int m = n % 100; return n == 1 ? "one" : n == 2 ? "two" : m >= 3 && m <= 10 ? "few" : n == 0 ? "few" : "many"; }

		/// sg80: a name as the screen shows it, in the UI language and with Latin digits («جناح ١» reads «جناح 1»); the stored text is not changed.
		/// Views call this, not DisplayName.Of, for text a person reads; a value a script or a form sends back keeps DisplayName.Of.
		public static string Name(string? arabic, string? english) => LatinDigits(DisplayName.Of(arabic, english));

		/// sg86: which written form a counted noun takes, by the Fusha rule on the last two digits: 1 «one» (the noun alone, «بند واحد»),
		/// 2 «two» (the dual, «بندان»), 3–10 «few» (the plural, «5 بنود»), 11–99 «many» (the singular accusative, «11 بندًا»), and from
		/// 100 a last two digits of 00, 01 or 02 «hundred» (the singular genitive with the number written, «100 بند», «101 بند»), since
		/// the one and two forms drop the number and cannot carry 101 or 102. 0 reads with the plural, as CountForm has it. CountForm
		/// itself is unchanged, so the minute phrases of sg81 read as before.
		public static string CountFormFull(long n)
		{
			long a = Math.Abs(n), m = a % 100;
			if (a >= 100 && m <= 2) return "hundred";
			return a == 1 ? "one" : a == 2 ? "two" : m >= 3 && m <= 10 ? "few" : a == 0 ? "few" : "many";
		}

		/// sg86: a sentence that counts something, its noun agreeing with the number: the key «cnt:<id>:<form>» is read for the form
		/// CountFormFull(n) gives, then formatted with args (n alone when none are given). A form missing from the resx reads the «many»
		/// one. Digits read Latin.
		public static string Count(Func<string, string> t, string id, long n, params object?[] args)
		{
			string Get(string form) { var k = "cnt:" + id + ":" + form; var v = t(k); return string.IsNullOrEmpty(v) || v == k ? "" : v; }
			var s = Get(CountFormFull(n)); if (s.Length == 0) s = Get("many");
			return LatinDigits(string.Format(System.Globalization.CultureInfo.InvariantCulture, s, args.Length == 0 ? new object?[] { n } : args));
		}

		/// sg86: the same five forms for a page script, read by cbCountForm in js/hospital/hospital-ui.js.
		public static IReadOnlyDictionary<string, string> CountForms(Func<string, string> t, string id) =>
			new[] { "one", "two", "few", "many", "hundred" }.ToDictionary(f => f, f => t("cnt:" + id + ":" + f));

		/// sg87: the form of a counted noun for a family of keys «<family>:one|two|few|many[:hundred]». It is CountForm, except that
		/// 100, 101, 102, 200, 1000 (CountFormFull's «hundred») take «<family>:hundred» when the family has one: «100 بند», not
		/// «100 بندًا». A family without a hundred entry (the minutes, the ages: «100 دقيقة» is already right) reads as before.
		public static string FamilyForm(Func<string, string> t, string family, long n)
		{
			if (CountFormFull(n) == "hundred") { var k = family + ":hundred"; var v = t(k); if (!string.IsNullOrEmpty(v) && v != k) return "hundred"; }
			return CountForm((int)Math.Min(n, int.MaxValue));
		}

		/// sg81: a count of minutes in words, «دقيقة واحدة», «دقيقتان», «5 دقائق», «27 دقيقة»; «1 minute», «5 minutes». A sentence that
		/// names a span of minutes takes this phrase as its {0}, so the noun agrees with the number (it read «(بالدقائق): 5»).
		/// Zero takes the many form, as Duration does.
		public static string Minutes(int n, Func<string, string> t) => string.Format(t("mins:" + (n == 0 ? "many" : CountForm(n))), n);

		/// sg81: the same words for a page script, read by cbCountForm in js/hospital/hospital-ui.js.
		public static IReadOnlyDictionary<string, string> MinuteForms(Func<string, string> t) => new Dictionary<string, string>
		{
			["zero"] = t("mins:many"), ["one"] = t("mins:one"), ["two"] = t("mins:two"), ["few"] = t("mins:few"), ["many"] = t("mins:many")
		};

		/// sg79 (F15): under an hour the minutes are counted as Arabic counts them («دقيقة واحدة», «دقيقتان», «27 دقيقة»), not a label form.
		/// sg80 (F19): zero takes the «many» form, «0 دقيقة»; CountForm itself still sends 0 to «few» for its other callers.
		public static string Duration(int m, Func<string, string> t) => m < 60 ? string.Format(t("min:" + (m == 0 ? "many" : CountForm(m))), m)
			: m >= 1440 ? (m / 60 % 24 == 0 ? string.Format(t("{0} d"), m / 1440) : string.Format(t("{0} d {1} h"), m / 1440, m / 60 % 24))
			: m % 60 == 0 ? string.Format(t("{0} h"), m / 60) : string.Format(t("{0} h {1} min"), m / 60, m % 60);

		/// sg85: a dose as the screen shows it. Each «number + unit» whose unit is a strength unit (HospitalStrengthUnit.All) is written
		/// with the unit in the screen's language through the su:* keys: «500 mg» reads «500 مجم», «1000mL» reads «1000 مل», «250-500 mg»
		/// keeps its range. A compound unit with no key (mL/h, mg/kg, mcg/kg/min, mg/m2) and any other word («units», «PRN», «x2») stay
		/// exactly as typed: a unit is taken only whole, never as the first part of a longer one. Digits become Latin. Display only:
		/// the stored dose, the order forms and the posted values keep the text as typed.
		public static string DoseText(string? dose, Func<string, string> t)
		{
			var s = LatinDigits(dose);
			if (string.IsNullOrWhiteSpace(s)) return s;
			return DoseRx.Replace(s, m =>
			{
				string unit = m.Groups["u"].Value, key = unit == "ml" ? "mL" : unit;
				string loc = t("su:" + key);
				if (string.IsNullOrEmpty(loc) || loc == "su:" + key || loc == unit) return m.Value;
				return m.Groups["n"].Value + " " + loc;
			});
		}

		/// sg85: a medicine order's name and its dose in one line («Paracetamol 500 mg»). The name of a stocked item often holds the
		/// strength already, so the dose is left out ONLY when every «number + unit» of the dose is also in the name, compared on the
		/// unit's key (so «1 جم» in the name equals «1 g» in the dose, while «500 mcg» never equals «500 mg»), and nothing but white
		/// space is left of the dose once they are taken away. «500 mg x2», «500 mg PRN», «2 × 500 mg» are shown in full.
		public static string DrugDose(string? drug, string? dose, Func<string, string> t)
		{
			string name = LatinDigits(drug), d = LatinDigits(dose);
			if (string.IsNullOrWhiteSpace(d)) return name;
			var inName = new HashSet<string>(Pairs(name, t).Select(x => x.Pair));
			var rest = d;
			foreach (var x in Pairs(d, t).OrderByDescending(x => x.Index))
			{
				if (!inName.Contains(x.Pair)) return Join(name, DoseText(d, t));
				rest = rest.Remove(x.Index, x.Length);
			}
			return string.IsNullOrWhiteSpace(rest) ? name : Join(name, DoseText(d, t));
		}

		static string Join(string name, string dose) => string.IsNullOrWhiteSpace(name) ? dose : name + " " + dose;

		// a number: 1,000 / 1000 / 0.5 / .5, optionally a range «250-500»; not the tail of a longer number or word
		const string NumPat = @"(?<![\p{L}\d.,/])(?<n>(?:\d{1,3}(?:,\d{3})+|\d+(?:\.\d+)?|\.\d+)(?:\s*[-–]\s*(?:\d{1,3}(?:,\d{3})+|\d+(?:\.\d+)?|\.\d+))?)\s*";
		// a unit is whole: no letter, digit or «/» may follow it (so «mL/h» and «mg/kg» never match as mL or mg)
		const string UnitEnd = @"(?![\p{L}\d/])";
		static readonly System.Text.RegularExpressions.Regex DoseRx = new(NumPat + "(?<u>" + string.Join("|",
			CrossBuy.Models.Context.Hospital.HospitalStrengthUnit.All.Append("ml").OrderByDescending(u => u.Length).Select(System.Text.RegularExpressions.Regex.Escape)) + ")" + UnitEnd);
		static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (System.Text.RegularExpressions.Regex Rx, Dictionary<string, string> Key)> LocalRx = new();

		/// Every «number + unit» of a text, as «number|unit key», with where it stands: the English unit names, and the screen
		/// language's names of the same units (the su:* values).
		static IEnumerable<(string Pair, int Index, int Length)> Pairs(string text, Func<string, string> t)
		{
			var hits = new List<(string, int, int)>();
			foreach (System.Text.RegularExpressions.Match m in DoseRx.Matches(text))
				hits.Add((Num(m.Groups["n"].Value) + "|" + (m.Groups["u"].Value == "ml" ? "mL" : m.Groups["u"].Value), m.Index, m.Length));
			var locs = CrossBuy.Models.Context.Hospital.HospitalStrengthUnit.All.Select(u => (u, loc: t("su:" + u)))
				.Where(x => !string.IsNullOrEmpty(x.loc) && x.loc != "su:" + x.u && x.loc != x.u).ToList();
			if (locs.Count > 0)
			{
				var lr = LocalRx.GetOrAdd(string.Join("\u0001", locs.Select(x => x.loc)), _ => (new System.Text.RegularExpressions.Regex(NumPat + "(?<u>" +
					string.Join("|", locs.Select(x => x.loc).OrderByDescending(l => l.Length).Select(System.Text.RegularExpressions.Regex.Escape)) + ")" + UnitEnd),
					locs.GroupBy(x => x.loc).ToDictionary(g => g.Key, g => g.First().u)));
				foreach (System.Text.RegularExpressions.Match m in lr.Rx.Matches(text))
					if (!hits.Any(h => m.Index < h.Item2 + h.Item3 && h.Item2 < m.Index + m.Length))
						hits.Add((Num(m.Groups["n"].Value) + "|" + lr.Key[m.Groups["u"].Value], m.Index, m.Length));
			}
			return hits;
		}

		/// a number in one spelling: no thousands commas, no trailing zeros, «.5» as «0.5»; a range as «a-b»
		static string Num(string n) => string.Join("-", System.Text.RegularExpressions.Regex.Split(n, @"\s*[-–]\s*").Select(p =>
			decimal.TryParse(p.Replace(",", ""), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var v)
				? v.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture) : p));

		/// The cashier desk as the reader's language names it. The shift stores the name as typed, and the open form
		/// prefills the DEFAULT desk in the opener's language, so an English screen showed "خزينة العيادات". The default
		/// in any of its three spellings is shown translated; a desk somebody named is shown as written.
		public static readonly string[] DefaultDeskNames = { "Clinics desk", "خزينة العيادات", "Caisse des consultations" };
		public static string DeskName(string? desk, string localizedDefault)
			=> string.IsNullOrWhiteSpace(desk) || DefaultDeskNames.Contains(desk.Trim()) ? localizedDefault : desk;

		/// A queue number as the patient's ticket reads it, "A-004" — the one spelling the desk, the clinics board, the
		/// kiosk and the waiting-room display share (it used to be formatted inline in each view, and the display showed a bare "4").
		public static string Ticket(int? n) => n is int v ? "A-" + v.ToString("000", System.Globalization.CultureInfo.InvariantCulture) : "—";

		/// A wall-clock minute of the day as "09:30".
		public static string Clock(int minute) => $"{minute / 60:00}:{minute % 60:00}";

		/// A lab value at its analyte's decimals, invariant (results are read left to right in both languages).
		public static string LabNum(decimal? v, int dec) => v?.ToString("F" + dec, System.Globalization.CultureInfo.InvariantCulture) ?? "";

		/// A person's round photo, or their initials on the brand tint when there is none (the owner's standing rule:
		/// a named person is shown with their face).
		public static Microsoft.AspNetCore.Html.IHtmlContent Avatar(string? photo, string? name, int size = 30)
		{
			var enc = System.Text.Encodings.Web.HtmlEncoder.Default;
			string inner = string.IsNullOrWhiteSpace(photo)
				? "<span class=\"symbol-label bg-light-primary text-primary fw-bold fs-8\">" + enc.Encode(Initials(name)) + "</span>"
				: "<img src=\"" + enc.Encode(photo) + "\" alt=\"\" style=\"object-fit:cover\" />";
			return new Microsoft.AspNetCore.Html.HtmlString("<span class=\"symbol symbol-" + size + "px symbol-circle flex-shrink-0\">" + inner + "</span>");
		}

		/// A reference range as "4.0 – 11.0", "≥ 40" or "≤ 200"; "—" when neither limit is set.
		public static string LabRange(decimal? lo, decimal? hi, int dec) =>
			lo != null && hi != null ? LabNum(lo, dec) + " – " + LabNum(hi, dec) : lo != null ? "≥ " + LabNum(lo, dec) : hi != null ? "≤ " + LabNum(hi, dec) : "—";
	}
}
