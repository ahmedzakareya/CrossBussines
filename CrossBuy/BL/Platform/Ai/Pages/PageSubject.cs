using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// WHO, OR WHAT, THE SENTENCE IS ABOUT — declared once for every act that has to find one.
	//
	// WHY THIS EXISTS AT ALL. Every act in the hospital finds its subject by SUBTRACTION: it folds the
	// sentence, drops every stem that belongs to its own keywords, to the concept vocabularies and to
	// the day words, and calls whatever survived "the name the person typed". That is a good reader
	// and it is wrong in one predictable way — it keeps everything nobody thought to drop. «الغِ موعد
	// سالم في عيادة الأسنان» leaves «سالم الاسنان» behind, which matches no patient alive, and the
	// person is told there is no appointment when there is one. Adding «الأسنان» to a drop list fixes
	// that sentence and not the next one; there is no end to the list of words that are not names.
	//
	// So the act declares what it needs READ instead, and the reading layer labels that part of the
	// sentence. PageReading's grounding rule already guarantees the value is the person's own
	// characters — a name that was not typed cannot come back — so what arrives here is always a
	// literal piece of the sentence, never an invention.
	//
	// ---------------------------------------------------------------------------------------------
	// THE RULE THAT MAKES THIS SAFE TO PUT ON THIRTY-ONE ACTS AT ONCE.
	//
	// The reading is NOT allowed to replace an answer the act already had. Narrow() tries what the
	// act worked out by itself FIRST, and reaches for what the sentence named only where that came
	// back as nothing or as several — and then only keeps it if it resolves to exactly one.
	//
	// That ordering is the whole guarantee, and it is not a style choice:
	//
	//   * no engine, a cold engine, a slow engine        → `said` is null       → the act's own answer
	//   * the model named something that is not a name   → it matches nothing   → the act's own answer
	//   * the model named the whole sentence back        → it matches nothing
	//     or the same rows                               → the act's own answer
	//   * the act already found exactly one row          → never consulted      → the act's own answer
	//
	// There is no arrangement of inputs in which an act ends up with a WORSE answer than it had
	// before this layer existed. It can only turn "I found none" or "I found several" into one.
	//
	// The alternative — preferring the read name outright — was written first and rejected: a model
	// that answers «سالم» for a patient the act had already pinned as «سالم أحمد» turns one hit into
	// two, and the person is asked to choose between rows they had not had to look at. A layer that
	// is right more often but occasionally costs a press is not an improvement to a reception desk.
	// =================================================================================================
	public static class PageSubject
	{
		/// The key every act asks for its person by. One spelling, because the model is told it once.
		public const string PatientKey = "patient";
		/// The clinician a sentence names when the act is about whose list to work on.
		public const string DoctorKey = "doctor";
		/// A free-text justification a write records — never guessed, only taken when it is said.
		public const string ReasonKey = "reason";
		/// What a stock sentence is about.
		public const string ItemKey = "item";

		public static readonly PageField Patient = new(
			PatientKey,
			AskText.Of("المريض", "Patient"),
			AskText.Of(
				"اسم المريض وحده، كما كتبه الشخص بالضبط. ليست كلمة «مريض»، ولا اسم العيادة، ولا اسم "
				+ "الطبيب، ولا اليوم. إن لم تسمِّ الجملة مريضًا فاترك الحقل فارغًا.",
				"The patient's OWN name, exactly as the sentence spells it. Not the word for patient, "
				+ "not the clinic, not the ward, not the doctor, not a day of the week. If the sentence "
				+ "names no patient, answer null. Examples: in «الغ موعد يوسف بكرة» the patient is «يوسف»; "
				+ "in «put Hind Al-Ali in bay 6» it is «Hind Al-Ali»; in «ابدأ التصوير» there is none."));

		public static readonly PageField Doctor = new(
			DoctorKey,
			AskText.Of("الطبيب", "Doctor"),
			AskText.Of(
				"اسم الطبيب وحده، كما كتبه الشخص. ليست كلمة «دكتور» ولا اسم التخصص ولا اسم المريض.",
				"The doctor's OWN name, exactly as the sentence spells it. Not the word doctor, not the "
				+ "speciality, not the patient. If the sentence names no doctor, answer null. Example: in "
				+ "«نادِ التالي عند د. منى فهمي» the doctor is «منى فهمي»."));

		public static readonly PageField Item = new(
			ItemKey,
			AskText.Of("الصنف", "Item"),
			AskText.Of(
				"اسم الصنف أو كوده كما كتبه الشخص. ليس اسم المخزن ولا الكمية.",
				"The item's name or code, exactly as written. Not the warehouse, not the quantity. "
				+ "Example: in «حوّل 20 من السكر إلى مخزن الفرع» the item is «السكر»; in «transfer 12 HP "
				+ "printers» it is «HP printers»."));

		public static readonly PageField Reason = new(
			ReasonKey,
			AskText.Of("السبب", "Reason"),
			AskText.Of(
				"السبب كما قاله الشخص بكلماته. إن لم تذكر الجملة سببًا فاترك الحقل فارغًا — ولا تخترع سببًا.",
				"The reason in the person's OWN words. If the sentence gives no reason, answer null — "
				+ "never supply one. This is written into a record somebody will read later."));

		/// The other party on a document: who it was bought from, or sold to.
		public const string VendorKey = "vendor";
		public const string CustomerKey = "customer";

		public static readonly PageField Vendor = new(
			VendorKey,
			AskText.Of("المورّد", "Supplier"),
			AskText.Of(
				"اسم المورّد كما كتبه الشخص. ليس اسم الصنف ولا المخزن ولا رقم الأمر.",
				"The supplier: the person or company the money or goods go TO or come FROM on the buying "
				+ "side, copied exactly as written. Not the amount, not the payment method, not the item, not "
				+ "the order number. Examples: in «ادفع 900 تحويل لمورد الأخشاب» the supplier is «مورد الأخشاب»; "
				+ "in «pay Nile Paper 300 cash» it is «Nile Paper»."));

		public static readonly PageField Customer = new(
			CustomerKey,
			AskText.Of("العميل", "Customer"),
			AskText.Of(
				"اسم العميل كما كتبه الشخص. ليس اسم الصنف ولا رقم الأمر.",
				"The customer: the person or company the money is received FROM, or the goods are sold TO, "
				+ "copied exactly as written. Not the amount, not the payment method, not the item, not the "
				+ "order number. Examples: in «received 300 from Blue Sky Trading» the customer is «Blue Sky Trading»; "
				+ "in «استلمنا 500 من مؤسسة الأمل» it is «مؤسسة الأمل»."));

		public static readonly IReadOnlyList<PageField> VendorOnly = new[] { Vendor };
		public static readonly IReadOnlyList<PageField> CustomerOnly = new[] { Customer };
		public static readonly IReadOnlyList<PageField> PatientOnly = new[] { Patient };
		public static readonly IReadOnlyList<PageField> PatientAndReason = new[] { Patient, Reason };
		public static readonly IReadOnlyList<PageField> PatientAndDoctor = new[] { Patient, Doctor };
		public static readonly IReadOnlyList<PageField> DoctorOnly = new[] { Doctor };
		public static readonly IReadOnlyList<PageField> ItemOnly = new[] { Item };

		/// <summary>
		/// The act's own answer, unless it had none (or too many) and the sentence named one that does.
		/// </summary>
		/// <param name="mine">What the act found by itself. Returned untouched whenever it is one row.</param>
		/// <param name="said">What the sentence named, from <see cref="PageReading.Said"/>; null is normal.</param>
		/// <param name="clean">The act's own cleaning of a typed fragment — its Subject(), so the
		/// named value is held to exactly the same rules as anything else the act reads.</param>
		/// <param name="match">Finds the rows a cleaned fragment matches.</param>
		public static List<T> Narrow<T>(List<T> mine, string? said,
			Func<string, string> clean, Func<string, List<T>> match)
		{
			if (mine == null) return new List<T>();
			if (mine.Count == 1) return mine;                      // already answered; do not disturb it
			if (string.IsNullOrWhiteSpace(said)) return mine;      // silent, which is the usual case
			if (clean == null || match == null) return mine;

			string narrowed;
			try { narrowed = clean(said) ?? ""; } catch { return mine; }
			if (narrowed.Trim().Length < 2) return mine;

			List<T> hits;
			try { hits = match(narrowed) ?? new List<T>(); } catch { return mine; }

			// ONLY A SINGLE ANSWER IS WORTH TAKING. Swapping "several" for a different "several"
			// changes which rows the person is asked to choose between without making the choice
			// any easier, and swapping "several" for "none" is a refusal the act did not earn.
			return hits.Count == 1 ? hits : mine;
		}

		/// <summary>A value the sentence named, cleaned and length-checked, or null.</summary>
		/// <remarks>
		/// For the fields that are not a subject to be matched against rows — a reason, a note. There
		/// is nothing to narrow there, so the only rule is the one the reading layer already applied:
		/// these are the person's own words or they are nothing.
		/// </remarks>
		/// <summary>Every word of a typed name is a word of the row's name, in either language.</summary>
		/// <remarks>For the acts that find their row by a printed number and had no name reader of their own:
		/// it is the match a named value is held to in <see cref="Narrow{T}"/>, so «سالم» finds «سالم أحمد»
		/// and «أحمد سالم» but never «سالمة».</remarks>
		public static bool NameIs(string? typed, string? name, string? nameEn)
		{
			var want = ArabicText.Fold(typed ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(name ?? "") + " " + ArabicText.Fold(nameEn ?? "").ToLowerInvariant())
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(w => have.Contains(w) || have.Contains(w.ToLowerInvariant()));
		}

		public static string? Words(string? said, int least = 2)
		{
			var v = (said ?? "").Trim();
			return v.Length >= least ? v : null;
		}

		// -------------------------------------------------------------------------------------------
		// A PRINTED NUMBER IS A NAME. IT IS SIMPLY NOT SPELLED.
		//
		// The subtraction above ends by dropping every all-digit word, because a count and a date are
		// not names. A file number is, and it was going out with them: «أجّل موعد MRN-100006 إلى
		// بكرة» reached the desk as «mrn» and the act refused a question it could have answered. The
		// screens print these numbers, the choice chips append them, and people type them back — so
		// an act that cannot read one is refusing its own output.
		//
		// The number therefore has to be read off the sentence the person WROTE, before the
		// subtraction takes anything out of it. These two methods are that rule, written once:
		// FrontDeskActions discovered it, AppointmentsActions needed it next, and the blood bank,
		// the dialysis board and the ward all match on a name while their rows carry an Mrn.

		/// <summary>The word in the sentence that could be an identification, or null.</summary>
		/// <remarks>
		/// AN HOUR IS A RUN OF DIGITS TOO. «إلى بكرة الساعة 10» offers a «10» that belongs to the
		/// clock, and a civil id, a queue number and a file number are all digits in the same
		/// sentence. Four characters is the threshold SaysCode itself refuses to go below — three
		/// appear inside half the sentences anybody types — so reusing it here disqualifies every
		/// hour and every minute without inventing a second rule.
		///
		/// Punctuation is trimmed off the ends because «MRN-100006،» is the same token to a reader.
		/// </remarks>
		public static string? Numbered(string? question) =>
			(question ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
				.Select(w => w.Trim('.', ',', '،', '؟', '?', ':', '؛', '!', '(', ')'))
				.FirstOrDefault(w => w.Length >= 4 && w.Any(char.IsDigit));

		/// <summary>The ONE row whose printed code the sentence says, or null.</summary>
		/// <remarks>
		/// For the boards that are already in memory. The comparison is ArabicText.SaysCode against
		/// the WHOLE sentence rather than against the token, because folding splits «MRN-100006»
		/// into two words: neither half equals the stored code, while the sentence contains it.
		///
		/// AMBIGUITY IS NOT AN ANSWER. Two rows carrying the same code — the same patient with two
		/// open requests — means the number did not settle it, so this returns null and the act
		/// goes on to the name as before rather than picking the first row and calling it a match.
		/// </remarks>
		public static T? ByCode<T>(string? question, IEnumerable<T>? rows, params Func<T, string?>[] codes)
			where T : class
		{
			if (rows == null || codes == null || codes.Length == 0) return null;
			if (Numbered(question) == null) return null;   // nothing in the sentence looks like one

			T? only = null;
			foreach (var row in rows)
			{
				bool says = false;
				foreach (var pick in codes)
				{
					string? code;
					try { code = pick(row); } catch { continue; }
					if (ArabicText.SaysCode(question, code)) { says = true; break; }
				}
				if (!says) continue;
				if (only != null) return null;             // said two rows, which is saying neither
				only = row;
			}
			return only;
		}
	}
}
