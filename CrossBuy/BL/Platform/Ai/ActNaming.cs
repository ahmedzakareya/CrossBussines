using System;
using System.Collections.Generic;
using CrossBuy.BL;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHICH ACT A SENTENCE NAMES — THE PURE PART, SO A TEST CAN ASK THE SAME QUESTION THE PRODUCT ASKS.
	//
	// This logic lived twice inside PageAssistant: once in Choose (which act) and once in
	// NamesAnActAsync (is it an act at all). Both read a sentence, weighed it against every phrase an
	// act declares, and took the best. Neither could be called from a test, because both needed a
	// database, an authority and a business context to get as far as the words.
	//
	// SO THERE WAS NO MEASURED NUMBER FOR THE MATCHER AT ALL. We have been adding screens to a
	// matcher whose accuracy nobody has ever read. That is the same shape as every defect this layer
	// has produced: a confident claim about something that was never checked.
	//
	// A test that RE-IMPLEMENTED these three calls would be worse than none — it would drift from the
	// product silently and then report green about a matcher nobody runs. So the selection is moved
	// here whole, the two call sites call it, and the golden suite calls exactly the same function.
	// There is no second copy to drift.
	//
	// Nothing here touches a service, a row or a culture: a sentence and a catalogue in, a decision
	// out. That is what makes it measurable.
	// =================================================================================================
	public static class ActNaming
	{
		/// <summary>An act as the matcher sees it: its key and every phrase that may select it.</summary>
		/// <remarks>
		/// Phrases, plural, and the act does not own all of them — a wording a person approved for
		/// this act is in here too, which is why the caller supplies the list rather than the act.
		/// <see cref="Pick"/> says which phrase won, so a learned one can be taken back out of the
		/// sentence before the act reads what is left.
		/// </remarks>
		/// <param name="Final">The act is irreversible (PageUndo.Final). See IsAnInstruction: such an act is
		/// never selected by a single word.</param>
		public readonly record struct Candidate(string Key, IReadOnlyList<string> Phrases, string? Module = null, bool Final = false)
		{
			/// THE ONE WAY TO TURN AN ACT INTO A CANDIDATE — used by the product and by every test, so a
			/// test measures exactly what the product runs. Phrases defaults to the act's own keywords; the
			/// assistant passes its keywords plus the wordings a person approved.
			public static Candidate Of(IPageAction act, IEnumerable<string>? phrases = null)
				=> new(act.Key, new List<string>(phrases ?? act.Keywords), act.Module, act.Undo == PageUndo.Final);
		}

		/// <summary>What the sentence named: the act, the phrase that selected it, and how strongly.</summary>
		/// <param name="Key">Null when nothing was named.</param>
		/// <param name="Phrase">The winning phrase — a declared keyword, or a learned wording.</param>
		/// <param name="Weight">0 when nothing matched. Longer phrases weigh more.</param>
		/// <param name="Words">How many words the winning phrase has. One word is not an instruction.</param>
		/// <param name="Leads">
		/// Whether THIS ACT — not necessarily the winning phrase — declares a word that the sentence
		/// opens with. It is a separate fact from the winning phrase because the heaviest phrase and
		/// the leading one are often different words of the same act: «حرك المريض للعلاج» is won by
		/// «للعلاج», which is longer, while the word that makes it an imperative is «حرك» at the
		/// front. Only a one-word match consults it; see IsAnInstruction.
		/// </param>
		public readonly record struct Named(string? Key, string? Phrase, int Weight, int Words, bool Leads = false, string? Module = null, bool Final = false)
		{
			public static readonly Named Nothing = new(null, null, 0, 0, false);
		}

		/// <summary>The act whose declared wording this sentence says most of.</summary>
		/// <remarks>
		/// THE BEST PHRASE, NOT THE SUM OF THEM. Summing let an act with many near-identical
		/// phrasings outscore one with a single exact phrase — a ranking decided by how much
		/// somebody happened to type into the vocabulary rather than by what was said.
		/// </remarks>
		public static Named Pick(string? question, IEnumerable<Candidate> candidates)
		{
			if (candidates == null) return Named.Nothing;
			// Read without a polite opening, so «ممكن تلغي…» leads with its verb. See ArabicPoliteness.
			question = ArabicDialect.Read(ArabicPoliteness.Strip(question));   // and with Fusha beside dialect
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return Named.Nothing;

			// WHAT THE SENTENCE NEGATES, read once before anything is weighed.
			var negated = ArabicNegation.In(said);

			// THE WORD THE SENTENCE OPENS WITH, kept in order — the only thing here that word order
			// decides, and it decides it for one-word matches alone.
			var inOrder = ArabicLexicon.Stems(question);
			var head = inOrder.Length > 0 ? inOrder[0] : null;

			var best = Named.Nothing;
			var bestNegated = Named.Nothing;   // the best reading that keeps the negator
			foreach (var c in candidates)
			{
				if (c.Phrases == null) continue;

				// Does this ACT declare the word the sentence starts with? Asked per candidate and
				// before its phrases are weighed, because the leading word is frequently not the
				// heaviest one the act owns.
				var leads = false;
				if (head != null)
					foreach (var k in c.Phrases)
					{
						var ks = ArabicLexicon.Stems(k);
						// «احول» leads for «حول»: ArabicPoliteness writes a "you" verb in both spellings.
						if (ks.Length > 0 && (string.Equals(ks[0], head, StringComparison.Ordinal)
								|| (head.Length > 3 && head[0] == 'ا' && string.Equals(ks[0], head[1..], StringComparison.Ordinal)))
							&& ArabicLexicon.Weigh(said, k) > 0)
						{ leads = true; break; }
					}

				foreach (var k in c.Phrases)
				{
					var w = ArabicLexicon.Weigh(said, k);
					if (w == 0) continue;

					var stems = ArabicLexicon.Stems(k);
					if (w > best.Weight) best = new Named(c.Key, k, w, stems.Length, leads, c.Module, c.Final);

					if (w > bestNegated.Weight && ArabicNegation.Accounts(stems, negated))
						bestNegated = new Named(c.Key, k, w, stems.Length, leads, c.Module, c.Final);
				}
			}

			// A READING THAT KEEPS THE NEGATOR BEATS ONE THAT DROPS IT, AT EQUAL WEIGHT.
			//
			// Not a tiebreak convention — the two readings are not equally good. «سجل عدم حضور خالد»
			// can be read as «سجل حضور» with «عدم» thrown away, or as «عدم حضور» with «سجل» thrown
			// away. Both discard one word, both weigh 11, and that is why the tie existed at all.
			// But the word thrown away is not the same kind of word: «سجل» says HOW to record,
			// «عدم» says WHAT to record, and dropping it records the opposite event. One of these
			// two readings is wrong in a way the other is not.
			//
			// AT EQUAL WEIGHT AND NO LOWER. A negator somewhere in a long sentence must not pull the
			// whole thing towards a weak reading that merely happens to contain «ما»; the sentence
			// still has to say most of the negated phrase for it to win. The defect measured was an
			// exact tie, and this is scoped to it.
			return bestNegated.Weight >= best.Weight && bestNegated.Key != null ? bestNegated : best;
		}

		/// <summary>Whether that naming is strong enough to be read as an instruction.</summary>
		/// <remarks>
		/// Two gates, both of which cost a real defect to learn.
		///
		/// ONE WORD IS NOT AN INSTRUCTION. «مريض» appears in half the questions asked at a reception
		/// desk; an act selected by it would claim them all.
		///
		/// AND IT HAS TO OUT-SAY THE QUESTION VOCABULARY, on the same scale. «كم مريضًا سجلنا اليوم؟»
		/// says «سجل» — the registering act's own word — while asking a question about a count.
		/// Weighing the act against the asking words on one scale is what keeps that sentence with
		/// the Ask layer instead of offering to register somebody.
		/// </remarks>
		private static readonly string[] ThereIs =
		{
			"فيه", "في حد", "هل فيه", "هل يوجد", "يوجد", "هناك", "هل هناك", "عندي", "عندنا", "هل عندي", "هل عندنا", "لدي", "هل لدي", "لدينا", "هل لدينا",
			"is there", "are there", "do i have", "do we have", "have i got", "any ",
		};

		/// <summary>The sentence opens with "is there / do I have" and ends with a question mark.</summary>
		public static bool AsksWhetherThereIs(string? question)
		{
			var q = (question ?? "").Trim();
			if (q.Length < 4 || !(q.EndsWith('?') || q.EndsWith('؟'))) return false;
			var lower = q.ToLowerInvariant();
			foreach (var w in ThereIs)
				if (lower.StartsWith(w, StringComparison.Ordinal)
					&& (w.EndsWith(' ') || lower.Length == w.Length || !char.IsLetter(lower[w.Length])))
					return true;
			return false;
		}

		public static bool IsAnInstruction(Named named, string? question, bool elsewhere = false)
		{
			if (named.Key == null || named.Weight == 0) return false;

			// "CAN I…?" ASKS WHETHER, NOT FOR. «هو أنا أقدر ألغي موعد من هنا؟» says the cancel act's
			// own verb and asks whether the SPEAKER is able to — a question about the product, for
			// the how-to layer. "Can YOU cancel…" is a polite instruction and is not caught: only
			// first-person ability is. See ArabicAbility.

			// "Can I…?" is judged on the sentence as typed; everything else on it without its polite
			// opening, exactly as Pick read it — the two must weigh the same words.
			if (ArabicAbility.Asked(question)) return false;

			// "IS THERE…?" / "DO I HAVE…?" ASKS WHETHER SOMETHING EXISTS (measured live 2026-12-30). «فيه سند قبض اتعمل
			// النهارده؟» was offered as "open Receipts and I will prepare one", and «عندي طلب إجازة معلّق؟» as a new leave
			// request: each names an act's object while asking whether one already exists. Only a sentence that OPENS with
			// the existential word AND ends with a question mark — «فيه …؟», «عندي …؟», "is there …?" — so an order that
			// merely contains «فيه» or «عندي» is untouched.
			if (AsksWhetherThereIs(question)) return false;

			// AN IRREVERSIBLE ACT NEEDS ITS VERB AND ITS OBJECT — never one word (plan item 5, risk tiers).
			//
			// The one-word gate below was loosened so that «سدد حساب نورة السالم» could be acted on: a
			// verb at the front of a longer sentence is usually an order. That was the right trade for
			// an act that can be corrected, and the wrong one for an act that cannot. Measured on the
			// held-out set: «اقفل الشهر المحاسبي» reached billing.close on «اقفل» alone, «mark … no show»
			// reached a dialysis absence, «start the surgery» reached starting a scan — each a FINAL act
			// (a closed bill, a recorded absence, a started exam) chosen by its verb, about something else.
			//
			// So the cost of being wrong now sets how much the sentence must say. For a Final act the
			// winning phrase must be two words or more — the verb AND the thing it acts on («اصرف الروشتة»,
			// "close the bill"). A sentence that says only the verb is answered «I did not understand»,
			// which costs one more sentence; the other mistake costs a record that cannot be taken back.
			// ONLY WHEN THE ACT LIVES ON ANOTHER SCREEN. Measured both ways: applied everywhere, it cut
			// on-screen Final reach from 99 to 82 (development set) and 56 to 43 (held-out) — on the
			// screen the act belongs to, «اقفل» said at the billing desk IS closing the bill, and the
			// plan is shown and confirmed before anything happens. The misfires were all CROSS-screen:
			// a verb said on one screen claiming a Final act on another, where the sentence names
			// nothing of that screen. That is the route (ActElsewhereAsync) that must say more.
			if (elsewhere && named.Final && named.Words < 2) return false;
			question = ArabicDialect.Read(ArabicPoliteness.Strip(question));
			var said = ArabicLexicon.Said(question);

			// ONE WORD IS NOT AN INSTRUCTION — WHEN THAT WORD IS THE WHOLE SENTENCE.
			//
			// The gate used to refuse every one-word phrase outright, and it was refusing real
			// work: «سدد حساب نورة السالم», «حول ٢٠ علبة للفرع التاني», «بلغت الطبيب بالنتيجة
			// الحرجة» are each a plain imperative that any clerk would act on, and each was declined
			// because the act happens to declare its verb as a single word.
			//
			// What the gate was actually protecting against is narrower than it was written: a BARE
			// NOUN — «فاتورة», «مريض», «خليج», «الدم» — typed on its own, which names a thing and
			// asks for nothing. That case is exactly the case where the sentence is NOTHING BUT the
			// matched phrase. «سدد حساب نورة السالم» says four things and one of them is the act's
			// verb; «فاتورة» says one thing and it is the noun.
			//
			// So the gate now asks two things of a one-word match instead of refusing it outright.
			//
			//   THE SENTENCE MUST SAY MORE THAN THE PHRASE. «فاتورة» on its own is the phrase and
			//   nothing else; «سدد حساب نورة السالم» says four things, one of which is the verb.
			//
			//   AND THE WORD MUST LEAD THE SENTENCE. Arabic puts the imperative first, and so does
			//   English: «سدد حساب…», «حول ٢٠ علبة…», "transfer twenty boxes…". A sentence whose
			//   act-word turns up in the middle is talking ABOUT that act, not asking for it —
			//   «محتاج تقرير عن التحويلات بين المخازن» is a request for a report, and before this
			//   second condition it planned a real stock transfer. It is in the hard negatives.
			//
			// The limit is honest and known: a one-word instruction behind a politeness — «لو سمحت
			// حول ٢٠ علبة» — is refused by this, because «سمح» leads it. That costs a refusal on a
			// sentence that could have been read, which is the side of the trade this layer takes
			// every time: the other side is a stock transfer nobody asked for.
			//
			// Five noun-with-something-hung-off-it sentences and seven questions that use no
			// interrogative at all were added to the hard negatives BEFORE this was relaxed, so the
			// relaxation is measured against them rather than described as safe.
			if (named.Words < 2 && (said.Count <= named.Words || !named.Leads)) return false;

			// AND THE QUESTION VOCABULARY OUTWEIGHS IT — UNLESS THE ACT'S OWN WORD LEADS.
			//
			// This comparison is older than the asking-words rule below it and blunter: it weighs
			// the loudest word the Ask layer claims against the act's phrase, and the Ask layer
			// claims domain NOUNS — «مريض», «حساب», «طبيب», «نتيجة». So «سدد حساب نورة السالم» and
			// «بلغت الطبيب بالنتيجة الحرجة» were declined for containing the nouns they are
			// necessarily about, while the verb that makes each one an instruction sat at the front
			// being outweighed.
			//
			// The same word order that settles a one-word match settles this: a sentence opening
			// with a word the act declares is an imperative, and a noun further along does not
			// turn it into a question. A real question does not open that way — «كم مريضًا سجلنا
			// اليوم؟» opens with «كم», so the comparison still applies to it, and it is in the hard
			// negatives together with nine more of its shape.
			if (!named.Leads && AskVocabulary.AskWeight(said) > named.Weight) return false;

			// AND IT MAY NOT ASK WITH A WORD THAT IS NOT ITS OWN.
			//
			// Weight alone could not separate «كم عدد العمليات اللي خلصت؟» from «خلصت العملية» —
			// measured, both come out ask 5 / act 10, because a question's strength is spread over
			// several short words while AskWeight keeps only the loudest one. The count question
			// therefore planned the closing of a surgical case.
			//
			// Naming the words instead of counting them separates them exactly: the question asks
			// with «كم» and «عدد», neither of which the act says, so it is a question. The
			// instruction asks with «عمل» — the act's own word — so it stays an instruction.
			var mine = new HashSet<string>(ArabicLexicon.Stems(named.Phrase), StringComparer.Ordinal);
			foreach (var w in AskVocabulary.AskingStems(said))
				if (!mine.Contains(w)) return false;

			// AND A SENTENCE THAT NEGATES THE ACT IT NAMES IS NOT AN INSTRUCTION TO PERFORM IT.
			//
			// «ما تسجلش وصول سالم» — do not record Salem's arrival — says every word the arrival act
			// declares, and asks for the opposite of it. Weighing cannot see the difference: the
			// negation is a separate word (or, here, two letters wrapped around one), and the act's
			// phrase matches whatever is left. There is no act for "do not", and inventing one would
			// be guessing, so the honest answer is to do nothing and let the person say it plainly.
			//
			// Only a negator the WINNING phrase does not itself account for refuses. «مريض بدون
			// موعد» selects the walk-in act through a phrase that contains «بدون», so the sentence
			// is not negating that act — it is naming it.
			var negators = ArabicNegation.In(said);
			if (negators.Count > 0 && !ArabicNegation.Accounts(mine, negators)) return false;

			// AND A SENTENCE THAT ASKS WHAT THE DIFFERENCE IS, IS ASKING ABOUT THE ACT, NOT FOR IT.
			//
			// «الفرق بين تسجيل الوصول وتسجيل الخروج» reached the arrival act and offered to record
			// a patient as arrived, in answer to somebody asking what arriving MEANS. Nothing
			// above could see it: «الفرق» is not an interrogative, there is no negation, the
			// phrase is two words and it out-weighs the asking vocabulary.
			//
			// THE SAME WORD ORDER THAT SETTLES THE TWO GATES ABOVE SETTLES THIS. An instruction
			// leads with its verb — «حوّل فرق الكمية بين المخازن» opens with «حوّل» and is a real
			// stock transfer that happens to contain a comparison word. A comparison question
			// leads with the comparison: «الفرق بين…», «ايهما…», "the difference between…".
			//
			// A RULE ABOUT TWO ACTS BEING NAMED AT ONCE WAS TRIED FIRST AND MEASURED TO DO
			// NOTHING: in «الفرق بين تسجيل الوصول وتسجيل الخروج» the second act scores ZERO,
			// because people do not phrase the other half of a comparison in the words that act
			// declares. See ArabicComparison for what that cost and why it is written down.
			if (ArabicComparison.Asked(said) && !named.Leads) return false;

			// AND ONE WORD MAY NOT CARRY AN ACT ACROSS TO ANOTHER MODULE'S OBJECT.
			// «أقفل الفترة المحاسبية» was a patient's bill closed by the word «اقفل»; «ابعت ايميل
			// للمورد» was a stock transfer sent by the word «ابعت». A one-word match whose sentence
			// names only another module's object is not this act. See ActObjects.
			if (named.Words < 2 && ActObjects.Foreign(said, named.Module)) return false;

			return true;
		}
	}
}
