using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// A SCREEN MUST CLAIM ITS OWN SENTENCES MORE STRONGLY THAN ANY OTHER SCREEN DOES.
	//
	// PageAssistant.AnswerAnywhereAsync does not ask the screen you are standing on first and stop
	// there. It asks whichever page's DECLARED SUBJECTS account for the most of the sentence, and the
	// screen in front of you only keeps the privilege when nobody outscores it. That ordering is
	// right — it is what stops the stock screen answering a question about sales — but it means a
	// page's `Subjects` list is not documentation. It is the bid that decides who answers.
	//
	// THE DEFECT THIS WAS WRITTEN FOR. The task-teams page declared ONE concept, «فريق», while its
	// AnswerAsync branched on four. Asked «أي فريق عنده مهام منتظرة لا يحملها أحد؟» on that very
	// screen, it lost the bid to a HOSPITAL page and the person was told about a care team and a
	// NEWS2 score. Nothing threw, nothing was logged, and the answer was a confident sentence about
	// the wrong subject — the exact failure this layer keeps re-learning.
	//
	// WHY IT IS WEIGHED AND NOT MATCHED. The ranking in PageAssistant.Claims uses ArabicLexicon.Weigh,
	// where a longer phrase outranks a shorter one. So declaring a single short word is not a weak
	// claim in the sense of "slightly behind" — it is beaten by ANY page declaring a longer phrase
	// that merely brushes the sentence. Asserting "my weight is above zero" would therefore pass on
	// the broken code; the comparison has to be against the rest of the product, which is what this
	// does.
	// =================================================================================================
	public class PageSubjectClaimTests
	{
		/// <summary>The same computation PageAssistant.Claims performs, over one page's declared subjects.</summary>
		private static int Claim(HashSet<string> said, IPageAi page)
		{
			int best = 0;
			foreach (var subject in page.Subjects)
				foreach (var phrase in AskVocabulary.Of(subject))
					best = Math.Max(best, ArabicLexicon.Weigh(said, phrase));
			return best;
		}

		public static IEnumerable<object[]> TeamSentences() => new[]
		{
			new object[] { "أي فريق عنده مهام منتظرة لا يحملها أحد؟" },
			new object[] { "مين في الفريق دلوقتي؟" },
			new object[] { "كل فريق بيوزع شغله إزاي؟" },
			new object[] { "فيه مهام في طابور الفريق مستنية حد ياخدها؟" },
		};

		[Theory]
		[MemberData(nameof(TeamSentences))]
		public void The_teams_screen_outbids_every_other_screen_on_its_own_questions(string question)
		{
			var pages = PageAiInstances.All<IPageAi>();
			Assert.NotEmpty(pages);

			var teams = pages.FirstOrDefault(p =>
				string.Equals(p.Page, "tasks.teams", StringComparison.OrdinalIgnoreCase));
			Assert.True(teams != null, "the task-teams assistant is not registered; the guard has no subject");

			var said = ArabicLexicon.Said(question);
			int mine = Claim(said, teams!);

			// STRICTLY GREATER, NOT "AT LEAST AS MUCH". A tie is decided by registration order, which
			// is not a fact about the question — that is precisely how the ward came to answer the
			// lab's questions. A tie is therefore a failure here, not a pass.
			var rivals = pages
				.Where(p => !string.Equals(p.Page, "tasks.teams", StringComparison.OrdinalIgnoreCase))
				.Select(p => (p.Page, Weight: Claim(said, p)))
				.Where(x => x.Weight >= mine)
				.OrderByDescending(x => x.Weight)
				.ToList();

			Assert.True(rivals.Count == 0,
				$"«{question}» is claimed at {mine} by tasks.teams but at least as strongly by: "
				+ string.Join(", ", rivals.Select(r => $"{r.Page}={r.Weight}")));
		}

		/// <summary>
		/// Every concept the page BRANCHES on is also a concept it DECLARES.
		/// </summary>
		/// <remarks>
		/// The bid and the behaviour have to describe the same screen. A page that answers about
		/// hand-out modes but does not say so in its subjects will be asked about them only when some
		/// other word in the sentence happens to carry it — which is luck, not design, and it is what
		/// went wrong above.
		/// </remarks>
		[Fact]
		public void The_teams_screen_declares_every_concept_it_answers_on()
		{
			var teams = PageAiInstances.All<IPageAi>().FirstOrDefault(p =>
				string.Equals(p.Page, "tasks.teams", StringComparison.OrdinalIgnoreCase));
			Assert.True(teams != null, "the task-teams assistant is not registered; the guard has no subject");

			var declared = new HashSet<string>(teams!.Subjects, StringComparer.Ordinal);
			foreach (var concept in new[]
			{
				AskVocabulary.TaskTeams,
				AskVocabulary.TaskWaiting,
				AskVocabulary.TaskHandout,
				AskVocabulary.TeamPeople,
			})
			{
				Assert.True(declared.Contains(concept),
					$"tasks.teams answers on '{concept}' but does not declare it as a subject");
				Assert.NotEmpty(AskVocabulary.Of(concept));
			}
		}
	}
}
