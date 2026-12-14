using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// The radiology assistant's pictures answer is reached only by a sentence about the pictures —
	/// never by the worklist's «تحت التصوير» (scanning), which shares the root of «صور».
	public class RadiologyImagesAnswerTests
	{
		[Theory]
		[InlineData("كم صورة في RAD-000010؟", true)]
		[InlineData("كام سلسلة DICOM في الطلب ده", true)]
		[InlineData("how many images does RAD-000010 have", true)]
		[InlineData("which exams have no pictures", true)]
		[InlineData("ابحث بالصور المرفقة", true)]
		[InlineData("كام واحد تحت التصوير؟", false)]
		[InlineData("كام أشعة مقطعية مفتوحة؟", false)]
		[InlineData("مين النتائج الحرجة؟", false)]
		public void Only_a_question_about_the_pictures_is_answered_with_them(string text, bool images)
			=> Assert.Equal(images, RadiologyPage.AsksImages(text));
	}
}
