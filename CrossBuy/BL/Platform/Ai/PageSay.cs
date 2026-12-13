using System;
using System.Globalization;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// COUNTING AND MEASURING IN A LANGUAGE SOMEBODY SPEAKS.
	//
	// WHY THIS IS NOT A DETAIL. These pages exist so a person is told something in a sentence
	// rather than left to read a tile, and a sentence that is ungrammatical is a sentence that
	// announces it was assembled by a machine. The first build of them said «1 مريضًا لم يُفرز»
	// and «5 مريضًا في الطوارئ» — both wrong, and wrong in the one language the owner reads the
	// product in. Arabic does not pluralise by sticking a number in front of a noun:
	//
	//     0          لا مرضى              the noun is not counted at all
	//     1          مريض واحد            singular, the number SPELLED
	//     2          مريضان               the dual, and the number is not said either
	//     3 – 10     3 مرضى               the broken plural
	//     11 +       11 مريضًا             back to the singular, accusative
	//
	// A library could be reached for. One is not, because this needs five words per noun and the
	// product has a dozen nouns worth counting — the forms are written down beside each other where
	// a reader can check them, which is cheaper and more honest than a dependency that would have
	// to be taught the same words anyway.
	//
	// AND A DURATION IS NOT ALWAYS MINUTES. «34112 دقيقة» is a true statement of a wait that
	// nobody can read; it is twenty-three days. Minutes up to an hour and a half, then hours, then
	// days — the resolution a person actually thinks in at each scale.
	// =================================================================================================
	public static class PageSay
	{
		/// <summary>The five forms Arabic needs to count a noun, written out once per noun.</summary>
		/// <param name="Zero">«لا مرضى» — the noun uncounted.</param>
		/// <param name="One">«مريض واحد» — with the number spelled, not written as a digit.</param>
		/// <param name="Two">«مريضان» — the dual; the number is not said at all.</param>
		/// <param name="Few">«مرضى» — the broken plural, for 3 to 10.</param>
		/// <param name="Many">«مريضًا» — singular accusative, for 11 and above.</param>
		public readonly record struct ArNoun(string Zero, string One, string Two, string Few, string Many);

		public static readonly ArNoun Patients = new("لا مرضى", "مريض واحد", "مريضان", "مرضى", "مريضًا");
		public static readonly ArNoun Cases = new("لا حالات", "حالة واحدة", "حالتان", "حالات", "حالة");
		public static readonly ArNoun Bills = new("لا فواتير", "فاتورة واحدة", "فاتورتان", "فواتير", "فاتورة");
		public static readonly ArNoun Prescriptions = new("لا روشتات", "روشتة واحدة", "روشتتان", "روشتات", "روشتة");
		public static readonly ArNoun Orders = new("لا طلبات", "طلب واحد", "طلبان", "طلبات", "طلبًا");
		public static readonly ArNoun Items = new("لا أصناف", "صنف واحد", "صنفان", "أصناف", "صنفًا");
		public static readonly ArNoun Things = new("لا شيء", "أمر واحد", "أمران", "أمور", "أمرًا");
		public static readonly ArNoun Doctors = new("لا أطباء", "طبيب واحد", "طبيبان", "أطباء", "طبيبًا");
		public static readonly ArNoun Bays = new("لا خلجان", "خليج واحد", "خليجان", "خلجان", "خليجًا");
		public static readonly ArNoun Results = new("لا نتائج", "نتيجة واحدة", "نتيجتان", "نتائج", "نتيجة");
		public static readonly ArNoun Tickets = new("لا تذاكر", "تذكرة واحدة", "تذكرتان", "تذاكر", "تذكرة");
		public static readonly ArNoun Categories = new("لا فئات", "فئة واحدة", "فئتان", "فئات", "فئة");
		public static readonly ArNoun Balances = new("لا أرصدة", "رصيد واحد", "رصيدان", "أرصدة", "رصيدًا");
		public static readonly ArNoun PurchaseOrders = new("لا أوامر شراء", "أمر شراء واحد", "أمرا شراء", "أوامر شراء", "أمر شراء");
		public static readonly ArNoun Ways = new("لا طرق", "طريقة واحدة", "طريقتان", "طرق", "طريقة");
		public static readonly ArNoun Teams = new("لا فرق", "فريق واحد", "فريقان", "فرق", "فريقًا");
		public static readonly ArNoun Tasks = new("لا مهام", "مهمة واحدة", "مهمتان", "مهام", "مهمة");
		public static readonly ArNoun Members = new("لا أعضاء", "عضو واحد", "عضوان", "أعضاء", "عضوًا");
		/// What a clinic has done today. A COUNT, not a verb: «كشف 3» said "HE examined three".
		public static readonly ArNoun Exams = new("لا كشوف", "كشف واحد", "كشفان", "كشوف", "كشفًا");
		/// What the assistant learned to recognise — counted on the review screen.
		public static readonly ArNoun Phrases = new("لا عبارات", "عبارة واحدة", "عبارتان", "عبارات", "عبارةً");
		/// How often a wording was said. The dual is «مرتين», not «مرتان» — it reads after a verb.
		public static readonly ArNoun Times = new("لم تُقَل", "مرة واحدة", "مرتين", "مرات", "مرة");
		/// How many separate visits said it. The dual is genitive here too: «في زيارتين».
		public static readonly ArNoun Visits = new("لا زيارات", "زيارة واحدة", "زيارتين", "زيارات", "زيارة");

		/// <summary>A counted noun in Arabic, agreeing with its number.</summary>
		public static string Ar(int n, ArNoun w) => n switch
		{
			<= 0 => w.Zero,
			1 => w.One,
			2 => w.Two,
			<= 10 => N(n) + " " + w.Few,
			_ => N(n) + " " + w.Many,
		};

		/// <summary>A counted noun in English, where one 's' settles it.</summary>
		public static string En(int n, string one, string many) =>
			N(n) + " " + (n == 1 ? one : many);

		/// <summary>A length of time at the resolution a person thinks in at that scale.</summary>
		/// <remarks>
		/// Minutes stay minutes up to an hour and a half, because that is how a waiting room is
		/// talked about. Past that they are hours, and past two days they are days: nobody has ever
		/// acted differently on 34,112 minutes than on 23 days, and only one of them can be read.
		/// </remarks>
		public static AskText Wait(int minutes)
		{
			if (minutes < 0) minutes = 0;
			if (minutes < 90)
				return AskText.Of(Ar(minutes, Minutes), En(minutes, "minute", "minutes"));

			int hours = minutes / 60;
			if (hours < 48)
			{
				int rest = minutes % 60;
				var ar = Ar(hours, Hours) + (rest > 0 ? " و" + Ar(rest, Minutes) : "");
				var en = En(hours, "hour", "hours") + (rest > 0 ? " " + En(rest, "minute", "minutes") : "");
				return AskText.Of(ar, en);
			}

			int days = minutes / 1440;
			int leftHours = (minutes % 1440) / 60;
			return AskText.Of(
				Ar(days, Days) + (leftHours > 0 ? " و" + Ar(leftHours, Hours) : ""),
				En(days, "day", "days") + (leftHours > 0 ? " " + En(leftHours, "hour", "hours") : ""));
		}

		/// <summary>The same, in whichever language is being spoken right now.</summary>
		public static string WaitText(int minutes) =>
			Wait(minutes).ForCulture(CultureInfo.CurrentUICulture);

		private static readonly ArNoun Minutes = new("أقل من دقيقة", "دقيقة واحدة", "دقيقتان", "دقائق", "دقيقة");
		private static readonly ArNoun Hours = new("أقل من ساعة", "ساعة واحدة", "ساعتان", "ساعات", "ساعة");
		/// Public because thresholds are spoken too: «خلال 30 يومًا» but «خلال 7 أيام».
		public static readonly ArNoun Days = new("أقل من يوم", "يوم واحد", "يومان", "أيام", "يومًا");

		private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
	}
}
