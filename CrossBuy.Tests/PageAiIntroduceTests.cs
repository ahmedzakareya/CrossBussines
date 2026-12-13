using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	/// «ما هذه الشاشة؟» on the task screen was answered with accounting journal entries. A question
	/// about the screen itself is answered by the screen; a question that carries a subject is not.
	public class PageAiIntroduceTests
	{
		[Theory]
		[InlineData("ما هذه الشاشة ؟")]
		[InlineData("ما هذه الشاشة؟")]
		[InlineData("ماهي هذه الشاشة")]
		[InlineData("ايه الشاشة دي")]
		[InlineData("الشاشة دي بتعمل ايه؟")]
		[InlineData("ما وظيفة هذه الصفحة")]
		[InlineData("اشرح لي هذه الشاشة")]
		[InlineData("ماذا تعرض هذه الشاشة؟")]
		[InlineData("what is this screen?")]
		[InlineData("What does this page do")]
		public void A_question_about_the_screen_itself_is_recognised(string q)
			=> Assert.True(PageAssistant.AsksWhatThisScreenIs(q));

		[Theory]
		[InlineData("في الشاشة دي مهام متأخرة؟")]
		[InlineData("ما المهام المتأخرة")]
		[InlineData("قيود تستحق مراجعة")]
		[InlineData("ما هذه")]
		[InlineData("انقل الصفقة إلى التأهيل")]
		[InlineData("")]
		public void A_sentence_with_a_subject_is_not(string q)
			=> Assert.False(PageAssistant.AsksWhatThisScreenIs(q));
	}
}
