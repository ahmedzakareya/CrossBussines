using System;
using System.Collections.Generic;

namespace CrossBuy.BL
{
	// =================================================================================================
	// "CAN I…?" ASKS WHETHER SOMETHING IS POSSIBLE. IT DOES NOT ASK FOR IT TO BE DONE.
	//
	// «هو أنا أقدر ألغي موعد من هنا؟» — can I cancel an appointment from here? — reached the
	// cancelling act. Found by the agent evaluation set (AiEval/agent-eval.jsonl, neg.question-06),
	// not by a complaint: the sentence leads with no interrogative, carries no negation, and says
	// the act's own verb «ألغي», so every existing gate let it through.
	//
	// WHAT SEPARATES IT IS WHO IS ABLE. «أقدر ألغي» — I can cancel — puts the ability on the
	// SPEAKER, which is what a question about the product sounds like. «ممكن تلغي موعد سالم؟»,
	// "can you cancel Salem's appointment?" put the doing on the ASSISTANT, and that is a polite
	// instruction. Only the first-person form is listed here, so politeness is not refused.
	//
	// «ينفع» IS NOT LISTED, and on purpose: «ينفع تلغي موعد سالم؟» is a request and «ينفع ألغي
	// موعد من هنا؟» is a question, and the difference is in the verb's prefix, not in «ينفع».
	// A rule on «ينفع» alone would refuse half the polite requests of Egyptian speakers.
	//
	// The answer such a sentence gets is the how-to layer's — the screen, the permission and the
	// steps — which is the honest reply to "can I". Nothing is planned.
	// =================================================================================================
	public static class ArabicAbility
	{
		// Folded forms (ArabicText.Fold turns «أ» into «ا»): the speaker is the one who is able.
		private static readonly HashSet<string> FirstPerson = new(StringComparer.Ordinal)
		{
			"اقدر", "نقدر", "بقدر", "بنقدر", "اقدرش", "استطيع", "نستطيع", "يمكنني", "يمكننا",
			// The rest of the paradigm, by region (2026-12-13): Gulf «اگدر/نگدر», Levantine «فيني/فينا»,
			// formal «بامكاني/بامكاننا», «ايمكنني», and the negative-question «مقدرش» (Egyptian "can't I").
			"اگدر", "نگدر", "فيني", "فينا", "بامكاني", "بامكاننا", "ايمكنني", "ايمكننا", "مقدرش",
		};

		/// "IS IT ALL RIGHT IF I…" — a modal word followed by a FIRST-PERSON verb: Egyptian «ينفع أصرف؟»,
		/// Gulf «يصير أصرف؟», and «ممكن أصرف؟» ("may I…"). Distinct from the polite «ممكن تصرف…»
		/// ("could YOU…"), which carries the «تـ» of "you" and stays an instruction (ArabicPoliteness).
		private static readonly HashSet<string> Modal = new(StringComparer.Ordinal) { "ينفع", "يصير", "يصح", "ممكن", "هينفع" };

		/// A folded first-person imperfect verb: «ا»+stem (I) or «ن»+stem (we), never a noun with «ال».
		internal static bool FirstPersonVerb(string w)
			=> w.Length >= 3 && !w.StartsWith("ال", StringComparison.Ordinal) && (w[0] == 'ا' || w[0] == 'ن');

		private static readonly HashSet<string> EnglishModal = new(StringComparer.Ordinal) { "can", "could", "may" };
		private static readonly HashSet<string> EnglishSelf = new(StringComparer.Ordinal) { "i", "we" };

		/// <summary>Does this sentence ask whether the SPEAKER is able to do something?</summary>
		public static bool Asked(string? question)
		{
			if (string.IsNullOrWhiteSpace(question)) return false;
			var words = ArabicText.Fold(question).ToLowerInvariant()
				.Split(new[] { ' ', '\t', '\n', '،', ',', '؟', '?', '.', '!' }, StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < words.Length; i++)
			{
				var w = words[i];
				if (FirstPerson.Contains(w)) return true;
				// «واقدر», «فاقدر» — a joining letter glued to the front.
				if (w.Length > 4 && (w[0] == 'و' || w[0] == 'ف') && FirstPerson.Contains(w.Substring(1))) return true;
				if (Modal.Contains(w) && i + 1 < words.Length && FirstPersonVerb(words[i + 1])) return true;

				// "can I …", "could we …", "am I able / allowed", "is it possible"
				if (i + 1 < words.Length)
				{
					var next = words[i + 1];
					if (EnglishModal.Contains(w) && EnglishSelf.Contains(next)) return true;
					if (w == "am" && next == "i" && i + 2 < words.Length
						&& (words[i + 2] == "able" || words[i + 2] == "allowed")) return true;
					if (w == "is" && next == "it" && i + 2 < words.Length && words[i + 2] == "possible") return true;
				}
			}
			return false;
		}
	}

	// =================================================================================================
	// A POLITE REQUEST IS STILL A REQUEST. «ممكن تلغي ميعاد سالم؟» — could you cancel Salem's
	// appointment? — was refused, because the matcher asks a one-word match to LEAD the sentence and
	// «ممكن» led it; «هل يمكنك إلغاء موعد سالم؟» was refused because «هل» is an asking word. The
	// limit was written down in ActNaming as a known cost («لو سمحت حول ٢٠ علبة» is refused), and the
	// agent evaluation set measured what it costs: Egyptian and Gulf speakers open with exactly these.
	//
	// So the matcher reads the sentence WITHOUT its polite opening. Only an opening that addresses
	// the ASSISTANT is taken off — please, could YOU, «لو سمحت», «ممكن», «هل يمكنك». "Can I" is not
	// here: it asks whether the speaker may, and ArabicAbility refuses it. Nothing else changes: the
	// stripped sentence still passes every gate, and the plan is still shown and confirmed.
	// =================================================================================================
	public static class ArabicPoliteness
	{
		// Folded (ArabicText.Fold), longest first so «هل يمكنك» is taken before «هل» would be.
		private static readonly string[] Openings =
		{
			"الله يخليك", "هل يمكنك", "هل ممكن", "هل تستطيع", "لو سمحت", "من فضلك", "يا ريت",
			"could you please", "can you please", "would you please",
			"could you", "can you", "would you", "will you",
			"لوسمحت", "ممكن", "ياريت", "رجاء", "بليز", "تكفي", "ينفع",
			"please", "pls", "kindly",
		};

		// "I WANT TO PAY…" IS A REQUEST, SAID AS A WISH (2026-12-13). «أبي أدفع لمؤسسة الواحة ٣٠٠»,
		// «عايز أدفع ٢٥٠٠…», "I need to pay Blue Wave 900": the act's own verb is there, but behind a wish,
		// so it did not lead the sentence and the one-word gate refused it. Across every dialect, a wish
		// followed by a FIRST-PERSON verb is how people ask to have something done; the wish is taken off
		// the front exactly as «لو سمحت» is. The verb guard is the whole safety: «ابي دخل المستشفى» (my
		// father) and «عايز نسخة» are not a wish followed by «ا/ن»+verb, and «مش عايز أدفع» does not open
		// with a wish at all. The plan is still shown and confirmed.
		private static readonly string[] Wishes =
		{
			"انا عايز", "انا عاوز", "انا ابي", "انا ابغي", "انا بدي", "انا اريد", "احنا عايزين", "احنا محتاجين",
			"عايزين", "عاوزين", "عايزه", "عاوزه", "عايز", "عاوز", "محتاج", "محتاجين", "ابغي", "ابغا", "نبغي", "ابي", "نبي",
			"بدي", "بدنا", "اريد", "نريد", "اود", "نود", "حابب", "حاب", "ودي",
		};
		private static readonly string[] EnglishWishes =
		{
			"i would like to", "i d like to", "we would like to", "i want to", "i need to", "we want to", "we need to",
			"i wanna", "let us", "let s", "lets",
		};

		/// <summary>The sentence, folded, with any polite opening addressed to the assistant removed.</summary>
		public static string Strip(string? question)
		{
			var s = ArabicText.Fold(question);
			bool cut, any = false, wish = false;
			do
			{
				cut = false;
				foreach (var o in Openings)
					if (s.StartsWith(o + " ", StringComparison.Ordinal))
					{ s = s.Substring(o.Length + 1); cut = true; any = true; break; }
				if (cut) continue;
				foreach (var o in EnglishWishes)
					if (s.StartsWith(o + " ", StringComparison.Ordinal))
					{ s = s.Substring(o.Length + 1); cut = true; break; }
				if (cut) continue;
				foreach (var o in Wishes)
				{
					if (!s.StartsWith(o + " ", StringComparison.Ordinal)) continue;
					var rest = s.Substring(o.Length + 1);
					var next = rest.Split(' ', 2)[0];
					// A noun ending in «ة» (folded «ه») — «نسخة», «اضافة» — is not an imperfect verb.
					if (!ArabicAbility.FirstPersonVerb(next) || next.EndsWith('ه')) break;
					s = rest; cut = true; wish = true; break;
				}
			} while (cut && s.Length > 0);

			if (wish)
			{
				// «أدفع» folds to «ادفع», the imperative already; «أحوّل» and «نحوّل» are put in front in BOTH
				// imperative spellings, as the «تـ» rule below does: «احول حول».
				var wsp = s.IndexOf(' ');
				var verb = wsp < 0 ? s : s[..wsp];
				if (verb.Length >= 4)
					s = "ا" + verb[1..] + " " + verb[1..] + (wsp < 0 ? "" : s[wsp..]);
				return s;
			}
			if (!any) return s;

			// «ممكن تلغي…» ADDRESSES THE ASSISTANT, SO ITS VERB IS IN THE "YOU" FORM. The acts declare
			// the imperative — «الغي», «اقفل», «حول» — and «تلغي» stems to neither. Arabic writes some
			// imperatives with a leading alef (ألغِ, أقفل, انقل) and some without (حوّل, سجّل), and the
			// spelling does not say which, so BOTH are put in front: «تحول» becomes «احول حول». The
			// first leads the sentence; the matcher also accepts a lead that is the second.
			// Only right after a polite opening, where the «تـ» is the "you" prefix and not a root letter.
			var sp = s.IndexOf(' ');
			var head = sp < 0 ? s : s[..sp];
			if (head.Length >= 4 && head[0] == 'ت')
				s = "ا" + head[1..] + " " + head[1..] + (sp < 0 ? "" : s[sp..]);
			return s;
		}
	}
}
