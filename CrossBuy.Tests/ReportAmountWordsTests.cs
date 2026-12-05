using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests
{
	// The amount in words («التفقيط») printed under an invoice's total. The grammar is what is being proved:
	// the counted noun's form by count, and 3–10 / 11–19 agreeing in gender AGAINST the noun.
	public class ReportAmountWordsTests
	{
		[Theory]
		[InlineData(42237, "EGP", "فقط اثنان وأربعون ألفًا ومئتان وسبعة وثلاثون جنيهًا مصريًا لا غير")]
		[InlineData(1, "EGP", "فقط جنيه مصري واحد لا غير")]
		[InlineData(2, "EGP", "فقط جنيهان مصريان لا غير")]
		[InlineData(5, "KWD", "فقط خمسة دنانير كويتية لا غير")]
		[InlineData(11, "KWD", "فقط أحد عشر دينارًا كويتيًا لا غير")]
		[InlineData(100, "EGP", "فقط مئة جنيه مصري لا غير")]
		[InlineData(3000, "SAR", "فقط ثلاثة آلاف ريال سعودي لا غير")]
		[InlineData(1000000, "USD", "فقط مليون دولار أمريكي لا غير")]
		public void Arabic_whole_amounts(long amount, string currency, string expected)
			=> Assert.Equal(expected, ReportAmountWords.Of(amount, currency, arabic: true));

		[Fact]
		public void Arabic_fraction_uses_the_currency_scale_and_gender()
		{
			// pounds and piastres (masculine, 100)
			Assert.Equal("فقط خمسة جنيهات مصرية وخمسون قرشًا لا غير", ReportAmountWords.Of(5.50m, "EGP", true));
			// dinars and fils (1000)
			Assert.Equal("فقط دينار كويتي واحد ومئتان وخمسون فلسًا لا غير", ReportAmountWords.Of(1.250m, "KWD", true));
			// halala is FEMININE: ثلاث هللات, not ثلاثة
			Assert.Equal("فقط ريالان سعوديان وثلاث هللات لا غير", ReportAmountWords.Of(2.03m, "SAR", true));
		}

		[Fact]
		public void English_reads_as_a_cheque()
		{
			Assert.Equal("Forty-two thousand two hundred thirty-seven Egyptian pounds only", ReportAmountWords.Of(42237m, "EGP", false));
			Assert.Equal("One Kuwaiti dinar and two hundred fifty fils only", ReportAmountWords.Of(1.250m, "KWD", false));
		}

		[Fact]
		public void Unknown_currency_prints_the_number_alone_and_null_prints_nothing()
		{
			Assert.Equal("فقط سبعة لا غير", ReportAmountWords.Of(7m, null, true));
			Assert.Equal("", ReportAmountWords.Of(null, "EGP", true));
			Assert.False(ReportAmountWords.Known("XYZ"));
			Assert.True(ReportAmountWords.Known("kwd"));
		}
	}
}
