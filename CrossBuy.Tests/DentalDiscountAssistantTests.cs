using System;
using System.Collections.Generic;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// The plan-discount assistant: which sentences are about a discount, which plan a sentence names, the reason a
	/// refusal gives, and that every refusal of the discount service is said in words.
	public class DentalDiscountAssistantTests
	{
		[Theory]
		[InlineData("كم طلب خصم ينتظر الموافقة؟", true)]
		[InlineData("فيه خصومات معلقة؟", true)]
		[InlineData("which discounts are waiting", true)]
		[InlineData("كم خطة قُدمت هذا الشهر؟", false)]
		[InlineData("أي الأعمال لم يُصرف طقمها؟", false)]
		public void Only_a_discount_question_gets_the_discount_answer(string text, bool asks)
			=> Assert.Equal(asks, DentalDiscounts.AsksDiscount(text));

		private static readonly IReadOnlyList<DentalDiscounts.PlanRef> Plans = new[]
		{
			new DentalDiscounts.PlanRef(1, "TP-2026-0001", "أ", "A", "MRN-1", null, null, null),
			new DentalDiscounts.PlanRef(5, "TP-2026-0005", "ب", "B", "MRN-5", null, null, 5m),
			new DentalDiscounts.PlanRef(10, "TP-2026-0010", "ج", "C", "MRN-10", null, null, null),
		};

		[Theory]
		[InlineData("كم الخصم على خطة TP-2026-0005؟", 5)]
		[InlineData("وافق على خصم tp 2026 0010", 10)]
		[InlineData("discount on TP-2026-0001", 1)]
		public void The_plan_is_read_from_its_number(string text, int id)
			=> Assert.Equal(id, DentalDiscounts.PlanNamed(text, Plans)?.Id);

		[Theory]
		[InlineData("كم طلب خصم ينتظر؟")]
		[InlineData("خصم الخطة TP-2026-0099")]
		public void No_plan_is_invented(string text)
			=> Assert.Null(DentalDiscounts.PlanNamed(text, Plans));

		[Theory]
		[InlineData("ارفض خصم الخطة TP-2026-0005 لأن النسبة كبيرة", "النسبة كبيرة")]
		[InlineData("ارفض الخصم بتاع TP-2026-0005 عشان مش مبرر", "مش مبرر")]
		[InlineData("reject the discount on plan TP-2026-0005 because it is too high.", "it is too high")]
		[InlineData("ارفض خصم الخطة TP-2026-0005", null)]
		[InlineData("ارفض خصم الخطة TP-2026-0005 لأن _p12", null)]
		public void The_refusal_reason_is_what_follows_because(string text, string? reason)
			=> Assert.Equal(reason, DentalDiscounts.ReasonGiven(text));

		[Fact]
		public void Every_refusal_is_said_in_arabic()
		{
			foreach (var e in new[] { HospitalDentalDiscountRules.SameApprover, "This discount is already decided", "Say why the discount is refused", "A text is too long", "forbidden", "not_found" })
			{
				var said = DentalDiscounts.Refusal(HospitalResult.Fail(e));
				Assert.NotEqual(e, said.Ar);
				Assert.Matches("[؀-ۿ]", said.Ar);
			}
		}
	}
}
