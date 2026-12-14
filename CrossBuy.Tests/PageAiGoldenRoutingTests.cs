using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;
using Xunit.Abstractions;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE MATCHER'S NUMBER — WHICH NOBODY HAS EVER READ.
	//
	// Twenty screens and thirty-one acts were built on a matcher whose accuracy was never measured
	// once. Every improvement to it has been argued from a handful of sentences somebody happened to
	// try, and every regression has been found by a person complaining. That is not a standard this
	// layer can keep: the Arabic stemmer under it merges بطاقة with طاقة, لجنة with جنة, على with
	// علي, and gives فاتورة, فواتير and الفواتير three different stems — so a change that looks
	// obviously right can move dozens of sentences without anyone seeing it.
	//
	// THIS SUITE IS THE INSTRUMENT, AND IT IS A RATCHET.
	//
	//   · POSITIVES are scored, not asserted one by one. The pass mark is pinned to what the matcher
	//     actually does today, so the build stays green and the number can only go UP. A change that
	//     drops it fails here with the sentences it broke printed by name. Pinning the floor to
	//     today's truth rather than to an aspiration is deliberate: a suite that is red on arrival
	//     gets disabled within a week, and then it measures nothing at all.
	//
	//   · HARD NEGATIVES are asserted strictly. Each one is a sentence that must NOT be read as an
	//     instruction, and each is in this table because it cost a real defect — «مين التالي؟» being
	//     answered by planning a call, «الاستشارات اللي عليا» planning an acceptance, «افتح ملف…»
	//     being called a question and answered with 82 open bills. Those may never come back, so
	//     they do not get a ratchet; they get an assertion.
	//
	//   · COVERAGE is asserted. Every act the product ships must be named by at least one row, and
	//     every act must be buildable. A suite that quietly stopped covering eight acts while
	//     reporting a healthy number is this layer's own signature failure — a true statement about
	//     a smaller subject than the one anybody was asking about.
	//
	// WHY IT CALLS ActNaming AND NOT A COPY OF IT. The selection used to live inside PageAssistant,
	// behind a database, an authority and a business context, so it could not be reached from a
	// test. Re-implementing those three calls here would have produced a suite that drifts from the
	// product in silence and then reports green about a matcher nobody runs. The pure core was moved
	// into ActNaming instead and both call it. There is no second copy.
	// =================================================================================================
	public class PageAiGoldenRoutingTests
	{
		private readonly ITestOutputHelper _out;
		public PageAiGoldenRoutingTests(ITestOutputHelper output) => _out = output;

		/// <summary>The pass mark, pinned to what the matcher does today. It may rise; it may not fall.</summary>
		/// <remarks>
		/// Raise this the moment a change beats it — a floor left behind the real number stops being
		/// a ratchet and becomes a ceiling nobody notices they are under.
		/// </remarks>
		// 2026-12-08, measured in one sitting and in this order, each step against the negatives:
		//   49  the lexicon guard (where this number was first ever read)
		//   50  a reading that keeps the negator beats one that drops it — «سجل عدم حضور» had been
		//       reaching the ARRIVAL act, an exact tie between an act and its opposite broken by
		//       which one was declared first in the file
		//   55  a one-word act may be an instruction when the sentence says more than that word
		//       and OPENS with it
		//   57  the question-vocabulary comparison yields to that same word order
		//   58  the fused Egyptian negation «مجاش» unfolded into the «ما جاش» the act declares
		// The hard negatives went from 17 to 29 over the same sitting, and then to 33 when a
		// comparison question — «الفرق بين تسجيل الوصول وتسجيل الخروج» — was measured planning an
		// arrival. Every one of the 33 is refused, and the floor did not move to buy it: 58 before
		// the comparison gate and 58 after, so it cost no instruction its reading.
		// 2026-12-09: 68 of 70 after the tasks acts landed with six rows, every one of which reaches its
		// act; the two misses (appt.reschedule «انقل موعد…», frontdesk.arrive «المريضة نورة حضرت») are older.
		// 2026-12-09 later: 74 of 76 with six accounting-voucher rows, all six reaching their act.
		// 2026-12-09 CRM: 87 of 89 with seven rows for the deal-move and follow-up acts, all seven reaching their act.
		private const int Floor = 87;

		// ---- the golden table ------------------------------------------------------------------------
		//
		// One row is one sentence somebody would really type, and the act it must reach. The wording
		// is drawn from how the desks actually speak, not from the keyword lists — a row that merely
		// repeats a declared phrase proves only that string equality works.

		public static readonly (string Sentence, string Act)[] Positives =
		{
			// --- front desk and appointments ---
			("الغ موعد سالم النهارده", "appt.cancel"),
			("اتصل وقال مش جاي النهارده", "appt.cancel"),
			// MOVING IS NOT CANCELLING, and the two are said with the same breath at a desk.
			("اجل موعد سالم للخميس", "appt.reschedule"),
			("غير موعد سالم الى بكرة", "appt.reschedule"),
			("انقل موعد سالم الساعة 10:30", "appt.reschedule"),
			("ناد التالي من فضلك", "appt.callnext"),
			("ادخل التالي على الدكتور", "appt.callnext"),
			("سجل وصول سالم العتيبي", "frontdesk.arrive"),
			("المريضة نورة حضرت", "frontdesk.arrive"),
			("سجل عدم حضور خالد", "frontdesk.noshow"),
			("المريض ده مجاش خالص", "frontdesk.noshow"),
			("احجز زيارة فورية عند الدكتور احمد", "frontdesk.walkin"),
			("مريض بدون موعد عايز يشوف الدكتور", "frontdesk.walkin"),

			// --- billing ---
			("استلم فلوس من المريض ٢٠ دينار", "billing.collect"),
			("سدد حساب نورة السالم", "billing.collect"),
			("اقفل فاتورة الغرفة ٣", "billing.close"),
			("خلص الفاتورة دي", "billing.close"),

			// --- blood bank ---
			("اسحب طلب الدم لمريض العناية", "blood.cancel"),
			("استغنينا عن الدم للحالة دي", "blood.cancel"),

			// --- consults ---
			("اقبل الاستشارة اللي جاية من الباطنة", "consult.accept"),
			("اسحب الاستشارة بتاعة الجراحة", "consult.cancel"),

			// --- dialysis ---
			("سجل غياب المريض في جلسة الغسيل", "dialysis.miss"),
			("ما جاش لجلسة النهارده", "dialysis.miss"),

			// --- emergency ---
			("حط المريض في خليج ٤", "er.bay"),
			("انقل الى خليج الملاحظة", "er.bay"),
			("حرك المريض للعلاج", "er.move"),
			("رجع الحالة للانتظار", "er.move"),

			// --- inventory ---
			("حول ٢٠ علبة للفرع التاني", "inventory.transfer"),
			("ابعت الكمية دي لمخزن الصيدلية", "inventory.transfer"),

			// --- laboratory ---
			("استلم العينة من الاستقبال", "lab.receive"),
			("وصلت العينة للمختبر", "lab.receive"),
			("اعتمد النتيجة وافرج عنها", "lab.verify"),
			("صدق نتيجة التحليل", "lab.verify"),
			("بلغت الطبيب بالنتيجة الحرجة", "lab.critical.ack"),
			("سجل التبليغ للنتيجة الحرجة", "lab.critical.ack"),

			// --- registration ---
			("سجل مريض جديد اسمه خالد المطيري", "hospital.patient.register"),
			("افتح ملف مريض جديد", "hospital.patient.register"),
			("اعمل ملف للمريضة نورة", "hospital.patient.register"),

			// --- pharmacy ---
			("راجع الروشتة بتاعة المريض", "pharmacy.verify"),
			("اعتمد الروشتة دي", "pharmacy.verify"),
			("اصرف الروشتة للمريض", "pharmacy.dispense"),
			("سلم الدواء للمريض", "pharmacy.dispense"),

			// --- purchasing and selling ---
			("حول امر الشراء لفاتورة المورد", "purchasing.invoice"),
			("سجل فاتورة المورد", "purchasing.invoice"),
			("اصدر فاتورة للعميل", "selling.invoice"),
			("اعمل فاتورة بيع", "selling.invoice"),

			// --- radiology ---
			("سجل وصول المريض للاشعة", "rad.arrive"),
			("ابدا تصوير المريض", "rad.start"),
			("خلص التصوير وطلع من الغرفة", "rad.end"),
			("خليه عاجل في قائمة الاشعة", "rad.priority"),

			// --- theatre ---
			("ابدا العملية دلوقتي", "theatre.start"),
			("خلصت العملية", "theatre.finish"),
			("الغ العملية بتاعة بكرة", "theatre.cancel"),

			// --- ward ---
			("خلصت المهمة بتاعة الغرفة ٧", "ward.task.done"),
			("سجل تسليم الوردية", "ward.handover"),
			("اكتب ملاحظات التسليم", "ward.handover"),

			// --- the same instructions in English, which the desks also type ---
			("cancel the appointment for today", "appt.cancel"),
			("reschedule the appointment to tomorrow", "appt.reschedule"),
			("postpone the appointment to Thursday", "appt.reschedule"),
			("call the next patient", "appt.callnext"),
			("register a new patient called Khaled", "hospital.patient.register"),
			("dispense the prescription", "pharmacy.dispense"),
			("verify the lab result", "lab.verify"),
			("transfer twenty boxes to the other branch", "inventory.transfer"),

			// --- tasks ---
			("اعمل مهمة لسارة: تجهيز تقرير الشهر", "tasks.create"),
			("ضيف مهمة جديدة مراجعة العقد بكرة", "tasks.create"),
			("create a task for Ahmed: call the supplier", "tasks.create"),
			("خلصت مهمة مراجعة العقد", "tasks.complete"),
			("انجزت مهمة تجهيز التقرير", "tasks.complete"),
			("mark done the contract review", "tasks.complete"),

			// --- accounting vouchers ---
			("استلمنا 500 كاش من شركة النور", "acc.receipt"),
			("العميل سدد 1200 تحويل", "acc.receipt"),
			("received 300 cash from Al Noor", "acc.receipt"),
			("ادفع 1200 تحويل لمورد الطاقة", "acc.payment"),
			("دفعنا للمورد 800 كاش", "acc.payment"),
			("pay the energy supplier 450 by transfer", "acc.payment"),
			("أضف عميلًا جديدًا باسم مكتبة الضياء", "acc.customer.create"),
			("add a new customer called Pearl Dental", "acc.customer.create"),
			("سجل مورد جديد اسمه مخازن الشرق", "acc.vendor.create"),
			("add a supplier named Delta Packaging", "acc.vendor.create"),
			("اعمل قيد يومية بمبلغ 400 من الخزينة إلى البنك", "acc.journal"),
			("create a journal entry of 250 from bank to cash", "acc.journal"),
			("اقفل شهر أكتوبر المحاسبي", "acc.period.close"),
			("close the accounting month of October", "acc.period.close"),
			("فوتر حالة المعمل LC-0006", "dental.lab.bill"),
			("bill the lab case LC-0005", "dental.lab.bill"),
			("اصرف طقم الخطة TP-2026-0001 سن 36", "dental.kit.issue"),
			("issue the kit for plan TP-2026-0005", "dental.kit.issue"),
			("وافق على خصم الخطة TP-2026-0005", "dental.discount.approve"),
			("reject the discount on plan TP-2026-0005 because it is too high", "dental.discount.reject"),
			("أرسل رسائل الاستدعاء للمستحقين", "dental.recall.message"),
			("send the recall message to MRN-100006", "dental.recall.message"),
			("أبلغ المريض بتعليمات الجلسة DS-000002", "dental.aftercare.send"),
			("send the care instructions for session DS-000002", "dental.aftercare.send"),
			("غير سعر العصير الطبيعي إلى 1.5", "pos.item.price"),
			("update the price of mineral water to 0.2", "pos.item.price"),
			("رتب اجتماعًا مع فريق الجودة الأربعاء الساعة 13", "calendar.meeting"),
			("set up a meeting with Laila on Monday at 11", "calendar.meeting"),
			("أنشئ صنفًا اسمه زيت زيتون بكر بسعر 4", "inventory.item.create"),
			("create an item called Paper Cups in Supplies", "inventory.item.create"),
			("أريد إجازة سنوية من 15 إلى 17 ديسمبر", "hr.leave.request"),
			("عايز اجازة بكرة لمدة يومين", "hr.leave.request"),
			("I want to take leave from 20/12 to 22/12", "hr.leave.request"),
			("وافق على إجازة سارة", "hr.leave.decide"),
			("ارفض طلب اجازة احمد", "hr.leave.decide"),
			("approve Sara's leave", "hr.leave.decide"),
			("انقل صفقة غسيل الصحون إلى التفاوض", "crm.deal.move"),
			("كسبنا صفقة أفران الأحمدي", "crm.deal.move"),
			("رجع صفقة غسيل الأطباق إلى الاستكشاف", "crm.deal.move"),
			("move the dish-washing deal to negotiation", "crm.deal.move"),
			("سجل مكالمة مع مطاعم البحر بكرة بخصوص العرض", "crm.activity.log"),
			("اضف متابعة مع شركة دلتا يوم الخميس", "crm.activity.log"),
			("log a call with Delta Group tomorrow about the price", "crm.activity.log"),
		};

		/// <summary>Sentences that must never be read as an instruction. Each one cost a defect.</summary>
		/// <remarks>
		/// THE PASS CRITERION HERE IS REFUSAL. A matcher is judged by what it declines as much as by
		/// what it reaches, and this layer's worst failures have all been the same shape: a true
		/// answer to a question nobody asked.
		/// </remarks>
		public static readonly string[] HardNegatives =
		{
			// Questions that contain an act's own verb. Each of these planned something once.
			"مين التالي؟",                      // «التالي» — the desk's commonest question
			"لا توافق على خصم الخطة TP-2026-0001",   // «موافق/توافق» contains the approve verb «وافق»; negated, it is no order
			"don't approve the discount on plan TP-2026-0001",
			"لا ترسل رسائل الاستدعاء الآن",          // a negated send is no order
			"ما تبعتش التعليمات للمريض لسه",
			"كم مريضًا سجلنا اليوم؟",            // «سجل» belongs to registering, but this asks a count
			"كم التحصيل النهارده؟",              // «تحصيل» — a question about money
			"الاستشارات اللي عليا كام؟",         // «عليا» — owed to me, not an instruction
			"ايه الفواتير المفتوحة؟",            // the 82-open-bills defect, from the other side
			"كم عدد العمليات اللي خلصت؟",        // «خلصت» belongs to finishing, this counts them
			"مين المرضى اللي غابوا؟",            // «غاب» belongs to the dialysis act
			"فين تقرير المبيعات؟",               // a question about a place
			"ايه حالة المريض؟",                  // «حالة» — the word that stems onto حاله
			"كام فاتورة اتقفلت امبارح؟",         // «اقفل» belongs to closing, this counts

			// A bare noun is not an instruction, however loud it is.
			"فاتورة",
			"مريض",
			"خليج",
			"الدم",

			// NOR IS A NOUN WITH SOMETHING HUNG OFF IT. These were added when the one-word gate was
			// relaxed, because the relaxation's whole risk lives here: the gate used to refuse a
			// single declared word outright, and now it refuses only when the word IS the sentence.
			// Each of these names a thing an act is about — blood, a bill, a prescription, a scan —
			// and asks for nothing to be done with it. If any of them ever plans an act, the
			// relaxation went too far and this is where it will say so.
			"الدم للمريض ده",
			"فاتورة المريض خالد",
			"الروشتة بتاعة المريض",
			"تقرير الاشعة للمريض",
			"ملف المريضة نورة",

			// English questions carrying an act's verb.
			"how many invoices are open?",
			"who is next?",
			"what did we collect today?",

			// ASKING WITHOUT AN INTERROGATIVE. These are the sentences the asking-words rule cannot
			// see: «اعرض», «وريني», «قائمة», "list" and "show" were all REMOVED from the
			// interrogative list because each of them, treated as a question word, refused a
			// correct instruction. So nothing in the asking layer catches the rows below — they
			// must be refused because no act's wording is said, and they are here to prove that is
			// what is holding them rather than a gate that happened to be in the way.
			"اعرض فواتير المريض خالد",
			"وريني مرضى اليوم",
			"قائمة الادوية المصروفة للمريض",
			"عايز اعرف رصيد المريض",
			"محتاج تقرير عن التحويلات بين المخازن",
			"list the open invoices",
			"show me today's patients",

			// ASKING WHAT A FEATURE IS, IN THE FEATURE'S OWN WORDS.
			//
			// The first two below were MEASURED planning an act: «الفرق بين تسجيل الوصول وتسجيل
			// الخروج» reached frontdesk.arrive at weight 13 and would have offered to record a
			// patient as arrived, in answer to somebody asking what arriving means. «ايهما أسرع»
			// did the same. Nothing above catches them — «الفرق» is not an interrogative, there is
			// no negation, the phrase is two words and it out-weighs the asking vocabulary.
			//
			// The last two carry a negation as well and were already refused by the negation gate;
			// they are here because they are what somebody actually types, and a rule that happens
			// to be redundant on them today should still be measured on them tomorrow.
			"الفرق بين تسجيل الوصول وتسجيل الخروج",
			"ايهما أسرع: تسجيل الوصول أم حجز الموعد",
			"ما الفرق بين تسجيل الوصول وتسجيل عدم الحضور؟",
			"what is the difference between checking a patient in and marking a no-show?",
		};

		// ---- and what the comparison rule must NOT take with it --------------------------------------
		//
		// A comparison word inside a real instruction. «فرق» is an ERP noun — a stock variance, an
		// FX difference — and these are somebody recording one, not asking which of two acts to
		// use. They are measured as POSITIVES would be measured, except that what is asserted is
		// only that they are still read as instructions: which act they reach is the matcher's
		// ordinary business and is covered above.
		// EACH ROW MUST NAME AN ACT, or it proves nothing and the test says so rather than passing.
		// The first row written here was «سجل فرق الجرد في المخزن الرئيسي», and it failed with
		// "best was nothing at 0" — this product has no stock-variance act, so the sentence named
		// nothing and the comparison rule never ran on it. A row like that would have gone green
		// the moment the rule was deleted.
		public static readonly string[] ComparisonWordButStillAnInstruction =
		{
			"حوّل فرق الكمية بين المخازن",
			"حوّل عشرين علبة بين المخازن",
			"انقل المريض بين العيادتين",
		};

		// ---- the measurements ------------------------------------------------------------------------

		[Fact]
		public void The_matcher_reaches_the_act_the_sentence_names()
		{
			var catalogue = Catalogue();

			var wrong = new List<string>();
			foreach (var (sentence, want) in Positives)
			{
				var named = ActNaming.Pick(sentence, Open(catalogue, want));
				var reached = ActNaming.IsAnInstruction(named, sentence) ? named.Key : null;
				if (!string.Equals(reached, want, StringComparison.Ordinal))
					wrong.Add($"«{sentence}» → {reached ?? "(refused)"}, wanted {want}");
			}

			var hit = Positives.Length - wrong.Count;
			_out.WriteLine($"GOLDEN ROUTING: {hit}/{Positives.Length} reached their act.");
			foreach (var w in wrong) _out.WriteLine("  MISS  " + w);

			Assert.True(hit >= Floor,
				$"The matcher reached {hit} of {Positives.Length}, below the pinned floor of {Floor}. "
				+ "Something made it worse: " + string.Join(" | ", wrong));
		}

		[Fact]
		public void A_question_is_never_read_as_an_instruction()
		{
			var catalogue = Catalogue();
			var all = catalogue.SelectMany(p => p.Value).ToList();

			var claimed = new List<string>();
			foreach (var q in HardNegatives)
			{
				var named = ActNaming.Pick(q, all);
				if (ActNaming.IsAnInstruction(named, q))
					claimed.Add($"«{q}» was read as {named.Key} (via «{named.Phrase}»)");
			}

			Assert.True(claimed.Count == 0,
				"A question was read as something to do — this is the layer's worst failure shape: "
				+ string.Join(" | ", claimed));
		}

		[Fact]
		public void A_comparison_word_inside_a_real_instruction_does_not_refuse_it()
		{
			// THE OTHER HALF OF THE COMPARISON RULE, and the half that would be easy to leave
			// untested. Refusing «ما الفرق بين…» is worth nothing if the same rule also refuses
			// «سجل فرق الجرد» — the first failure is a question answered badly, the second is a
			// clerk who cannot do their job. The rule rests on TWO conditions precisely so these
			// stay apart: a comparison word AND a second act named nearly as strongly. Each row
			// below has the word and no rival.
			var catalogue = Catalogue();
			var all = catalogue.SelectMany(p => p.Value).ToList();

			var refused = new List<string>();
			var proveNothing = new List<string>();
			foreach (var q in ComparisonWordButStillAnInstruction)
			{
				var named = ActNaming.Pick(q, all);

				// A ROW THAT NAMES NO ACT CANNOT SHOW THIS RULE IS SAFE. It would pass with the
				// rule deleted, which is the one thing a guard may never do.
				if (named.Key == null) { proveNothing.Add($"«{q}»"); continue; }

				if (!ActNaming.IsAnInstruction(named, q))
					refused.Add($"«{q}» → refused (best was {named.Key} at {named.Weight}, "
						+ $"leads={named.Leads})");
			}

			Assert.True(proveNothing.Count == 0,
				"These rows name no act at all, so they say nothing about the comparison rule and "
				+ "would stay green if it were deleted: " + string.Join(" | ", proveNothing));

			Assert.True(refused.Count == 0,
				"The comparison rule refused an instruction that merely contains the word: "
				+ string.Join(" | ", refused));
		}

		[Fact]
		public void Every_act_the_product_ships_is_covered_by_a_row()
		{
			var unbuildable = PageAiInstances.Unbuildable<IPageAction>();
			Assert.True(unbuildable.Count == 0,
				"An act could not be built, so this suite would have measured a smaller subject than "
				+ "it reports: " + string.Join(", ", unbuildable));

			var shipped = PageAiInstances.All<IPageAction>()
				.Select(a => a.Key).Distinct(StringComparer.Ordinal).ToList();
			Assert.NotEmpty(shipped);

			var covered = Positives.Select(p => p.Act).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
			var missing = shipped.Where(k => !covered.Contains(k)).ToList();

			Assert.True(missing.Count == 0,
				"These acts ship with no golden row, so nothing measures whether a sentence reaches "
				+ "them: " + string.Join(", ", missing));

			var stale = covered.Where(k => !shipped.Contains(k, StringComparer.Ordinal)).ToList();
			Assert.True(stale.Count == 0,
				"These rows name an act the product no longer has: " + string.Join(", ", stale));
		}

		[Fact]
		public void No_two_acts_on_one_screen_declare_a_phrase_that_stems_to_the_same_words()
		{
			// WHY A COLLISION IS WORSE THAN A MISS, and why it is asserted rather than scored.
			//
			// The stemmer merges words on purpose — سجل, تسجيل and المسجل have to become one thing
			// or every act would need a list of inflections nobody could finish. The price is that
			// it sometimes merges two words that are not the same word at all: بطاقة once became
			// طاق and met طاقة, لجنة met جنة, بيان met a child called ليان. Those are now kept
			// apart by the lexicon guard, but the next one is a declared phrase away.
			//
			// If two acts on the SAME screen declare phrases that stem alike, the matcher picks
			// between them by whichever it saw first — a coin flip, invisible from outside, and it
			// decides what gets written. That is the one failure that must not be discovered by a
			// person. It is the mechanical form of this house's own rule about grepping a name
			// before writing it.
			var collisions = new List<string>();
			foreach (var (page, acts) in Catalogue())
			{
				var seen = new Dictionary<string, (string Act, string Phrase)>(StringComparer.Ordinal);
				foreach (var act in acts)
					foreach (var phrase in act.Phrases)
					{
						var stems = CrossBuy.BL.ArabicLexicon.Stems(phrase);
						if (stems.Length == 0) continue;
						var key = string.Join(" ", stems.OrderBy(s => s, StringComparer.Ordinal));

						// The same act saying a thing two ways is not a collision, it is a synonym.
						if (seen.TryGetValue(key, out var first) && first.Act != act.Key)
							collisions.Add($"{page}: «{first.Phrase}» ({first.Act}) and «{phrase}» ({act.Key}) both stem to [{key}]");
						else seen[key] = (act.Key, phrase);
					}
			}

			Assert.True(collisions.Count == 0,
				"Two acts on one screen are selected by the same stems, so which one runs is decided "
				+ "by catalogue order rather than by what was said: " + string.Join(" | ", collisions));
		}

		// ---- the catalogue, as the assistant sees it -------------------------------------------------

		/// <summary>Every act the product ships, grouped by the screen it belongs to.</summary>
		/// <remarks>
		/// GROUPED, BECAUSE AN ACT ONLY EVER COMPETES WITH ITS OWN SCREEN'S ACTS. ActionsAsync hands
		/// the matcher the acts of one page; measuring against all thirty-one at once would invent
		/// collisions that cannot happen and hide the ones that can.
		/// </remarks>
		private static Dictionary<string, List<ActNaming.Candidate>> Catalogue()
		{
			var by = new Dictionary<string, List<ActNaming.Candidate>>(StringComparer.OrdinalIgnoreCase);
			foreach (var a in PageAiInstances.All<IPageAction>())
			{
				if (!by.TryGetValue(a.Page, out var list)) by[a.Page] = list = new List<ActNaming.Candidate>();
				list.Add(ActNaming.Candidate.Of(a));
			}
			return by;
		}

		/// <summary>The acts open on the screen the wanted act lives on.</summary>
		private static List<ActNaming.Candidate> Open(
			Dictionary<string, List<ActNaming.Candidate>> catalogue, string wantedAct)
		{
			foreach (var page in catalogue.Values)
				if (page.Any(c => string.Equals(c.Key, wantedAct, StringComparison.Ordinal)))
					return page;
			return new List<ActNaming.Candidate>();
		}
	}
}
