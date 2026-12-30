using System;
using System.Globalization;

namespace CrossBuy.BL.Platform.Ai
{
	/// <summary>A stretch of time a question names, read in words: [From, To] inclusive, whole days.</summary>
	public sealed record AskPeriod(DateTime From, DateTime To, AskText Label)
	{
		// =========================================================================================
		// THE QUESTION'S OWN PERIOD (AI plan, phase 2, 2026-12-30).
		//
		// Measured live: a screen's report is about one fixed stretch of time, and the question named
		// another. «ما سندات القبض هذا الأسبوع؟» came back with this MONTH's receipts, «ما المدفوعات التي
		// صرفناها اليوم؟» with the month's payments, «كم صافي رواتب شهر نوفمبر؟» with the latest month.
		// The figures were true and answered a different question. A screen that can count by date asks
		// this reader first and answers for the period the person said, naming it in the reply.
		//
		// LONGER PHRASES FIRST: «أول امبارح» contains «امبارح», «الأسبوع الماضي» contains «الأسبوع». A
		// phrase is matched on the normalised sentence (AskSearch.Normalise), so hamza and taa marbuta
		// spellings meet. Null when the sentence names no period — the screen then keeps its default.
		// =========================================================================================

		private static readonly string[] Today = { "النهارده", "النهاردة", "اليوم", "هذا اليوم", "today" };
		private static readonly string[] Yesterday = { "امبارح", "إمبارح", "أمس", "امس", "البارحة", "البارح", "yesterday" };
		private static readonly string[] DayBefore = { "أول امبارح", "اول امبارح", "أول أمس", "اول امس", "day before yesterday" };
		private static readonly string[] ThisWeek = { "هذا الأسبوع", "الأسبوع ده", "الاسبوع ده", "الأسبوع هذا", "الاسبوع هذا", "هالأسبوع", "this week" };
		private static readonly string[] LastWeek =
		{
			"الأسبوع الماضي", "الأسبوع اللي فات", "الاسبوع اللي فات", "الأسبوع السابق", "الأسبوع المنصرم", "last week", "previous week",
		};
		private static readonly string[] ThisMonth = { "هذا الشهر", "الشهر ده", "الشهر هذا", "هالشهر", "الشهر الحالي", "this month" };
		private static readonly string[] LastMonth =
		{
			"الشهر الماضي", "الشهر اللي فات", "الشهر السابق", "الشهر المنصرم", "الشهر القبل", "last month", "previous month",
		};
		private static readonly string[] ThisYear = { "هذه السنة", "هذا العام", "السنة دي", "السنه دي", "السنة هذه", "العام الحالي", "السنة الحالية", "this year" };
		private static readonly string[] LastYear =
		{
			"السنة الماضية", "العام الماضي", "السنة اللي فاتت", "السنه اللي فاتت", "العام السابق", "السنة السابقة", "last year", "previous year",
		};

		// Egyptian / Gulf month names, then the Levantine ones, then English. Index = month number - 1.
		private static readonly string[][] Months =
		{
			new[] { "يناير", "كانون الثاني", "january" },
			new[] { "فبراير", "شباط", "february" },
			new[] { "مارس", "آذار", "march" },
			new[] { "أبريل", "ابريل", "إبريل", "نيسان", "april" },
			new[] { "مايو", "أيار", "ايار", "may" },
			new[] { "يونيو", "يونيه", "حزيران", "june" },
			new[] { "يوليو", "يوليه", "تموز", "july" },
			new[] { "أغسطس", "اغسطس", "august" },
			new[] { "سبتمبر", "أيلول", "ايلول", "september" },
			new[] { "أكتوبر", "اكتوبر", "تشرين الأول", "october" },
			new[] { "نوفمبر", "تشرين الثاني", "november" },
			new[] { "ديسمبر", "كانون الأول", "december" },
		};

		/// <summary>The period the question names, relative to <paramref name="today"/>; null when it names none.</summary>
		public static AskPeriod? Read(string? question, DateTime today)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			var q = " " + AskSearch.Normalise(question) + " ";
			today = today.Date;

			if (Has(q, DayBefore)) return Day(today.AddDays(-2), "أول أمس", "the day before yesterday");
			if (Has(q, Yesterday)) return Day(today.AddDays(-1), "أمس", "yesterday");
			if (Has(q, LastWeek))
				return Span(today.AddDays(-13), today.AddDays(-7), "الأسبوع الماضي", "last week");
			if (Has(q, ThisWeek)) return Span(today.AddDays(-6), today, "آخر ٧ أيام", "the last 7 days");
			if (Has(q, LastMonth))
			{
				var first = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
				return Span(first, first.AddMonths(1).AddDays(-1), "الشهر الماضي", "last month");
			}
			if (Has(q, LastYear))
				return Span(new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31), "السنة الماضية", "last year");

			// A NAMED MONTH is this year's unless it has not come yet, then last year's. Checked before "this
			// month"/"today" so «رواتب شهر نوفمبر هذا العام» reads November, the more specific of the two.
			for (int m = 0; m < 12; m++)
				if (Has(q, Months[m]) && !(m == 4 && IsEnglishMayVerb(q)))
				{
					int year = m + 1 > today.Month ? today.Year - 1 : today.Year;
					var first = new DateTime(year, m + 1, 1);
					var last = first.AddMonths(1).AddDays(-1);
					if (last > today) last = today;
					var name = first.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
					return Span(first, last, Months[m][0] + " " + year.ToString(CultureInfo.InvariantCulture), name);
				}

			if (Has(q, ThisMonth))
				return Span(new DateTime(today.Year, today.Month, 1), today, "هذا الشهر", "this month");
			if (Has(q, ThisYear)) return Span(new DateTime(today.Year, 1, 1), today, "هذه السنة", "this year");
			if (Has(q, Today)) return Day(today, "اليوم", "today");
			return null;
		}

		/// <summary>True when the day <paramref name="d"/> falls inside the period.</summary>
		public bool Holds(DateTime d) => d.Date >= From && d.Date <= To;

		/// <summary>The exclusive upper bound, for a query that compares a datetime column with &lt;.</summary>
		public DateTime Until => To.AddDays(1);

		private static AskPeriod Day(DateTime d, string ar, string en) =>
			new(d, d, AskText.Of($"{ar} (⁦{d:yyyy-MM-dd}⁩)", $"{en} ({d:yyyy-MM-dd})"));

		private static AskPeriod Span(DateTime from, DateTime to, string ar, string en) =>
			new(from, to, AskText.Of($"{ar} (⁦{from:yyyy-MM-dd}⁩ – ⁦{to:yyyy-MM-dd}⁩)", $"{en} ({from:yyyy-MM-dd} – {to:yyyy-MM-dd})"));

		// A WHOLE-WORD match: «اليوم» must not be found inside «اليومية» (journal), nor "may" inside "mayor".
		private static bool Has(string q, string[] phrases)
		{
			foreach (var p in phrases)
			{
				var n = AskSearch.Normalise(p);
				int at = 0;
				while ((at = q.IndexOf(n, at, StringComparison.Ordinal)) >= 0)
				{
					bool startOk = at == 0 || !char.IsLetter(q[at - 1]) || Prefixed(q, at);
					int end = at + n.Length;
					bool endOk = end >= q.Length || !char.IsLetter(q[end]);
					if (startOk && endOk) return true;
					at = end;
				}
			}
			return false;
		}

		// «بالشهر الماضي», «للأسبوع اللي فات», «والنهارده»: one Arabic letter of preposition or conjunction may lead.
		private static bool Prefixed(string q, int at) =>
			at >= 1 && "بلوفك".IndexOf(q[at - 1]) >= 0 && (at == 1 || !char.IsLetter(q[at - 2]));

		// "may I…", "may we…" ask permission; the month is "in may", "may 2026", "of may".
		private static bool IsEnglishMayVerb(string q) =>
			q.Contains(" may i ", StringComparison.Ordinal) || q.Contains(" may we ", StringComparison.Ordinal)
			|| q.Contains(" may you ", StringComparison.Ordinal) || q.TrimStart().StartsWith("may ", StringComparison.Ordinal);
	}
}
