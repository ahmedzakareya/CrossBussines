using System.Text;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// AN AMOUNT IN WORDS («التفقيط») — what an Arabic invoice, receipt and cheque print under the figure:
	//   «فقط اثنان وأربعون ألفًا ومئتان وسبعة وثلاثون جنيهًا مصريًا وخمسون قرشًا لا غير»
	//
	// THE GRAMMAR IS THE POINT, not a nicety: the counted noun takes a different form by count (1 جنيه، 2 جنيهان،
	// 3–10 جنيهات، 11–99 جنيهًا، 100 جنيه), and 3–10 and 11–19 change gender AGAINST the noun (ثلاثة دنانير but
	// ثلاث هللات). A tafqit that ignores either prints a sentence an accountant crosses out.
	//
	// The currency is a CODE (EGP, KWD…), validated against the table below; the fraction scale follows the
	// currency (KWD/BHD/OMR have 1000 subunits). An unknown or empty code prints the number words alone.
	// ============================================================================================
	public static class ReportAmountWords
	{
		private sealed record Noun(string One, string Two, string Few, string Many, bool Feminine);
		private sealed record Cur(Noun Unit, Noun Sub, int Scale, string EnUnit, string EnUnits, string EnSub, string EnSubs);

		private static readonly Dictionary<string, Cur> Table = new(StringComparer.OrdinalIgnoreCase)
		{
			["EGP"] = new(new("جنيه مصري", "جنيهان مصريان", "جنيهات مصرية", "جنيهًا مصريًا", false), new("قرش", "قرشان", "قروش", "قرشًا", false), 100, "Egyptian pound", "Egyptian pounds", "piastre", "piastres"),
			["KWD"] = new(new("دينار كويتي", "ديناران كويتيان", "دنانير كويتية", "دينارًا كويتيًا", false), new("فلس", "فلسان", "فلوس", "فلسًا", false), 1000, "Kuwaiti dinar", "Kuwaiti dinars", "fils", "fils"),
			["SAR"] = new(new("ريال سعودي", "ريالان سعوديان", "ريالات سعودية", "ريالًا سعوديًا", false), new("هللة", "هللتان", "هللات", "هللة", true), 100, "Saudi riyal", "Saudi riyals", "halala", "halalas"),
			["AED"] = new(new("درهم إماراتي", "درهمان إماراتيان", "دراهم إماراتية", "درهمًا إماراتيًا", false), new("فلس", "فلسان", "فلوس", "فلسًا", false), 100, "UAE dirham", "UAE dirhams", "fils", "fils"),
			["QAR"] = new(new("ريال قطري", "ريالان قطريان", "ريالات قطرية", "ريالًا قطريًا", false), new("درهم", "درهمان", "دراهم", "درهمًا", false), 100, "Qatari riyal", "Qatari riyals", "dirham", "dirhams"),
			["BHD"] = new(new("دينار بحريني", "ديناران بحرينيان", "دنانير بحرينية", "دينارًا بحرينيًا", false), new("فلس", "فلسان", "فلوس", "فلسًا", false), 1000, "Bahraini dinar", "Bahraini dinars", "fils", "fils"),
			["OMR"] = new(new("ريال عماني", "ريالان عمانيان", "ريالات عمانية", "ريالًا عمانيًا", false), new("بيسة", "بيستان", "بيسات", "بيسة", true), 1000, "Omani rial", "Omani rials", "baisa", "baisa"),
			["JOD"] = new(new("دينار أردني", "ديناران أردنيان", "دنانير أردنية", "دينارًا أردنيًا", false), new("فلس", "فلسان", "فلوس", "فلسًا", false), 1000, "Jordanian dinar", "Jordanian dinars", "fils", "fils"),
			["USD"] = new(new("دولار أمريكي", "دولاران أمريكيان", "دولارات أمريكية", "دولارًا أمريكيًا", false), new("سنت", "سنتان", "سنتات", "سنتًا", false), 100, "US dollar", "US dollars", "cent", "cents"),
			["EUR"] = new(new("يورو", "يورو", "يورو", "يورو", false), new("سنت", "سنتان", "سنتات", "سنتًا", false), 100, "euro", "euros", "cent", "cents"),
		};

		public static IReadOnlyCollection<string> Codes => Table.Keys;
		public static bool Known(string? code) => !string.IsNullOrWhiteSpace(code) && Table.ContainsKey(code.Trim());

		/// The sentence for an amount, in the run's language. Negative amounts are written as their absolute value
		/// (a document prints a credit as a credit, not as «سالب»); a null amount prints nothing.
		public static string Of(decimal? amount, string? currency, bool arabic)
		{
			if (amount is null) return "";
			var a = Math.Abs(amount.Value);
			Table.TryGetValue((currency ?? "").Trim(), out var cur);
			int scale = cur?.Scale ?? 100;
			long whole = (long)Math.Floor(a);
			long sub = (long)Math.Round((a - whole) * scale, MidpointRounding.AwayFromZero);
			if (sub >= scale) { whole += 1; sub = 0; }
			return arabic ? Arabic(whole, sub, cur) : English(whole, sub, cur);
		}

		// ---- Arabic -----------------------------------------------------------------------------------
		private static string Arabic(long whole, long sub, Cur? cur)
		{
			var sb = new StringBuilder("فقط ");
			sb.Append(Counted(whole, cur?.Unit));
			if (sub > 0) sb.Append(" و").Append(Counted(sub, cur?.Sub));
			sb.Append(" لا غير");
			return sb.ToString();
		}

		/// A number with its counted noun: 1 and 2 put the noun first («جنيه واحد», «جنيهان»), the rest after.
		private static string Counted(long n, Noun? noun)
		{
			bool fem = noun?.Feminine ?? false;
			if (noun == null) return n == 0 ? "صفر" : Words(n, fem);
			if (n == 0) return "صفر " + noun.One;
			if (n == 1) return noun.One + (fem ? " واحدة" : " واحد");
			if (n == 2) return noun.Two;
			int last2 = (int)(n % 100);
			string form = last2 is >= 3 and <= 10 ? noun.Few : last2 is >= 11 and <= 99 ? noun.Many : noun.One;
			if (last2 == 0 || last2 is 1 or 2) form = noun.One;
			return Words(n, fem) + " " + form;
		}

		private static readonly string[] OnesM = { "", "واحد", "اثنان", "ثلاثة", "أربعة", "خمسة", "ستة", "سبعة", "ثمانية", "تسعة", "عشرة" };
		private static readonly string[] OnesF = { "", "واحدة", "اثنتان", "ثلاث", "أربع", "خمس", "ست", "سبع", "ثماني", "تسع", "عشر" };
		private static readonly string[] Tens = { "", "عشرة", "عشرون", "ثلاثون", "أربعون", "خمسون", "ستون", "سبعون", "ثمانون", "تسعون" };
		private static readonly string[] Hundreds = { "", "مئة", "مئتان", "ثلاثمئة", "أربعمئة", "خمسمئة", "ستمئة", "سبعمئة", "ثمانمئة", "تسعمئة" };

		private static string Below1000(int n, bool fem)
		{
			var parts = new List<string>();
			int h = n / 100, r = n % 100;
			if (h > 0) parts.Add(Hundreds[h]);
			if (r > 0)
			{
				if (r <= 10) parts.Add(fem ? OnesF[r] : OnesM[r]);
				else if (r == 11) parts.Add(fem ? "إحدى عشرة" : "أحد عشر");
				else if (r == 12) parts.Add(fem ? "اثنتا عشرة" : "اثنا عشر");
				else if (r < 20) parts.Add((fem ? OnesF[r - 10] : OnesM[r - 10]) + (fem ? " عشرة" : " عشر"));
				else
				{
					int t = r / 10, o = r % 10;
					parts.Add(o == 0 ? Tens[t] : (fem ? OnesF[o] : OnesM[o]) + " و" + Tens[t]);
				}
			}
			return string.Join(" و", parts);
		}

		/// A scale word (ألف، مليون، مليار) by its count, with the count's own words: 1 ألف، 2 ألفان، 3–10 آلاف، 11+ ألفًا.
		private static string Scaled(int count, string one, string two, string few, string many)
		{
			if (count == 1) return one;
			if (count == 2) return two;
			int last2 = count % 100;
			string word = last2 is >= 3 and <= 10 ? few : (last2 >= 11 ? many : one);
			return Below1000(count, false) + " " + word;
		}

		private static string Words(long n, bool fem)
		{
			if (n == 0) return "صفر";
			var parts = new List<string>();
			int billions = (int)(n / 1_000_000_000 % 1000), millions = (int)(n / 1_000_000 % 1000), thousands = (int)(n / 1000 % 1000), rest = (int)(n % 1000);
			if (billions > 0) parts.Add(Scaled(billions, "مليار", "ملياران", "مليارات", "مليارًا"));
			if (millions > 0) parts.Add(Scaled(millions, "مليون", "مليونان", "ملايين", "مليونًا"));
			if (thousands > 0) parts.Add(Scaled(thousands, "ألف", "ألفان", "آلاف", "ألفًا"));
			if (rest > 0) parts.Add(Below1000(rest, fem));
			return string.Join(" و", parts);
		}

		// ---- English ----------------------------------------------------------------------------------
		private static readonly string[] EnOnes = { "", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
		private static readonly string[] EnTens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

		private static string EnBelow1000(int n)
		{
			var s = new List<string>();
			if (n >= 100) { s.Add(EnOnes[n / 100] + " hundred"); n %= 100; }
			if (n >= 20) s.Add(EnTens[n / 10] + (n % 10 > 0 ? "-" + EnOnes[n % 10] : ""));
			else if (n > 0) s.Add(EnOnes[n]);
			return string.Join(" ", s);
		}

		private static string EnWords(long n)
		{
			if (n == 0) return "zero";
			var s = new List<string>();
			foreach (var (div, name) in new[] { (1_000_000_000L, "billion"), (1_000_000L, "million"), (1000L, "thousand") })
				if (n >= div) { s.Add(EnBelow1000((int)(n / div % 1000)) + " " + name); n %= div; }
			if (n > 0) s.Add(EnBelow1000((int)n));
			return string.Join(" ", s);
		}

		private static string English(long whole, long sub, Cur? cur)
		{
			var sb = new StringBuilder();
			var w = EnWords(whole);
			sb.Append(char.ToUpperInvariant(w[0])).Append(w, 1, w.Length - 1);
			if (cur != null) sb.Append(' ').Append(whole == 1 ? cur.EnUnit : cur.EnUnits);
			if (sub > 0) sb.Append(" and ").Append(EnWords(sub)).Append(cur != null ? " " + (sub == 1 ? cur.EnSub : cur.EnSubs) : "");
			sb.Append(" only");
			return sb.ToString();
		}
	}
}
