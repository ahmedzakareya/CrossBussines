using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// The dental kits assistant: which sentences are about kits, which procedure and which plan line a sentence
	/// names, and that every refusal of the kit service is said in words (none falls through as raw English).
	public class DentalKitAssistantTests
	{
		[Theory]
		[InlineData("أي الإجراءات المنجزة لم يُصرف طقمها؟", true)]
		[InlineData("فين الأطقم اللي ما اتصرفتش؟", true)]
		[InlineData("مستلزمات الأسنان ناقصة؟", true)]
		[InlineData("which done work has no kit issued", true)]
		[InlineData("كم خطة قُدمت هذا الشهر؟", false)]
		[InlineData("how many plans were accepted", false)]
		public void Only_a_kit_question_gets_the_kit_answer(string text, bool kit)
			=> Assert.Equal(kit, DentalPlansPage.AsksKit(text));

		private static readonly IReadOnlyList<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)> Procs = new[]
		{
			(41, "DEN-410", "حشوة كومبوزيت", "Composite filling", (int?)900),
			(42, "DEN-510", "علاج عصب", "Root canal", (int?)null),
			(44, "DEN-620", "خلع جراحي", "Surgical extraction", (int?)901),
			(45, "DEN-710", "طقم أسنان كامل", "Complete denture", (int?)null),
		};

		[Theory]
		[InlineData("ماذا يستخدم إجراء DEN-410؟", 41)]
		[InlineData("what does the root canal use", 42)]
		[InlineData("ايه مكونات طقم الحشوة كومبوزيت؟", 41)]
		[InlineData("طقم الخلع الجراحي فيه ايه؟", 44)]
		public void The_procedure_is_read_from_its_code_or_name(string text, int serviceId)
		{
			var hit = DentalPlansPage.ProceduresNamed(text, Procs);
			Assert.Single(hit);
			Assert.Equal(serviceId, hit[0].ServiceId);
		}

		[Theory]
		[InlineData("أي الأعمال المنجزة لم يُصرف طقمها؟")]
		[InlineData("which kits are not issued")]
		public void A_kit_word_alone_names_no_procedure(string text)
			=> Assert.Empty(DentalPlansPage.ProceduresNamed(text, Procs));

		private static DentalPlansPage.KitLine Line(int id, string plan, int? tooth) =>
			new(id, 1, plan, tooth, 41, "DEN-410", "حشوة", "Filling", "مريض", "Patient", "MRN-1", null, DateTime.UtcNow, 900);

		private static readonly IReadOnlyList<DentalPlansPage.KitLine> Lines = new[]
		{
			Line(1, "TP-2026-0001", 36), Line(9, "TP-2026-0001", null), Line(19, "TP-2026-0005", 16), Line(30, "TP-2026-0010", 21),
		};

		[Theory]
		[InlineData("اصرف طقم الخطة TP-2026-0001 سن 36", 1)]
		[InlineData("اصرف الطقم حق الخطة TP-2026-0005", 19)]
		[InlineData("issue the kit for plan tp 2026 0010", 30)]
		[InlineData("اصرف طقم TP-2026-0001 للسن ٣٦", 1)]
		public void The_line_is_read_from_the_plan_and_the_tooth(string text, int lineId)
		{
			var hit = DentalKitIssueAction.LinesNamed(text, Lines);
			Assert.Single(hit);
			Assert.Equal(lineId, hit[0].LineId);
		}

		[Fact]
		public void A_plan_with_two_waiting_lines_and_no_tooth_offers_both()
			=> Assert.Equal(new[] { 1, 9 }, DentalKitIssueAction.LinesNamed("اصرف طقم الخطة TP-2026-0001", Lines).Select(l => l.LineId).ToArray());

		[Theory]
		[InlineData("اصرف الطقم")]
		[InlineData("اصرف طقم TP-2026-0099")]
		public void No_line_is_invented(string text)
			=> Assert.Empty(DentalKitIssueAction.LinesNamed(text, Lines));

		[Fact]
		public void Every_refusal_is_said_in_arabic()
		{
			var refusals = new[]
			{
				HospitalResult.Fail(HospitalDentalKitRules.AlreadyIssued), HospitalResult.Fail(HospitalDentalKitRules.NotDone),
				HospitalResult.Fail(HospitalDentalKitRules.NoKit), HospitalResult.Fail(HospitalDentalKitRules.NoStore),
				HospitalResult.Fail(HospitalDentalKitRules.NoComponents), HospitalResult.Fail("forbidden"), HospitalResult.Fail("not_found"),
				HospitalResult.Fail(HospitalDentalKitService.NoTables),
				HospitalResult.Fail("Not enough {0} in the store: {1} of {2}", "Gloves", "0", "2"),
				HospitalResult.Fail("Map the cost-of-goods account of {0}'s inventory category first", "Gloves"),
			};
			foreach (var r in refusals)
			{
				var said = DentalPlansPage.Refusal(r);
				Assert.NotEqual(r.Error, said.Ar);
				Assert.DoesNotContain("{0}", said.Ar);
				Assert.Matches("[؀-ۿ]", said.Ar);
			}
			Assert.Contains("Gloves", DentalPlansPage.Refusal(refusals[8]).Ar);
		}
	}
}
