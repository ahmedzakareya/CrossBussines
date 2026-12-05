using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// The design assistant's RULES: a request in the author's own words maps to one command. Many phrasings per
	// command, because one sentence proves nothing in Arabic (clitics, the article, spellings of alef and taa).
	public class ReportStudioAssistantTests
	{
		[Theory]
		[InlineData("حوّله لكشف حساب", "look", "statement")]
		[InlineData("اعمل كشف الحساب", "look", "statement")]
		[InlineData("اجعله فاتورة", "look", "invoice")]
		[InlineData("حوله لفاتوره", "look", "invoice")]
		[InlineData("أريد إيصال حراري", "look", "receipt")]
		[InlineData("مستند طبي", "look", "medical")]
		[InlineData("اجعل الصفحة بالعرض", "landscape", null)]
		[InlineData("الصفحة افقي", "landscape", null)]
		[InlineData("رجّعها بالطول", "portrait", null)]
		[InlineData("كبّر العنوان", "title-bigger", null)]
		[InlineData("وكبر العنوان شوية", "title-bigger", null)]
		[InlineData("صغر الخط", "font-smaller", null)]
		[InlineData("أضف المبلغ بالحروف", "add-words", null)]
		[InlineData("عايز التفقيط", "add-words", null)]
		[InlineData("أضف الشعار", "add-logo", "company")]
		[InlineData("أضف شعار الفرع", "add-logo", "branch")]
		[InlineData("احذف الشعار", "remove-logo", null)]
		[InlineData("أضف رقم الصفحة", "add-page", null)]
		[InlineData("مكان للتوقيع والختم", "add-signature", null)]
		[InlineData("صفوف متناوبة", "striped", "on")]
		[InlineData("العناوين باللغتين", "bilingual", "on")]
		[InlineData("راجع التصميم", "review", null)]
		[InlineData("make the page landscape", "landscape", null)]
		[InlineData("add the amount in words", "add-words", null)]
		public void Recognises_the_request(string text, string intent, string? arg)
		{
			var r = ReportStudioAssistant.Match(text);
			Assert.NotNull(r);
			Assert.Equal(intent, r!.Intent);
			Assert.Equal(arg, r.Arg);
		}

		[Theory]
		[InlineData("ما هو الطقس اليوم")]
		[InlineData("كم عدد الموظفين")]
		[InlineData("")]
		public void Refuses_what_is_not_a_design_command(string text)
			=> Assert.Null(ReportStudioAssistant.Match(text));

		[Fact]
		public void Help_lists_what_it_can_do()
		{
			var r = ReportStudioAssistant.Match("ماذا تستطيع أن تفعل؟");
			Assert.NotNull(r);
			Assert.Equal("help", r!.Intent);
			Assert.Contains("كشف حساب", r.ReplyAr);
		}
	}
}
