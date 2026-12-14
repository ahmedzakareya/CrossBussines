using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;
using T = CrossBuy.BL.Platform.Ai.Pages.DentalIndicatorsPage.Topic;

namespace CrossBuy.Tests
{
	/// The dental indicators assistant: which period a sentence names, and which indicator it asks for.
	public class DentalIndicatorsAssistantTests
	{
		[Theory]
		[InlineData("مين الطبيب الأعلى إنتاجًا هذا الشهر؟", 30)]
		[InlineData("نسبة الغياب آخر 3 شهور", 90)]
		[InlineData("انشغال الكراسي في الربع ده", 90)]
		[InlineData("الإنتاج في آخر ستة أشهر", 180)]
		[InlineData("قبول الخطط في نص السنة", 180)]
		[InlineData("إنتاج الأطباء هذه السنة", 365)]
		[InlineData("top dentist this year", 365)]
		[InlineData("no-show rate", 30)]
		public void The_period_is_read_from_the_sentence(string text, int days)
			=> Assert.Equal(days, DentalIndicatorsPage.PeriodSaid(text));

		[Theory]
		[InlineData("مين الطبيب الأعلى إنتاجًا؟", T.Dentists)]
		[InlineData("which dentist produced most", T.Dentists)]
		[InlineData("كم نسبة غياب المرضى؟", T.NoShow)]
		[InlineData("what is our no-show rate", T.NoShow)]
		[InlineData("قد إيه الكراسي مشغولة؟", T.Chairs)]
		[InlineData("how busy are the chairs", T.Chairs)]
		[InlineData("كم نسبة قبول الخطط؟", T.Acceptance)]
		[InlineData("كم استدعاء متأخر؟", T.Recall)]
		[InlineData("كم الإنتاج هذا الشهر؟", T.Money)]
		[InlineData("كيف حال العيادة؟", T.Summary)]
		public void The_indicator_is_read_from_the_sentence(string text, T topic)
			=> Assert.Equal(topic, DentalIndicatorsPage.TopicOf(text));
	}
}
