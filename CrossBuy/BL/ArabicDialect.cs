using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL
{
	// =================================================================================================
	// GULF AND EGYPTIAN SAY THE SAME ORDER WITH OTHER VERBS. «كنسل موعد سالم», «سكّر فاتورة سالم»,
	// «سوّ مهمة لسارة», «عطِ المورد 450» are ordinary instructions at a Kuwaiti or Cairene desk, and the
	// acts declare the Fusha verb — «الغ», «اقفل», «اعمل», «ادفع». Measured on the agent evaluation set
	// (2026-12-11), the keyword matcher reached 32 of 45 Egyptian and 24 of 41 Gulf requests on their
	// own screen against 41 of 41 in Fusha: the dialects were losing on vocabulary, not on meaning.
	//
	// So the sentence is read with the Fusha word BESIDE the dialect one. Nothing is removed — the
	// dialect word stays, so a phrase that matched before still matches — exactly as ArabicLexicon
	// unfolds «مجاش» and ArabicPoliteness writes a "you" verb in both spellings.
	//
	// VERBS ONLY AT THE HEAD OF THE SENTENCE, and that is the safety of this file. «سكّر» opening a
	// sentence is "close"; inside «حوّل ٢٠ علبة سكر» it is sugar. «ود» opening one is "send"; inside
	// one it is affection. An imperative leads, so the head is the only place a verb is mapped. A
	// NOUN that is the same thing in every position («ميعاد» is «موعد») is mapped wherever it stands.
	//
	// Kept short on purpose: each entry is a word with ONE meaning in this product. «دخّل» is not
	// here (it folds to «دخل», income), «أخّر» is not (it folds to «اخر», last), «خلي» is not (it
	// opens questions as often as orders).
	// =================================================================================================
	public static class ArabicDialect
	{
		// Folded (ArabicText.Fold: shadda and short vowels gone, ة→ه, ى→ي, أ→ا).
		private static readonly Dictionary<string, string> LeadVerb = new(StringComparer.Ordinal)
		{
			["كنسل"] = "الغ", ["كانسل"] = "الغ", ["لغ"] = "الغ",   // cancel (Gulf/Egyptian loanword; Gulf «لغّ»)
			["سكر"] = "اقفل",                                      // close (Gulf)
			["ود"] = "ارسل",                                       // send (Gulf «ودّ»)
			["سو"] = "اعمل", ["سوي"] = "اعمل",                     // make (Gulf «سوّ / سوّي»)
			["عط"] = "ادفع", ["عطي"] = "ادفع",                     // give money to (Gulf «عطِ»)
			["خد"] = "حصل",                                        // take (money) from (Egyptian)
			["دقق"] = "راجع",                                      // check (Gulf «دقّق»)
			["بد"] = "ابدا",                                       // start (Gulf «بدّ»)
			["نده"] = "ناد",                                       // call (Egyptian «ندّه»)

			// AN ENGLISH VERB OPENING AN ARABIC SENTENCE — «cancel عملية سالم», «start العملية». The
			// English verb alone is shared by several acts (cancel: appointment, operation, blood);
			// the Arabic object after it decides, and it can only decide against an Arabic phrase.
			// So the Arabic imperative is written in front, and «الغ … عملية» can meet the act that
			// declares it. A sentence wholly in English is untouched by this in effect: its own
			// English phrases still match exactly as before.
			["cancel"] = "الغ", ["start"] = "ابدا", ["verify"] = "راجع", ["approve"] = "وافق",
			["receive"] = "استلم", ["call"] = "ناد",
		};

		private static readonly Dictionary<string, string> Noun = new(StringComparer.Ordinal)
		{
			["ميعاد"] = "موعد",      // appointment (Egyptian)
			["وصفه"] = "روشته",      // prescription: the acts say «روشتة», Gulf and Fusha say «وصفة»
			["عيان"] = "مريض",       // patient (Egyptian)
		};

		/// <summary>The folded sentence with the Fusha word written beside each mapped dialect word.</summary>
		public static string Read(string? folded)
		{
			if (string.IsNullOrWhiteSpace(folded)) return folded ?? string.Empty;
			var words = folded.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
			if (words.Count == 0) return folded;

			var outWords = new List<string>(words.Count + 2);
			for (int i = 0; i < words.Count; i++)
			{
				var w = words[i];
				if (i == 0 && LeadVerb.TryGetValue(w, out var verb))
				{
					// The Fusha verb FIRST, so it leads; the dialect word stays right after it.
					outWords.Add(verb);
					outWords.Add(w);
					continue;
				}
				outWords.Add(w);
				if (Noun.TryGetValue(w, out var n) && n != w) outWords.Add(n);
				else if (w.StartsWith("ال", StringComparison.Ordinal) && Noun.TryGetValue(w[2..], out var n2) && n2 != w[2..])
					outWords.Add("ال" + n2);
			}
			return string.Join(' ', outWords);
		}
	}
}
