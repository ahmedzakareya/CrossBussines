using System.Collections.Generic;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// The plan-terms answers (which sentences are about instalments or what is left) and the drug-identity answer
	/// (which sentences ask what a medicine is, and which record a brand name means, even with «ال» joined to it).
	public class DentalTermsAndDrugAssistantTests
	{
		[Theory]
		[InlineData("مين متأخر في الأقساط؟", true)]
		[InlineData("كم قسط على الخطة؟", true)]
		[InlineData("هل دفع العربون؟", true)]
		[InlineData("which plans are behind on instalments", true)]
		[InlineData("كم الخصم على خطة TP-2026-0005؟", false)]
		[InlineData("أي الأعمال لم يُصرف طقمها؟", false)]
		public void Instalment_words_are_about_terms(string text, bool asks)
			=> Assert.Equal(asks, DentalTerms.AsksInstalments(text));

		[Theory]
		[InlineData("كم باقي على خطة TP-2026-0005؟", true)]
		[InlineData("how much is left on TP-2026-0005", true)]
		[InlineData("ماذا يستخدم إجراء DEN-410؟", false)]
		public void Money_left_words_count_when_a_plan_is_named(string text, bool asks)
			=> Assert.Equal(asks, DentalTerms.AsksLeft(text));

		[Theory]
		[InlineData("ما المادة الفعالة في بنادول؟", true)]
		[InlineData("ايه الاسم العلمي للبنادول", true)]
		[InlineData("فيه بديل للأوجمنتين؟", true)]
		[InlineData("what is the active ingredient of Panadol", true)]
		[InlineData("كم روشتة تنتظر الصرف؟", false)]
		public void An_ingredient_question_is_recognised(string text, bool asks)
			=> Assert.Equal(asks, DrugIdentityAnswers.AsksIngredient(text));

		[Theory]
		[InlineData("فيه بديل للأموكسيسيلين؟", true)]
		[InlineData("is there an alternative to Augmentin", true)]
		[InlineData("ما المادة الفعالة في بنادول؟", false)]
		public void An_alternative_question_is_told_apart(string text, bool asks)
			=> Assert.Equal(asks, DrugIdentityAnswers.AsksAlternative(text));

		private static readonly IReadOnlyList<HospitalDrug> Drugs = new[]
		{
			new HospitalDrug { ID = 1, ItemId = 10, GenericName = "باراسيتامول", GenericNameEn = "paracetamol", BrandNames = "Panadol, Adol, بنادول" },
			new HospitalDrug { ID = 2, ItemId = 11, GenericName = "أموكسيسيلين", GenericNameEn = "amoxicillin" },
			new HospitalDrug { ID = 3, ItemId = 12, GenericName = "أموكسيسيلين وكلافولانات", GenericNameEn = "amoxicillin/clavulanate", BrandNames = "Augmentin" },
		};

		[Theory]
		[InlineData("ما المادة الفعالة في بنادول؟", 1)]
		[InlineData("ايه الاسم العلمي للبنادول", 1)]
		[InlineData("what is the active ingredient of Panadol", 1)]
		[InlineData("generic of augmentin", 3)]
		[InlineData("is there an alternative to amoxicillin/clavulanate", 3)]
		[InlineData("فيه بديل للأموكسيسيلين؟", 2)]          // the stored hamza, folded on both sides (live probe)
		public void A_brand_or_generic_name_finds_its_record(string text, int id)
			=> Assert.Equal(id, DrugIdentityAnswers.Named(text, Drugs)?.ID);

		[Fact]
		public void An_unknown_name_finds_nothing()
			=> Assert.Null(DrugIdentityAnswers.Named("ما المادة الفعالة في بروفين؟", Drugs));
	}
}

namespace CrossBuy.Tests
{
	/// The after-care act: which sentences speak of the care instructions, and which session a sentence names.
	public class DentalAfterCareAssistantTests
	{
		private static readonly System.Collections.Generic.IReadOnlyList<CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.Session> Sessions = new[]
		{
			new CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.Session(2, "DS-000002", 23, "أ", "A", "MRN-100023", null, new System.DateTime(2026, 11, 18), "Ready", new[] { "TP-2026-0007" }),
			new CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.Session(1, "DS-000001", 23, "أ", "A", "MRN-100023", null, new System.DateTime(2026, 11, 18), "Ready", new[] { "TP-2026-0007" }),
			new CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.Session(3, "DS-000003", 30, "ب", "B", "MRN-100030", null, new System.DateTime(2026, 12, 1), "NoPhone", System.Array.Empty<string>()),
		};

		[Xunit.Theory]
		[Xunit.InlineData("أبلغ المريض بتعليمات الجلسة DS-000002", true)]
		[Xunit.InlineData("send the care instructions", true)]
		[Xunit.InlineData("كم الخصم على الخطة؟", false)]
		public void Care_instruction_words_are_recognised(string text, bool asks)
			=> Xunit.Assert.Equal(asks, CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.AsksAfterCare(text));

		[Xunit.Theory]
		[Xunit.InlineData("ابعت التعليمات للجلسة DS-000002", new[] { 2 })]
		[Xunit.InlineData("send the instructions to mrn-100030", new[] { 3 })]
		[Xunit.InlineData("ارسل التعليمات لمريض الخطة TP-2026-0007", new[] { 2, 1 })]
		public void The_session_is_read_from_its_number_the_file_or_the_plan(string text, int[] ids)
			=> Xunit.Assert.Equal(ids, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(CrossBuy.BL.Platform.Ai.Pages.DentalAfterCare.Named(text, Sessions), s => s.Id)));
	}
}
