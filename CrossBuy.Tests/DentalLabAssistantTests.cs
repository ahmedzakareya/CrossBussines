using System;
using System.Collections.Generic;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// The dental lab assistant: which sentences are about billing, which case a sentence names, and that the
	/// billing rule's refusals are all said in words (none falls through as the raw English constant).
	public class DentalLabAssistantTests
	{
		[Theory]
		[InlineData("كم ندين للمعامل؟", true)]
		[InlineData("أي الحالات لم تُفوتر؟", true)]
		[InlineData("ما رقم فاتورة المورد؟", true)]
		[InlineData("how much do we owe the labs", true)]
		[InlineData("which cases are unbilled", true)]
		[InlineData("ايه الحالات المتأخرة؟", false)]
		[InlineData("كم حالة عند المعمل؟", false)]
		[InlineData("which fits are at risk", false)]
		public void Only_a_billing_question_gets_the_billing_answer(string text, bool billing)
			=> Assert.Equal(billing, DentalLabPage.AsksBilling(text));

		private static HospitalLabCaseRow Row(int id, string no) =>
			new(new HospitalDentalLabCase { ID = id, CaseNo = no, CaseType = "Crown", Stage = HospitalLabCaseStage.Received },
				"مريض", "Patient", "MRN-1", null, "معمل", "Lab", null, false);

		private static readonly IReadOnlyList<HospitalLabCaseRow> Cases = new[] { Row(1, "LC-0001"), Row(8, "LC-0008"), Row(10, "LC-0010") };

		[Theory]
		[InlineData("ما رقم فاتورة LC-0008؟", 8)]
		[InlineData("فوتر حالة المعمل lc 0010", 10)]
		[InlineData("الحالة ٨ اتفوترت؟", 8)]
		[InlineData("lab case 1 status", 1)]
		[InlineData("فوتر LC-0010 من فضلك", 10)]
		public void The_case_is_read_from_its_number(string text, int id)
			=> Assert.Equal(id, DentalLabPage.CaseNamed(text, Cases)?.Case.ID);

		[Theory]
		[InlineData("كم ندين للمعامل؟", true)]
		[InlineData("أي الحالات لم تُفوتر؟", true)]
		[InlineData("which lab cases are unbilled", true)]
		[InlineData("كم المستحق على المرضى؟", false)]
		[InlineData("الفواتير المفتوحة", false)]
		[InlineData("ايه الحالات المتأخرة؟", false)]
		public void A_billing_answer_needs_the_lab_in_the_sentence(string text, bool lab)
			=> Assert.Equal(lab, DentalLabPage.AsksLabBilling(text));

		[Theory]
		[InlineData("الحالة 3 في الطوارئ")]
		[InlineData("case 8 triage")]
		[InlineData("كم ندين للمعامل؟")]
		[InlineData("عندي 3 حالات متأخرة")]
		[InlineData("LC-0099")]
		public void No_case_is_invented(string text) => Assert.Null(DentalLabPage.CaseNamed(text, Cases));

		[Theory]
		[InlineData(HospitalDentalLabBillingRules.AlreadyBilled)]
		[InlineData(HospitalDentalLabBillingRules.NotReceived)]
		[InlineData(HospitalDentalLabBillingRules.NoCost)]
		[InlineData(HospitalDentalLabBillingRules.NoSupplier)]
		[InlineData(HospitalDentalLabBillingRules.NoAccount)]
		public void Every_refusal_is_said_in_arabic(string why)
		{
			var t = DentalLabPage.Refusal(why);
			Assert.NotEqual(why, t.Ar);
			Assert.NotEqual(why, t.En);
		}
	}
}
