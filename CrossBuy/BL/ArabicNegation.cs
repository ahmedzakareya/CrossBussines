using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL
{
	// =================================================================================================
	// THE WORD THAT REVERSES THE SENTENCE — AND WHY THE MATCHER COULD NOT SEE IT.
	//
	// WHAT IT COST. «سجل عدم حضور خالد» — record that Khalid did NOT attend — selected the act that
	// records that he DID. Not a refusal, not a near miss: the exact opposite of what the desk said,
	// planned and offered for confirmation as if it were the thing they asked for.
	//
	// The cause is worth stating precisely, because it is not carelessness. Both acts are declared
	// correctly: arrival says «سجل حضور», no-show says «عدم حضور». Both phrases are two words, both
	// weigh 11 against that sentence, and the weighing code has no third thing to compare — so the
	// tie fell to whichever act happened to be declared first in the vocabulary file. An act and its
	// own opposite were separated by nothing but line order.
	//
	// THE RULE. A sentence that carries a negator is about the negated thing. When two readings weigh
	// the same and one of them ACCOUNTS for that negator while the other silently drops it, the one
	// that accounts for it is the better reading — not by a tiebreak convention, but because the
	// other one is discarding the word that reverses the meaning.
	//
	// And when NO reading accounts for it, the sentence is not an instruction to do the thing at all.
	// «ما تسجلش وصول سالم» names the arrival act with every word it declares, and asks for the
	// opposite of it. There is no act for "do not", so the only honest answer is to do nothing.
	//
	// WHAT IS DELIBERATELY NOT A NEGATOR HERE.
	//   «غير» — it is the verb "change" far more often than it is "other than" in an instruction:
	//           «غير الموعد» is a reschedule, and reading it as a negation would refuse a real act.
	//   «الا»  — it is «إلا» (except) and the start of «الغاء» after folding strips the hamza; the
	//           cancel acts would start negating themselves.
	// Both were left out on purpose, not forgotten. The list is short because every entry here can
	// refuse a correct sentence, and a negator that fires wrongly is as bad as the defect it fixes.
	// =================================================================================================
	public static class ArabicNegation
	{
		/// <summary>The stems that reverse what follows them. Folded and stemmed, as a matcher sees them.</summary>
		private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
		{
			// Arabic particles. These are short, and the stemmer leaves anything under three letters
			// alone, so they arrive here exactly as they were typed.
			"لم", "لن", "لا", "ما", "مش", "مو", "مب", "ليس", "عدم", "بدون", "بلا", "دون", "ولا",

			// English.
			"no", "not", "without", "never", "didnt", "doesnt", "wasnt", "isnt", "cannot", "cant",
			// The apostrophe forms: folding makes «'» a space, so "don't" arrives as "don" + "t".
			// "don't approve the discount" reached the approve act before these (2026-12-14).
			"dont", "don", "didn", "doesn", "isn", "wasn", "shouldn", "shouldnt", "wont", "aren", "arent",
		};

		/// <summary>The negators this sentence actually uses. Empty for an ordinary sentence.</summary>
		public static HashSet<string> In(HashSet<string> said)
		{
			var found = new HashSet<string>(StringComparer.Ordinal);
			if (said == null) return found;
			foreach (var w in said)
				if (Words.Contains(w)) found.Add(w);

			// THE EGYPTIAN CIRCUMFIX, which is one token and therefore invisible to a word list.
			// «ما جاش» is written «مجاش» as often as not, and «ما وصلش» as «موصلش»: the negation is
			// an م at the front and a ش at the back of a single word. Both ends must be there — a
			// bare leading م is every word beginning with mīm, and a bare trailing ش is «فتش»,
			// «عاش», «الجيش». Together, on a word long enough to have something between them, they
			// are the negation and nothing else.
			foreach (var w in said)
				if (w.Length >= 5 && w[0] == 'م' && w[^1] == 'ش')
					found.Add(w);

			return found;
		}

		/// <summary>Does this phrase account for any of the negators the sentence used?</summary>
		/// <remarks>
		/// ACCOUNTS FOR, not "contains a negator". A phrase declaring «بدون موعد» accounts for the
		/// «بدون» in «مريض بدون موعد»; a phrase declaring «لم يحضر» does not account for a «بدون»
		/// somewhere else in the same sentence. Only the negators actually present count, and only
		/// if this phrase is the one that uses them.
		/// </remarks>
		public static bool Accounts(IEnumerable<string> phraseStems, HashSet<string> negatorsUsed)
		{
			if (negatorsUsed == null || negatorsUsed.Count == 0 || phraseStems == null) return false;
			return phraseStems.Any(negatorsUsed.Contains);
		}
	}
}
