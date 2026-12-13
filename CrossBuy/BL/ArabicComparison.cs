using System;
using System.Collections.Generic;

namespace CrossBuy.BL
{
	// =================================================================================================
	// A SENTENCE THAT ASKS WHAT THE DIFFERENCE IS, IS ASKING — NOT ORDERING.
	//
	// «الفرق بين تسجيل الوصول وتسجيل الخروج» was read as an instruction and reached the arrival act:
	// somebody asking what two features ARE would have been offered a plan to record a patient as
	// having arrived. «ايهما أسرع: تسجيل الوصول أم حجز الموعد» did the same thing.
	//
	// HOW IT WAS FOUND, AND HOW IT WAS NEARLY MISSED TWICE OVER.
	//
	// First, the harness: the probe counted only the chat endpoint's `token` events, so a question
	// answered through another of its five exits read as "zero tokens" four runs running, and I
	// wrote it down as an empty-answer bug.
	//
	// Then, the reasoning: I read the gates and concluded that «ما الفرق بين تسجيل الوصول وتسجيل
	// عدم الحضور؟» must be planning a no-show, because the no-show act declares «عدم» and so
	// satisfies the negation gate. Measured against the real catalogue, that sentence picks the
	// ARRIVAL act at weight 13 — the no-show act is the loser at 11 — and the arrival phrase
	// accounts for no negator, so the negation gate was already refusing it correctly. The defect
	// was real but it was not that sentence, and the first rule I wrote for it refused nothing that
	// was not already refused. Both of those were caught by measuring, neither by reading.
	//
	// WHY NOT "TWO ACTS NAMED AT ONCE", WHICH IS WHAT A COMPARISON IS.
	//
	// That was the first rule, and it does not work, for a reason worth keeping: in «الفرق بين
	// تسجيل الوصول وتسجيل الخروج» the SECOND act scores zero. People do not phrase the other half
	// of a comparison in the words that act happens to declare, so the rival is absent exactly when
	// the comparison is most real. A rule resting on it fires on nothing.
	//
	// WHAT SEPARATES THEM IS WORD ORDER, WHICH IS ALREADY THIS LAYER'S ANSWER TWICE OVER.
	//
	// An instruction leads with its verb — «حوّل فرق الكمية بين المخازن» opens with «حوّل», and it
	// is a real stock transfer containing a comparison word. A comparison question leads with the
	// comparison instead — «الفرق بين…», «ايهما…», "the difference between…". So the gate is: a
	// comparison word is present AND the act's own word does not open the sentence.
	//
	// THE COST IS KNOWN AND IT IS THE ONE THIS LAYER ALWAYS PAYS. An instruction that mentions a
	// difference without leading with its verb — «فرق العملة سجّله في القيد» — is refused, and the
	// person has to say it plainly. The other side of that trade is a patient recorded as arrived
	// because somebody asked what arriving means.
	// =================================================================================================
	public static class ArabicComparison
	{
		// THESE ARE STEMS, AND THE DEFINITE FORM IS NOT AVAILABLE TO BE LISTED.
		//
		// The first version listed «الفرق» and deliberately left out the bare «فرق», reasoning that
		// this is an ERP where «فرق الجرد» is a stock variance somebody records. Measured, that
		// distinction does not exist: ArabicLexicon.Stems("الفرق") and Stems("فرق") are both «فرق»,
		// because the stemmer strips the article. A rule written on the article would have matched
		// nothing it did not also match without it, and the comment explaining the care taken would
		// have been false. The bare stem is listed, and the word order is what keeps the variance
		// instruction safe.
		//
		// «بين» IS NOT HERE, and that is a real exclusion. It is ordinary inside instructions —
		// «حوّل عشرين علبة بين المخازن», «انقل المريض بين العيادتين» — and a rule keyed on it would
		// refuse stock transfers that lead with their verb and say nothing comparative at all.
		private static readonly HashSet<string> Stems = new(StringComparer.Ordinal)
		{
			"فرق", "فارق", "فروق", "اختلاف", "يختلف", "تختلف", "ايهم",
			"difference", "differ", "differs", "versus", "vs",
		};

		/// <summary>Does this sentence ask for a difference?</summary>
		public static bool Asked(HashSet<string>? said)
		{
			if (said == null || said.Count == 0) return false;
			foreach (var w in said)
				if (Stems.Contains(w)) return true;
			return false;
		}
	}
}
