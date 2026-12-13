using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// HOW THE SAME INSTRUCTION CAN BE TYPED — AS A TABLE, NOT AS A BROWSER SESSION.
	//
	// THIS FILE EXISTS BECAUSE OF HOW THE DEFECT WAS FOUND. The assistant refused «سجل وصول سالم»
	// for the owner while the identical sentence worked for me, because his had two spaces in it.
	// I had tested one happy phrasing and concluded the feature worked. One passing example proves
	// nothing about a matcher: what proves it is the SPREAD of phrasings, and the only affordable
	// way to keep a spread honest is to assert it here, where it runs on every build, instead of
	// in a browser where it runs when somebody remembers.
	//
	// So: adding a phrasing is a line in this table. If the vocabulary or the stemmer ever stops
	// covering it, the build says so — and nobody has to notice it in a demo.
	//
	// These are PURE: stemming and vocabulary only, no database, no DI, no HTTP. The gate, the
	// authority and the two-phase confirm are proved in Stage1DiWiringTests; what is proved here is
	// that the words reach the right act at all.
	// =================================================================================================
	public class PageAiPhrasingTests
	{
		/// The three acts the front desk publishes, by the concept each one answers to.
		private static readonly (string Act, string Concept)[] Acts =
		{
			("arrive", AskVocabulary.Arrival),
			("walkin", AskVocabulary.WalkIn),
			("noshow", AskVocabulary.NoShow),
		};

		/// Which act a sentence selects, decided exactly as PageAssistant.Select decides it:
		/// the best-weighing phrase in each act's vocabulary, highest wins, nothing on a tie of zero.
		private static string? Pick(string sentence)
		{
			var said = ArabicLexicon.Said(sentence);
			string? best = null;
			int bestScore = 0;
			foreach (var (act, concept) in Acts)
			{
				int score = AskVocabulary.Of(concept).Max(p => ArabicLexicon.Weigh(said, p));
				if (score > bestScore) { bestScore = score; best = act; }
			}
			return best;
		}

		// ---- the arrival, in every shape a desk says it ------------------------------------------
		[Theory]
		// the plain sentence, and the invisible differences that used to refuse it
		[InlineData("سجل وصول سالم")]
		[InlineData("سجل  وصول سالم")]              // two spaces — the owner's own failure
		[InlineData("سجل   وصول   سالم")]
		[InlineData("سجل وصول سالم")]          // the no-break space a phone keyboard inserts
		[InlineData("‏سجل وصول‏ سالم")]   // right-to-left marks pasted from a message
		[InlineData("سجـل وصول سالم")]              // tatweel
		[InlineData("سجّل وصول سالم")]              // shadda
		[InlineData("  سجل وصول سالم  ")]
		// inflection, which the STEMMER covers so no list has to
		[InlineData("تسجيل وصول سالم")]
		[InlineData("سجلت وصول سالم")]
		[InlineData("يسجل وصول سالم")]
		[InlineData("وسجل وصول سالم")]
		[InlineData("التسجيل وصول سالم")]
		// synonymy, which the VOCABULARY covers
		[InlineData("وصول سالم")]
		[InlineData("سالم وصل")]
		[InlineData("حضور سالم")]
		[InlineData("سالم حضر")]
		[InlineData("سالم حضرت")]
		[InlineData("سالم جه")]
		[InlineData("استقبل سالم")]
		[InlineData("اثبات حضور سالم")]
		// word order, politeness, and the English half of the same desk
		[InlineData("سالم سجل وصول")]
		[InlineData("لو سمحت سجل وصول المريض سالم")]
		[InlineData("من فضلك سجل حضور الاستاذ سالم")]
		[InlineData("check in salem")]
		[InlineData("salem arrived")]
		public void Arrival_is_understood_however_it_is_typed(string sentence)
			=> Assert.Equal("arrive", Pick(sentence));

		// ---- the no-show must BEAT the arrival word inside it --------------------------------------
		[Theory]
		[InlineData("لم يحضر سالم")]
		[InlineData("لم تحضر سالم")]
		[InlineData("سالم لم يحضر")]
		[InlineData("ما حضر سالم")]
		[InlineData("سالم مش جاي")]
		[InlineData("عدم حضور سالم")]
		[InlineData("سالم غاب")]
		[InlineData("تخلف سالم")]
		[InlineData("salem did not attend")]
		[InlineData("salem no show")]
		public void A_no_show_outranks_the_arrival_word_it_contains(string sentence)
			=> Assert.Equal("noshow", Pick(sentence));

		// ---- the walk-in ----------------------------------------------------------------------------
		[Theory]
		[InlineData("زيارة فورية لسالم عند خالد حسن")]
		[InlineData("زيارة فوريه لسالم")]
		[InlineData("سالم بدون موعد")]
		[InlineData("سالم من غير موعد")]
		[InlineData("كشف فوري لسالم")]
		[InlineData("walk in for salem")]
		[InlineData("salem without appointment")]
		public void A_walk_in_is_understood(string sentence)
			=> Assert.Equal("walkin", Pick(sentence));

		// ---- AND IT STILL REFUSES. A matcher that understands everything understands nothing. -------
		[Theory]
		[InlineData("اعمل لي قهوة")]
		[InlineData("كم عدد الاسرة")]
		[InlineData("افتح التقرير المالي")]
		[InlineData("")]
		[InlineData("   ")]
		[InlineData("‏ ")]
		public void Anything_outside_the_catalogue_selects_nothing(string sentence)
			=> Assert.Null(Pick(sentence));

		// ---- THE SCREEN'S OWN QUESTION: «قائمة المرضى» means today's board, not the register --------
		//
		// The owner asked for it three separate ways and was refused each time. These are the
		// phrasings a desk actually uses, and the concept has to carry all of them — including the
		// ones that ask for a COUNT, which want the same board with the number said first.
		[Theory]
		[InlineData("قائمة المرضى")]
		[InlineData("المرضى")]
		[InlineData("مرضى اليوم")]
		[InlineData("مرضى النهاردة")]
		[InlineData("قائمه المرضي")]          // the spellings folding collapses
		[InlineData("لوحة اليوم")]
		[InlineData("الطابور")]
		[InlineData("من في الانتظار")]
		[InlineData("مين مستني")]
		[InlineData("مواعيد اليوم")]
		[InlineData("كم مريض ينتظر")]
		[InlineData("عدد المرضى اليوم")]
		[InlineData("كام مريض عندنا النهاردة")]
		[InlineData("who is waiting")]
		[InlineData("patient list")]
		[InlineData("how many patients today")]
		// THE SUPERLATIVES AND THE COLLOQUIAL — the two shapes a live run caught. Both are the same
		// question about the same board; the page computes the answer so nothing has to infer it.
		[InlineData("مين أطول واحد فيهم؟")]
		[InlineData("مين اطول واحد مستني")]
		[InlineData("مين أقصر واحد")]
		[InlineData("وهو مستني من إمتى؟")]
		[InlineData("مستني من امتى")]
		[InlineData("منذ متى ينتظر أحمد؟")]
		[InlineData("مين التالي؟")]
		[InlineData("who is waiting longest")]
		public void The_desk_board_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(AskVocabulary.Of(AskVocabulary.BoardToday)
					.Any(p => ArabicLexicon.Weigh(ArabicLexicon.Said(sentence), p) > 0),
				$"«{sentence}» reaches no phrasing of the board concept.");

		// ---- «في حاجة محتاجة مني؟» — answered from the screen's own findings ------------------------
		[Theory]
		[InlineData("في حاجة محتاجة مني؟")]
		[InlineData("فيه حاجة محتاجة مني")]
		[InlineData("في مشاكل؟")]
		[InlineData("الوضع ايه؟")]
		[InlineData("اعمل ايه دلوقتي؟")]
		[InlineData("ملخص الشاشة")]
		[InlineData("anything i should know?")]
		[InlineData("any problems?")]
		public void Anything_needing_a_hand_is_its_own_concept(string sentence)
			=> Assert.True(AskVocabulary.Of(AskVocabulary.NeedsAttention)
					.Any(p => ArabicLexicon.Weigh(ArabicLexicon.Said(sentence), p) > 0),
				$"«{sentence}» reaches no phrasing of the needs-attention concept.");

		// ---- the lab bench: its pipeline, and the one question that is asked on its own ------------
		[Theory]
		[InlineData("التحاليل")]
		[InlineData("ايه التحاليل المفتوحة")]
		[InlineData("العينات")]
		[InlineData("كام عينة تحت التنفيذ")]
		[InlineData("الطلبات المفتوحة")]
		[InlineData("ايه اللي مستني في المختبر")]
		[InlineData("كم طلب تنتظر الاعتماد")]
		[InlineData("قائمة العمل")]
		[InlineData("ايه اللي لم يعتمد")]
		[InlineData("worklist")]
		[InlineData("what is waiting")]
		[InlineData("awaiting verification")]
		[InlineData("how many orders today")]
		public void The_lab_bench_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(AskVocabulary.Of(AskVocabulary.LabQueue)
					.Any(p => ArabicLexicon.Weigh(ArabicLexicon.Said(sentence), p) > 0),
				$"«{sentence}» reaches no phrasing of the lab-bench concept.");

		// A CRITICAL IS ASKED ON ITS OWN, and must be found however it is said — this is the one
		// question on the screen whose answer changes what somebody does in the next minute.
		[Theory]
		[InlineData("فيه نتايج حرجة؟")]
		[InlineData("في نتائج حرجة")]
		[InlineData("نتيجة حرجة")]
		[InlineData("فيه حاجة حرجة؟")]
		[InlineData("قيم حرجة")]
		[InlineData("فيه حاجة خطيرة")]
		[InlineData("ايه اللي لم يبلغ")]
		[InlineData("any critical results?")]
		[InlineData("critical")]
		[InlineData("panic values")]
		[InlineData("unacknowledged")]
		public void A_critical_result_is_its_own_question(string sentence)
			=> Assert.True(AskVocabulary.Of(AskVocabulary.LabCritical)
					.Any(p => ArabicLexicon.Weigh(ArabicLexicon.Said(sentence), p) > 0),
				$"«{sentence}» reaches no phrasing of the critical-result concept.");

		[Theory]
		// …and an ACT is never mistaken for the question. «سجل وصول سالم» writes; it must not be
		// swallowed by a board that merely reads.
		[InlineData("سجل وصول سالم")]
		[InlineData("لم يحضر سالم")]
		[InlineData("زيارة فورية لسالم عند خالد حسن")]
		public void An_act_is_still_an_act_and_not_a_question(string sentence)
			=> Assert.NotNull(Pick(sentence));

		// ---- the folding, which both the assistant and the search box depend on ----------------------
		[Theory]
		[InlineData("سجل  وصول", "سجل وصول")]
		[InlineData("سجل وصول", "سجل وصول")]
		[InlineData("‏سجل‎ وصول﻿", "سجل وصول")]
		[InlineData("  سجل وصول  ", "سجل وصول")]
		// Tatweel vanishes; it is decoration, not a letter.
		[InlineData("سجــل", "سجل")]
		// An underscore is punctuation, so it is a GAP — this case used to assert it survived,
		// which was only ever true because Fold left punctuation alone. The new behaviour is the
		// correct one and the old expectation was the stale half.
		[InlineData("سجـ__ـل", "سج ل")]
		// PUNCTUATION IS A GAP. «مين التالي؟» did not match the phrasing «التالي» because the folded
		// word carried the question mark — and nearly every question a person types ends in one.
		[InlineData("مين التالي؟", "مين التالي")]
		[InlineData("وهو مستني من إمتى؟", "وهو مستني من امتي")]
		[InlineData("سجل وصول سالم.", "سجل وصول سالم")]
		[InlineData("walk-in", "walk in")]
		[InlineData("الدور، والطبيب؛ والوقت", "الدور والطبيب والوقت")]
		[InlineData("أحمد", "احمد")]
		[InlineData("مستشفى", "مستشفي")]
		[InlineData("فاتورة", "فاتوره")]
		public void Folding_normalises_the_gap_and_the_letters(string raw, string expected)
			=> Assert.Equal(expected, ArabicText.Fold(raw));

		// ---- the stemmer: what it must do, and what it must NOT do -----------------------------------
		[Theory]
		[InlineData("المريض", "مريض")]
		[InlineData("والمريض", "مريض")]
		[InlineData("بالمريض", "مريض")]
		[InlineData("للمريض", "مريض")]
		// ONE STEM FOR THE SINGULAR AND THE PLURAL. This used to read «مرض» — the plural's own
		// suffix-stripped shape, which «مريض» never reached — so a question about «المرضى» could
		// miss an act the catalogue declares with «مريض». The broken-plural pairs in ArabicWords
		// join the two, and the expectation moved with the behaviour rather than the behaviour
		// being held back by the expectation.
		[InlineData("المرضى", "مريض")]
		[InlineData("مريضة", "مريض")]
		public void The_stemmer_takes_the_clitics_off(string word, string stem)
			=> Assert.Equal(stem, ArabicLexicon.Stem(ArabicText.Fold(word)));

		[Theory]
		// A STEM IS NEVER TAKEN BELOW THREE LETTERS, because a two-letter fragment matches anything.
		[InlineData("سالم")]
		[InlineData("علي")]
		[InlineData("نور")]
		public void The_stemmer_never_grinds_a_short_name_away(string name)
			=> Assert.True(ArabicLexicon.Stem(ArabicText.Fold(name)).Length >= 3,
				$"«{name}» was stemmed below three letters, which would match half the register.");

		[Fact]
		public void The_future_marker_is_not_stripped_because_it_would_eat_a_name()
			// «س» is a real prefix in Arabic and stripping it turns «سالم» into «الم». It is left
			// alone on purpose; this test is the reason, written down where it cannot be undone
			// by somebody tidying the prefix list.
			=> Assert.Equal("سالم", ArabicLexicon.Stem(ArabicText.Fold("سالم")));

		[Fact]
		public void Every_concept_in_the_book_has_phrasings_and_no_duplicates()
		{
			foreach (var concept in new[] { AskVocabulary.Arrival, AskVocabulary.NoShow, AskVocabulary.WalkIn,
											AskVocabulary.PatientWord, AskVocabulary.DoctorWord, AskVocabulary.Courtesy })
			{
				var forms = AskVocabulary.Of(concept);
				Assert.NotEmpty(forms);
				Assert.Equal(forms.Count, forms.Distinct().Count());
			}
		}

		[Fact]
		public void A_word_that_is_never_a_name_is_subtracted_by_its_stem()
		{
			// What Subject() leans on: the words for the person and the doctor reduce to stems that
			// are in the subtraction set, whatever article or conjunction is stuck to them.
			var drop = AskVocabulary.NotANameStems();
			foreach (var w in new[] { "المريض", "والمريضة", "للدكتور", "بالعيادة", "لو سمحت" })
				foreach (var s in ArabicLexicon.NameSafeStems(w))
					Assert.Contains(s, drop);

			// …and a patient's name is NOT. «ليان» is here because it was: the ordinary stem takes
			// her «ل» for a preposition and leaves «يان», which is also what «بيان» leaves, and
			// «بيان» is on the courtesy list. The desk answered «ليان أحمد» with five people called
			// أحمد — her own name had been subtracted from her question before the search ran.
			foreach (var name in new[] { "سالم", "نورة", "عبدالله", "ليان", "لمياء", "بدور", "كوثر" })
				Assert.DoesNotContain(ArabicLexicon.NameSafeStem(ArabicText.Fold(name)), drop);
		}

		[Fact]
		public void The_name_safe_stem_keeps_the_letter_a_name_begins_with()
		{
			// THE COLLISION IS GONE FROM THE ORDINARY STEM TOO, and this line used to pin it as a
			// fact of life — Stem("ليان") and Stem("بيان") were both «يان», which is what let a
			// seven-year-old's first name be subtracted from her own question. The lexicon guard
			// now refuses to take «ل» or «ب» off unless what is left is a word this product knows,
			// and «يان» is not one. So the damage is prevented twice: here, and by NameSafeStem
			// below, which stays because the guard is a lexicon and a lexicon can always be missing
			// the name in front of it.
			Assert.NotEqual(ArabicLexicon.Stem("ليان"), ArabicLexicon.Stem("بيان"));
			Assert.NotEqual(ArabicLexicon.NameSafeStem("ليان"), ArabicLexicon.NameSafeStem("بيان"));

			// The article still comes off, or «المريض سالم» stops being subtracted at all.
			Assert.Equal(ArabicLexicon.NameSafeStem("مريض"), ArabicLexicon.NameSafeStem("المريض"));
			Assert.Equal(ArabicLexicon.NameSafeStem("دكتور"), ArabicLexicon.NameSafeStem("للدكتور"));

			// And the inflections the filler words actually take are suffixes, which still come off.
			Assert.Equal(ArabicLexicon.NameSafeStem("بيان"), ArabicLexicon.NameSafeStem("بيانات"));
		}

		// =========================================================================================
		// THE FOUR SCREENS THAT CAME AFTER THE DESK AND THE BENCH.
		//
		// Each one claims words that every other screen in the hospital also uses — «اللي مستني»
		// is prescriptions at a counter, money at a till, doses on a ward and orders at a bench.
		// That is deliberate: the PAGE decides what the words mean, not the words. What these
		// tables prove is only that each screen's own phrasings reach its own concept at all.
		// =========================================================================================

		private static bool Says(string sentence, string concept)
		{
			var said = ArabicLexicon.Said(sentence);
			return AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);
		}

		[Theory]
		[InlineData("كام فاتورة مفتوحة")]
		[InlineData("الفواتير المفتوحة")]
		[InlineData("المستحق كام")]
		[InlineData("عليه كام")]
		[InlineData("ايه المتبقي")]
		[InlineData("فاتورة سالم")]
		[InlineData("how much is outstanding")]
		[InlineData("unpaid bills")]
		public void The_cashier_asks_about_money_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.BillsOpen), sentence);

		[Theory]
		[InlineData("الفواتير المسددة")]
		[InlineData("اللي اتسددت")]
		[InlineData("جاهزة للاقفال")]
		[InlineData("paid bills")]
		[InlineData("ready to close")]
		public void A_paid_bill_waiting_to_close_is_its_own_question(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.BillsSettled), sentence);

		[Theory]
		[InlineData("مين في الطوارئ")]
		[InlineData("الحالات")]
		[InlineData("كام حالة عندنا")]
		[InlineData("لوح الطوارئ")]
		[InlineData("who is in the department")]
		[InlineData("er board")]
		public void The_emergency_board_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ErBoard), sentence);

		[Theory]
		[InlineData("مين لم يفرز")]
		[InlineData("غير مفروزين")]
		[InlineData("في انتظار الفرز")]
		[InlineData("untriaged")]
		[InlineData("awaiting triage")]
		public void Untriaged_is_asked_for_separately(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ErUntriaged), sentence);

		[Theory]
		[InlineData("ايه الجرعات المتاخرة")]
		[InlineData("الجرعات المستحقة")]
		[InlineData("اللي متاخر في الراوند")]
		[InlineData("overdue doses")]
		[InlineData("the drug round")]
		public void The_drug_round_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.WardDoses), sentence);

		[Theory]
		[InlineData("المهام المفتوحة")]
		[InlineData("مهام التمريض")]
		[InlineData("open tasks")]
		public void A_nursing_task_is_not_a_dose(string sentence)
		{
			Assert.True(Says(sentence, AskVocabulary.WardTasks), sentence);
			// AND IT MUST NOT ALSO READ AS THE DRUG ROUND. «مهمة متأخرة» and «جرعة متأخرة» are two
			// kinds of late with two different consequences, and a nurse asked for one of them.
			Assert.False(Says(sentence, AskVocabulary.WardDoses), sentence);
		}

		[Theory]
		[InlineData("مين في الجناح")]
		[InlineData("مرضى الجناح")]
		[InlineData("المنومين")]
		[InlineData("who is in the ward")]
		public void The_ward_itself_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.WardPatients), sentence);

		[Theory]
		[InlineData("ايه اللي مستني في الاشعة")]
		[InlineData("الفحوص المفتوحة")]
		[InlineData("تنتظر التقرير")]
		[InlineData("radiology worklist")]
		[InlineData("awaiting report")]
		public void The_imaging_worklist_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.RadQueue), sentence);

		[Theory]
		[InlineData("حالة الاجهزة")]
		[InlineData("الغرف متوقفة")]
		[InlineData("في صيانة")]
		[InlineData("scanners out of service")]
		public void The_machines_are_asked_about_separately(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.RadRooms), sentence);

		[Theory]
		[InlineData("كام موعد بكرة")]
		[InlineData("مين محجوز الخميس")]
		[InlineData("جدول المواعيد")]
		[InlineData("how many appointments")]
		public void The_appointment_book_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ApptBook), sentence);

		[Theory]
		[InlineData("مين فاضي")]
		[InlineData("في مكان النهاردة")]
		[InlineData("who is free")]
		public void Where_there_is_room_is_its_own_question(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ApptFree), sentence);

		[Theory]
		[InlineData("الاستشارات اللي عليا")]
		[InlineData("استشارات متاخرة")]
		[InlineData("open consultations")]
		public void Consultations_owed_by_me(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ConsultQueue), sentence);

		[Theory]
		[InlineData("اللي طلبتها")]
		[InlineData("الاستشارات اللي طلبته")]
		[InlineData("the ones i asked for")]
		public void Consultations_i_asked_for_are_the_other_pile(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.ConsultAsked), sentence);

		[Theory]
		[InlineData("ايه العمليات اليوم")]
		[InlineData("جدول العمليات")]
		[InlineData("كام عملية")]
		[InlineData("the operating list")]
		public void The_operating_list_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.TheatreList), sentence);

		[Theory]
		[InlineData("ايه الناقص في قائمة التحقق")]
		[InlineData("مش مكتملة")]
		[InlineData("ليه مش بادية")]
		[InlineData("safety checklist")]
		public void The_safety_checklist_is_asked_for_in_all_of_these(string sentence)
			=> Assert.True(Says(sentence, AskVocabulary.TheatreChecklist), sentence);

		[Fact]
		public void The_pharmacy_queue_still_answers_to_its_own_words()
		{
			// Guarding a regression rather than a feature: the money and ward vocabularies were
			// added after this one, and a word claimed twice would quietly move a question.
			foreach (var s in new[] { "كام روشتة مستنية", "طابور الصيدلية", "الروشتات" })
				Assert.True(Says(s, AskVocabulary.PharmacyQueue), s);
		}
	}
}
