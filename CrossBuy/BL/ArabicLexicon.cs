using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL
{
	// =================================================================================================
	// ARABIC MORPHOLOGY FOR MATCHING — so a catalogue of phrasings stops growing by complaint.
	//
	// WHY THIS EXISTS. The assistant's acts were selected by a hand-written list of phrasings, and
	// the list could never be finished. «سجل وصول» was listed and «تسجيل وصول» was not; «وصل» was
	// listed and «وصول» was not. Every miss looked to the person like the assistant refusing a
	// sentence that reads perfectly, and every fix was one more string on a list that would be
	// short of the next one. The owner's word for it was عبثي, and he was right: that is not a
	// vocabulary problem, it is a MORPHOLOGY problem, and a list cannot solve a morphology problem.
	//
	// Arabic builds a word by attaching things to both ends of a stem:
	//     ال + كتاب            the book
	//     و + ال + مريض        and the patient
	//     تسجيل / سجل / سجلت / يسجل / المسجل     one idea, six surfaces
	// A LIGHT STEMMER strips those attachments and compares what is left. One rule then covers every
	// inflection of a word that nobody has to think of in advance.
	//
	// IT IS DELIBERATELY LIGHT, AND IT IS ONLY FOR THE CLOSED CATALOGUE.
	// A light stemmer over-merges: it will fold two unrelated words together now and then. That is
	// acceptable HERE because what it matches against is a closed list of acts the caller already
	// holds permission for, and a collision at worst picks the wrong one of three — which the plan
	// then shows them before anything is written. It is NEVER used on a person's NAME: a name is
	// searched for exactly as it was typed, because «لمياء» stemmed is «مياء», which is somebody
	// else. Matching stems, searching literals: the two must not be confused.
	// =================================================================================================
	public static class ArabicLexicon
	{
		/// <summary>What a word becomes once its clitics are off. Folded input, folded output.</summary>
		/// <remarks>
		/// Longest prefix first, because «وال» must be tried before «و». Nothing is stripped that
		/// would leave a fragment shorter than three letters — two letters match almost anything,
		/// and a matcher that matches almost anything is worse than one that misses.
		/// </remarks>
		public static string Stem(string? foldedWord) => Stem(foldedWord, Prefixes);

		/// <summary>The same light stem, with the clitics that a NAME cannot afford to lose.</summary>
		/// <remarks>
		/// WHY A SECOND STEM EXISTS, AND WHY IT IS NOT A SETTING ON THE FIRST.
		/// The ordinary stem is for matching a typed phrase against a CLOSED catalogue of acts, where
		/// an over-merge costs nothing — the plan is shown before anything is written. Deciding which
		/// of somebody's words are their NAME is the opposite situation: the catalogue is the whole
		/// register of patients, and an over-merge deletes a word from the question in silence.
		///
		/// It cost exactly that. «ليان» loses its first letter to the «ل» prefix and becomes «يان»;
		/// «بيان» loses its «ب» and becomes «يان» too. «بيان» is on the courtesy list, so the desk
		/// subtracted a seven-year-old's first name from her own question and searched for her
		/// father's instead — «ليان أحمد» was answered with five people called أحمد. The file's own
		/// header warned about this shape: «لمياء» stemmed is «مياء», who is somebody else.
		///
		/// So the name-safe stem keeps the ARTICLE prefixes, which no Arabic given name survives the
		/// loss of anyway (and «آلاء» is protected by the three-letter floor), and refuses the bare
		/// one-letter prepositions و ف ب ك ل — which are precisely the letters that ordinary names
		/// begin with. Suffixes still come off, because the filler words people actually type are
		/// inflected at the END («بيانات», «معلومات», «تفاصيل») and names rarely collide there.
		/// </remarks>
		public static string NameSafeStem(string? foldedWord) => Stem(foldedWord, ArticlePrefixes, plurals: false);

		/// The name-safe stems of a phrase — what a filter of NAMES compares, never Stems().
		public static string[] NameSafeStems(string? phrase) =>
			ArabicText.Words(phrase).Select(NameSafeStem).Where(s => s.Length > 0).ToArray();

		private static string Stem(string? foldedWord, string[] prefixes, bool plurals = true)
		{
			var w = foldedWord ?? string.Empty;
			if (w.Length < MinStem) return w;

			foreach (var p in prefixes)
				if (w.Length - p.Length >= MinStem && w.StartsWith(p, StringComparison.Ordinal))
				{
					// A SINGLE LETTER IS ONLY A CLITIC IF WHAT IS LEFT IS A WORD.
					//
					// و ف ب ك ل fuse onto the front of a word, and they are also among the
					// commonest letters an Arabic root BEGINS with. Nothing in the shape of the
					// word says which this one is, and taking it off either way was measured
					// against the real catalogue: بطاقة became طاق and met طاقة, لجنة became جنه
					// and met جنة, وحدة met حدة, and فاتورة became اتور — which is not a word at
					// all, while الفواتير became فواتير, so one concept had stems that could not
					// match each other.
					//
					// So the letter comes off only when the remainder is something this product
					// has heard of. بطاقة keeps its ب because طاقه is not; للفواتير still reduces,
					// because فواتير is.
					//
					// THE ARTICLE IS NOT GUARDED, deliberately. «ال» and the forms it fuses into
					// are grammatical markers, never the first letters of a root, so stripping
					// them cannot invent a different word — and guarding them would have been the
					// one change in here with a regression risk, for no defect it fixes.
					if (p.Length == 1 && !ArabicWords.Known.Contains(w[p.Length..])) break;

					w = w[p.Length..];
					break;   // one prefix layer; «وبال» is not a word anybody types
				}

			// ONE CONCEPT, ONE STEM — ACROSS A PLURAL NO RULE CAN REACH.
			//
			// Arabic builds its commonest plurals by rearranging the word from the inside, so
			// فاتورة and فواتير have no ending in common to take off. Measured, they stemmed to
			// فاتور and فواتير and never met: a question about «الفواتير» could miss an act the
			// catalogue declares with «فاتورة». The pairs are named in ArabicWords.
			//
			// HERE, between the two strippings, deliberately: the front clitics are already off, so
			// «الفواتير», «للفواتير» and a bare «فواتير» have all become the same word by now and
			// one entry covers the three; and the endings are still on, so the singular this maps
			// to goes through the same suffix rules as a singular somebody typed themselves.
			// NOT FOR A NAME, which is why this takes a flag rather than always running. The pairs are
			// product nouns, but Arabic given names and broken plurals are the same shape — «بدور» is a
			// woman and the plural of بدر, «أسماء» is a woman and the plural of اسم — so a list like this
			// will eventually contain somebody. NameSafeStem exists to stop exactly that class of
			// subtraction, and it would be odd to hand it a new way to make it.
			if (plurals && ArabicWords.Singular.TryGetValue(w, out var one)) w = one;

			// Suffixes can stack — «المرضات» → «مرض» needs two — so this loops until nothing bites.
			bool again = true;
			while (again)
			{
				again = false;
				foreach (var s in Suffixes)
					if (w.Length - s.Length >= MinStem && w.EndsWith(s, StringComparison.Ordinal))
					{
						w = w[..^s.Length];
						again = true;
						break;
					}
			}
			return w;
		}

		/// The stems of a phrase, folded first. This is what a matcher compares — never the string.
		public static string[] Stems(string? phrase) =>
			ArabicText.Words(phrase).Select(Stem).Where(s => s.Length > 0).ToArray();

		/// <summary>Does <paramref name="text"/> say everything <paramref name="phrase"/> says?</summary>
		/// <remarks>
		/// By SET, so the gap between the words, their order, and anything the folding removed are
		/// all irrelevant. «سجل وصول سالم», «سالم سجّل  وصول» and the one a phone keyboard put a
		/// no-break space inside are the same instruction, and they were not before.
		/// </remarks>
		public static bool Mentions(string? text, string? phrase)
		{
			var said = Said(text);
			var want = Stems(phrase);
			return want.Length > 0 && want.All(said.Contains);
		}

		/// The stem set of what somebody typed, built once and asked many times.
		public static HashSet<string> Said(string? text)
		{
			var set = new HashSet<string>(Stems(text), StringComparer.Ordinal);

			// THE NEGATION THAT IS NOT A WORD.
			//
			// Egyptian wraps its negation around the verb — «ما جاش» — and a phone keyboard writes
			// it as one token: «مجاش». «المريض ده مجاش خالص» is how a desk says somebody did not
			// turn up, and the no-show act declares «ما جاش» exactly, in two words. They could
			// never meet: one sentence has a token the other has no part of.
			//
			// So the fused form is UNFOLDED into the two words it is, and both are added. Nothing
			// is removed — the original token stays — so a phrase that matched before still does.
			//
			// WHY NOTHING GUARDS THIS, AND HOW THAT WAS CHECKED RATHER THAN ASSUMED.
			//
			// The first version let a word through only if the product had never heard of it, by
			// analogy with the guard on the single-letter prefixes. It unfolded nothing at all: the
			// product HAS heard of «مجاش» — the absence QUESTION «مين مجاش؟» declares it — so the
			// guard blocked precisely the words it existed to catch.
			//
			// So the vocabulary was asked the opposite question instead. Of its 1,612 words, twelve
			// have this shape — ماتعتمدتش، ماتسحبتش، ماوصلتش، ماسلمش، ماوصلش، مجاش، ماسلمناش،
			// مااتبلغش، ماتشحنش، مالقيتش، محدش، ماتش — and eleven of them are negations. The
			// ordinary Arabic words that share the shape and would be hurt by this — معاش، مشمش،
			// منعش، مفروش، مدهش — are not in it at all, not one. In THIS product the shape means
			// negation, and a guard against a collision that does not exist would only cost the
			// unfolding its purpose again.
			//
			// Nothing is removed either way: the original token stays in the set, so a phrase that
			// matched before still matches.
			foreach (var w in set.ToArray())
			{
				if (w.Length < 4 || w[^1] != 'ش' || w[0] != 'م') continue;

				// «ماوصلش» carries the particle whole and «مجاش» has swallowed it. Two letters off
				// the front in the first case, one in the second, and the inner word is what the
				// no-show vocabulary already declares beside its «ما».
				var inner = w.StartsWith("ما", StringComparison.Ordinal) && w.Length >= 5
					? w[2..]
					: w[1..];
				if (inner.Length < 3) continue;

				set.Add("ما");
				set.Add(inner);
			}

			return set;
		}

		/// <summary>The words said, PLUS the imperative behind each first-person verb.</summary>
		/// <remarks>
		/// THE ONE PIECE OF MORPHOLOGY THE STEMMER WILL NOT DO, and the one that matters when
		/// somebody asks HOW rather than orders. An act declares its words the way a person gives
		/// an instruction — «سجل», «حوّل», «اعمل» — and a person asking how to do it writes the
		/// first person: «ازاي اسجل», «ازاي احول». Those are different strings, the article-only
		/// stemmer leaves them different, and the act was never found: «ازاي احول بضاعة بين
		/// المخازن» was answered with "there is no recorded way to do that" while the transfer act
		/// sat one letter away.
		///
		/// Only the leading أ/ا is tried, and only when what remains is still a word (3+ letters),
		/// because shaving a letter off a short noun invents vocabulary — «اسم» must not become
		/// «سم». The original is always kept as well, so nothing that matched before stops matching.
		///
		/// Deliberately NOT folded into Said(): everywhere else, an imperative and a first-person
		/// verb genuinely are different sentences, and «اكتب» in a lab result is not «كتب».
		/// </remarks>
		public static HashSet<string> SaidOrAsked(string? text)
		{
			var set = Said(text);
			foreach (var w in set.ToArray())
				if (w.Length >= 4 && (w[0] == 'ا' || w[0] == 'أ'))
					set.Add(w.Substring(1));
			return set;
		}

		/// <summary>How strongly a phrase is present: 0 when it is not, otherwise its weight.</summary>
		/// <remarks>
		/// Longer phrases win. «لم يحضر» and the bare «حضر» are both present in "لم يحضر سالم", and
		/// the one that scores higher has to be the one that says more — otherwise a no-show is
		/// recorded as an arrival.
		/// </remarks>
		public static int Weigh(HashSet<string> said, string? phrase)
		{
			var want = Stems(phrase);
			if (want.Length == 0) return 0;
			int weight = 0;
			foreach (var w in want)
			{
				if (!said.Contains(w)) return 0;
				weight += w.Length + 1;
			}
			return weight + want.Length;   // a two-word phrase outranks a one-word phrase of equal letters
		}

		private const int MinStem = 3;

		/// Clitics that attach to the FRONT: the definite article, and the conjunctions and
		/// prepositions that fuse onto the next word. «س» (the future marker) is deliberately absent
		/// — stripping it turns «سالم» into «الم».
		private static readonly string[] Prefixes =
		{
			"وبال", "فبال", "وكال", "بال", "كال", "فال", "وال", "لل", "ال",
			"و", "ف", "ب", "ك", "ل",
		};

		/// The definite article and the forms it fuses into — the only prefixes a NAME may lose.
		/// Nothing here is a single letter, which is the whole point: see NameSafeStem.
		private static readonly string[] ArticlePrefixes =
		{
			"وبال", "فبال", "وكال", "بال", "كال", "فال", "وال", "لل", "ال",
		};

		/// Clitics that attach to the END: the attached pronouns, the plural and dual endings, and
		/// the feminine marker. Ordered longest first so «هما» is not read as «ها».
		private static readonly string[] Suffixes =
		{
			"هما", "كما", "تهم", "تها", "هم", "هن", "كم", "كن", "نا", "ها",
			"ات", "ان", "ون", "ين", "وا", "تم", "تن",
			"ية", "يه", "ه", "ة", "ي", "ت", "ا",
		};
	}
}
