using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// "IS THERE…?" IS A QUESTION, NOT AN ORDER (live 2026-12-30): «فيه سند قبض اتعمل النهارده؟» was offered as a new
	// receipt to prepare. Only a sentence that opens with the existential word and ends with a question mark counts.
	public class ActThereIsTests
	{
		[Theory]
		[InlineData("فيه سند قبض اتعمل النهارده؟", true)]
		[InlineData("عندي طلب إجازة معلّق؟", true)]
		[InlineData("هل يوجد قيد مسودة؟", true)]
		[InlineData("Is there a receipt today?", true)]
		[InlineData("do I have a pending leave request?", true)]
		[InlineData("any open invoices?", true)]
		[InlineData("فيه سند قبض اتعمل النهارده", false)]   // no question mark: left to the other gates
		[InlineData("اعمل سند قبض فيه 500؟", false)]       // «فيه» not at the front
		[InlineData("فيها إيه الفاتورة؟", false)]            // «فيها» is another word
		[InlineData("سجل طلب إجازة عندي؟", false)]
		[InlineData("anything new?", false)]
		public void Only_an_opening_is_there_with_a_question_mark_is_read_as_asking(string said, bool asks) =>
			Assert.Equal(asks, ActNaming.AsksWhetherThereIs(said));
	}
}
