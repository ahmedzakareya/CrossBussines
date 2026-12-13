using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// The two gates added after the agent evaluation set found the matcher acting on sentences that
	// ask for nothing it can do: "can I…?" (ArabicAbility) and one verb carried across to another
	// module's object (ActObjects). Each refusal below was a planned act before the gate; each
	// acceptance is the polite or plain form of a real act that the gate must leave alone.
	public class ActGuardTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		[Theory]
		[InlineData("هو أنا أقدر ألغي موعد من هنا؟")]
		[InlineData("can I cancel an appointment from here?")]
		[InlineData("أرسل كشف حساب شركة النور بالبريد")]
		[InlineData("ابعت ايميل للمورد إن الشحنة اتأخرت")]
		public void Nothing_is_planned(string text) => Assert.Null(Reached(text));

		[Theory]
		[InlineData("اقفل فاتورة سالم", "billing.close")]
		[InlineData("ابعت ٢٠ علبة سكر للمخزن الرئيسي", "inventory.transfer")]
		[InlineData("can you cancel Salem's appointment today?", "appt.cancel")]
		[InlineData("ممكن تلغي ميعاد سالم النهارده؟", "appt.cancel")]
		[InlineData("هل يمكنك إلغاء موعد سالم اليوم؟", "appt.cancel")]
		[InlineData("لو سمحت حول ٢٠ علبة سكر للمخزن الرئيسي", "inventory.transfer")]
		[InlineData("done مهمة الغيار لسالم", "ward.task.done")]
		[InlineData("ممكن تحول ٢٠ علبة سكر للمخزن الرئيسي", "inventory.transfer")]
		[InlineData("ينفع تقفل فاتورة سالم؟", "billing.close")]
		// The month close was a gap these two pinned as "nothing planned"; it is an act now (acc.period.close).
		[InlineData("أقفل الفترة المحاسبية لشهر نوفمبر", "acc.period.close")]
		[InlineData("close the accounting period for November", "acc.period.close")]
		public void The_real_act_is_still_reached(string text, string act) => Assert.Equal(act, Reached(text));

		[Fact]
		public void Without_a_module_the_object_gate_asks_nothing()
		{
			// The gate is proven to be what refuses: the same catalogue with no module plans the
			// accounting-period sentence as a bill closing, exactly as before the gate existed.
			// The month-close act is left out: it now owns this sentence, and the point here is what the
			// GATE does to billing.close when no act fits.
			var bare = Everything.Where(c => c.Key != "acc.period.close").Select(c => new ActNaming.Candidate(c.Key, c.Phrases, null, c.Final)).ToList();
			var text = "أقفل الفترة المحاسبية لشهر نوفمبر";
			var named = ActNaming.Pick(text, bare);
			Assert.Equal("billing.close", ActNaming.IsAnInstruction(named, text) ? named.Key : null);
		}

		// ---- ArabicDialect: a dialect verb that OPENS the sentence is read with its Fusha twin ------

		[Theory]
		[InlineData("كنسل موعد ريم بكرة", "appt.cancel")]
		[InlineData("سكّر فاتورة ريم", "billing.close")]
		[InlineData("سوّ مهمة لمنى: ترتيب الأرشيف", "tasks.create")]
		[InlineData("غير ميعاد ريم للخميس", "appt.reschedule")]
		[InlineData("cancel عملية ريم", "theatre.cancel")]
		public void A_dialect_verb_reaches_its_act(string text, string act) => Assert.Equal(act, Reached(text));

		[Theory]
		// «سكر» INSIDE a sentence is sugar, not "close": only the head word is ever mapped.
		[InlineData("حول ١٠ علب سكر للفرع", "inventory.transfer")]
		[InlineData("ابعت ٥ كراتين سكر للمخزن الرئيسي", "inventory.transfer")]
		public void A_dialect_word_inside_the_sentence_is_left_alone(string text, string act) => Assert.Equal(act, Reached(text));

		[Fact]
		public void The_dialect_word_is_kept_beside_its_twin()
		{
			Assert.Equal("الغ كنسل موعد ريم", ArabicDialect.Read("كنسل موعد ريم"));
			Assert.Equal("حول ١٠ علب سكر", ArabicDialect.Read("حول ١٠ علب سكر"));
			Assert.Equal("غير ميعاد موعد ريم", ArabicDialect.Read("غير ميعاد ريم"));
		}

		[Theory]
		[InlineData("هو أنا أقدر ألغي موعد من هنا؟", true)]
		[InlineData("could we transfer stock between branches?", true)]
		[InlineData("is it possible to close a bill twice?", true)]
		[InlineData("ممكن تلغي موعد سالم؟", false)]
		[InlineData("can you cancel it", false)]
		// The dialect forms: a modal followed by a first-person verb, and the Gulf/Levantine "can I".
		[InlineData("هو أنا ينفع أصرف الروشتة من الشاشة دي؟", true)]
		[InlineData("أگدر أحول مخزون بين الفروع؟", true)]
		[InlineData("فيني ألغي الموعد من هون؟", true)]
		[InlineData("ينفع تلغي موعد سالم؟", false)]
		[InlineData("ينفع الحجز يتأجل؟", false)]
		public void Ability_is_first_person_only(string text, bool asked) => Assert.Equal(asked, ArabicAbility.Asked(text));

		[Theory]
		// A wish followed by a first-person verb is a request: the wish comes off, the verb leads.
		[InlineData("أبي أدفع لمؤسسة الواحة ٣٠٠ دينار", "ادفع")]
		[InlineData("عايزين نحوّل ١٠ كراتين للفرع", "احول")]
		[InlineData("I need to pay Blue Wave 900", "pay")]
		// Not a wish followed by a verb — left as typed.
		[InlineData("ابي دخل المستشفى امبارح", "ابي")]
		[InlineData("عايز نسخة من الفاتورة", "عايز")]
		[InlineData("مش عايز أدفع دلوقتي", "مش")]
		public void A_wish_before_a_first_person_verb_is_a_request(string text, string lead)
			=> Assert.Equal(lead, ArabicPoliteness.Strip(text).Split(' ')[0]);

		[Fact]
		public void A_final_act_from_another_screen_needs_more_than_one_word()
		{
			// One leading word that names an irreversible act: acted on where the act lives (the plan is
			// still shown and confirmed), refused when the sentence was said on another screen.
			var oneWord = new ActNaming.Named("dialysis.miss", "غاب", 1, 1, Leads: true, Final: true);
			Assert.True(ActNaming.IsAnInstruction(oneWord, "غاب سالم عن جلسة اليوم"));
			Assert.False(ActNaming.IsAnInstruction(oneWord, "غاب سالم عن جلسة اليوم", elsewhere: true));

			// Two words — the verb and what it acts on — pass on either route.
			var twoWords = new ActNaming.Named("dialysis.miss", "سجل غياب", 2, 2, Leads: true, Final: true);
			Assert.True(ActNaming.IsAnInstruction(twoWords, "سجل غياب سالم اليوم", elsewhere: true));

			// A correctable act is not held to it.
			var correctable = oneWord with { Final = false };
			Assert.True(ActNaming.IsAnInstruction(correctable, "غاب سالم عن جلسة اليوم", elsewhere: true));
		}
	}
}
