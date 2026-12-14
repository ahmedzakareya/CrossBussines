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

		[Theory]
		[InlineData("أي فرع أكثر انشغالًا؟", DentalIndicatorsPage.Topic.Branches)]
		[InlineData("أي فرع فيه غياب أكثر؟", DentalIndicatorsPage.Topic.Branches)]
		[InlineData("which branch is busiest", DentalIndicatorsPage.Topic.Branches)]
		public void A_branch_word_ranks_branches(string text, DentalIndicatorsPage.Topic topic)
			=> Assert.Equal(topic, DentalIndicatorsPage.TopicOf(text));

		[Theory]
		[InlineData("أي فرع أكثر انشغالًا؟", DentalIndicatorsPage.BranchSort.Busy)]
		[InlineData("أي فرع فيه غياب أكثر؟", DentalIndicatorsPage.BranchSort.Missed)]
		[InlineData("which branch has the most missed visits", DentalIndicatorsPage.BranchSort.Missed)]
		[InlineData("which branch produced the most", DentalIndicatorsPage.BranchSort.Production)]
		public void The_ranking_follows_the_question(string text, DentalIndicatorsPage.BranchSort sort)
			=> Assert.Equal(sort, DentalIndicatorsPage.BranchSortOf(text));

		[Theory]
		[InlineData("ما الكراسي في فرع السالمية؟", true)]
		[InlineData("which chairs are in the Salmiya branch", true)]
		[InlineData("أي فرع كراسيه أكثر انشغالًا؟", false)]
		public void A_chairs_question_lists_the_chairs(string text, bool chairs)
			=> Assert.Equal(chairs, DentalIndicatorsPage.AsksChairsIn(text));

		private static readonly System.Collections.Generic.IReadOnlyList<CrossBuy.BL.Hospital.HospitalBranchOption> Branches = new[]
		{
			new CrossBuy.BL.Hospital.HospitalBranchOption(1, "فرع السالمية", "Salmiya Branch"),
			new CrossBuy.BL.Hospital.HospitalBranchOption(2, "فرع حولي", "Hawalli Branch"),
			new CrossBuy.BL.Hospital.HospitalBranchOption(3, "الفرع الرئيسي", "Main Branch"),
		};

		[Theory]
		[InlineData("ما الكراسي في فرع السالمية؟", 1)]
		[InlineData("كراسي فرع حولي", 2)]
		[InlineData("chairs in the Hawalli branch", 2)]
		[InlineData("ما الكراسي بالسالمية", 1)]
		public void The_branch_is_read_from_its_name(string text, int id)
			=> Assert.Equal(id, DentalIndicatorsPage.BranchNamed(text, Branches)?.Id);

		[Fact]
		public void The_word_branch_alone_names_no_branch()
			=> Assert.Null(DentalIndicatorsPage.BranchNamed("أي فرع أكثر انشغالًا؟", Branches));

		[Theory]
		[InlineData("ما الكراسي في فرع السالمية؟", true)]
		[InlineData("chairs in branch Salmiya", true)]
		[InlineData("أي فرع أكثر انشغالًا؟", false)]
		[InlineData("ما الكراسي في الفرع؟", false)]
		public void A_name_after_the_branch_word_is_noticed(string text, bool said)
			=> Assert.Equal(said, DentalIndicatorsPage.NamesSomeBranch(text));
	}
}
