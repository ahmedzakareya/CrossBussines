using System;
using System.Collections.Generic;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// The recall-message assistant: what a message would do before it is sent (the same order the SMS queue tests
	/// it in), which patient a sentence names, when a sentence means everyone due, and that every refusal of the
	/// recall service is said in words.
	public class DentalRecallAssistantTests
	{
		[Theory]
		[InlineData(true, true, true, null, DentalRecallPage.Already)]
		[InlineData(false, true, true, "96550001234", DentalRecallPage.Off)]
		[InlineData(false, false, true, "96550001234", DentalRecallPage.OptedOut)]
		[InlineData(false, false, false, "12", DentalRecallPage.NoPhone)]
		[InlineData(false, false, false, null, DentalRecallPage.NoPhone)]
		public void A_message_that_cannot_go_says_why_in_the_queues_order(bool written, bool off, bool opted, string? phone, string expected)
			=> Assert.Equal(expected, DentalRecallPage.OutcomeOf(written, off, opted, phone));

		[Fact]
		public void A_valid_mobile_is_ready_when_nothing_else_stops_it()
		{
			var phone = "96550001234";
			Assert.NotNull(HospitalSmsRules.Phone(phone));
			Assert.Equal(DentalRecallPage.Ready, DentalRecallPage.OutcomeOf(false, false, false, phone));
		}

		private static readonly IReadOnlyList<DentalRecallPage.Due> Due = new[]
		{
			new DentalRecallPage.Due(1, 6, "سارة أحمد الشمري", "Sara Ahmed Alshammari", "MRN-100006", null, new DateTime(2026, 12, 1), "Overdue", 0, DentalRecallPage.Ready),
			new DentalRecallPage.Due(2, 8, "خالد سالم العتيبي", "Khaled Salem Alotaibi", "MRN-100008", null, new DateTime(2026, 12, 20), "NotDue", 1, DentalRecallPage.NoPhone),
			new DentalRecallPage.Due(3, 9, "سارة خالد المطيري", "Sara Khaled Almutairi", "MRN-100009", null, new DateTime(2026, 12, 5), "Overdue", 0, DentalRecallPage.Ready),
		};

		[Theory]
		[InlineData("ابعت رسالة الاستدعاء لـ MRN-100008", 2)]
		[InlineData("send the recall message to mrn 100006", 1)]
		[InlineData("أرسل رسالة الاستدعاء للمريض ١٠٠٠٠٩", 3)]
		[InlineData("ارسل رسالة الاستدعاء لسارة الشمري", 1)]
		[InlineData("send the recall message to Khaled Alotaibi", 2)]
		public void The_patient_is_read_from_the_file_number_or_two_words_of_the_name(string text, int recallId)
		{
			var hit = DentalRecallPage.PatientsNamed(text, Due);
			Assert.Single(hit);
			Assert.Equal(recallId, hit[0].RecallId);
		}

		[Theory]
		[InlineData("ارسل رسائل الاستدعاء للمستحقين")]
		[InlineData("أرسل رسالة الاستدعاء لسارة")]          // one word of a name two patients share is nobody
		[InlineData("send the recall message to MRN-100099")]
		public void No_single_patient_is_invented(string text)
			=> Assert.True(DentalRecallPage.PatientsNamed(text, Due).Count != 1);

		[Theory]
		[InlineData("ارسل رسائل الاستدعاء للمستحقين", true)]
		[InlineData("ابعت رسالة الاستدعاء للكل", true)]
		[InlineData("send the recall message to everyone due", true)]
		[InlineData("ارسل رسالة الاستدعاء لسارة الشمري", false)]
		public void Everyone_due_is_said_in_words(string text, bool all)
			=> Assert.Equal(all, DentalRecallMessageAction.SaysAll(text));

		[Theory]
		[InlineData("كم رسالة استدعاء اتبعتت؟", true)]
		[InlineData("how many recall messages were sent", true)]
		[InlineData("مين مستحق للاستدعاء ومش حاجز؟", false)]
		[InlineData("who is due for recall", false)]
		public void A_messages_question_is_told_from_a_due_question(string text, bool messages)
			=> Assert.Equal(messages, DentalRecallPage.AsksMessages(text));

		[Theory]
		[InlineData("forbidden")]
		[InlineData("not_found")]
		[InlineData(HospitalDentalRecallSmsRules.Already)]
		[InlineData(HospitalDentalRecallSmsRules.Off)]
		[InlineData(HospitalDentalRecallSmsRules.NotDue)]
		[InlineData("The patient asked for no messages")]
		[InlineData("No valid mobile number on the patient's file")]
		public void Every_refusal_of_the_recall_service_is_said_in_Arabic(string error)
		{
			var t = DentalRecallPage.Refusal(HospitalResult.Fail(error));
			Assert.NotEqual(error, t.Ar);
			Assert.Matches("[؀-ۿ]", t.Ar);
		}
	}
}
