using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// ASKING BACK IS A CLAIM THAT THE QUESTION HAD TWO READINGS.
	//
	// The owner asked one thing and was offered a choice between two unrelated others — «في نتائج
	// تحاليل حرجة محدش استلمها» أم «ما المهام المتأخرة» — in answer to a question about neither. It
	// was not a bad guess at a near-tie. It was the assistant not understanding AT ALL, and a second
	// code path turning that silence into a confident-looking question:
	//
	//   · The clarification runs on exactly one path — after EVERY resolver has declined. So its
	//     whole population is questions nothing understood.
	//   · It read the LOOSE matcher's ranked list, which that matcher produces ALONGSIDE its own
	//     refusal to choose. In a space where nothing is near the question, the two nearest things
	//     are near EACH OTHER — so "within 0.12 of one another" passed by construction.
	//   · Reproduced exactly: «ايه المتأخر في النتائج» scored tasks.overdue 0.379 against
	//     lab.critical 0.269 on the tfidf engine, with chosen = null. Gap 0.11, under the old 0.12.
	//
	// The evidence now has to be the person's OWN WORDS: only a literal matcher fills Literal, and
	// only Literal can build a clarification. These tests pin the carrying of that list, because the
	// threshold alone would not have stopped it — the old rule's numbers were being applied to the
	// wrong list, not applied too loosely.
	// =================================================================================================
	public sealed class AskClarificationEvidenceTests
	{
		/// A handler that exists only to be matched against. Nothing here answers anything.
		private sealed class Stub : IAskHandler
		{
			public Stub(string intent, params string[] keywords)
			{
				Intent = intent;
				Keywords = keywords;
			}
			public string Intent { get; }
			public string Module => "Test";
			public string Action => "read";
			public IReadOnlyCollection<string> Parameters => Array.Empty<string>();
			public AskText Description => AskText.Of(Intent, Intent);
			public IReadOnlyCollection<string> Keywords { get; }
			public AskText Example => AskText.Of(Intent, Intent);
			public Task<AskAnswer> AnswerAsync(AskRequest request, AskScope scope, CancellationToken ct = default)
				=> Task.FromResult(new AskAnswer());
		}

		/// A resolver that scores but will not choose — the shape the loose nearest-neighbour matcher
		/// returns, and the one whose list used to be mistaken for evidence.
		private sealed class DeclinesWithScores : IAskIntentResolver
		{
			private readonly AskIntentScore[] _ranked;
			public DeclinesWithScores(params AskIntentScore[] ranked) => _ranked = ranked;
			public string Engine => "loose";
			public Task<AskIntentChoice> ChooseAsync(string question, IReadOnlyList<IAskHandler> candidates,
				CancellationToken ct = default)
				=> Task.FromResult(AskIntentChoice.Nothing(Engine, _ranked));
		}

		private static readonly IReadOnlyList<IAskHandler> Catalogue = new IAskHandler[]
		{
			new Stub("lab.critical", "نتائج حرجة", "critical results"),
			new Stub("tasks.overdue", "المهام المتأخرة", "overdue tasks"),
		};

		// ---- the loose matcher's scores are NOT evidence about the sentence --------------------------

		[Fact]
		public void A_resolver_that_declines_contributes_no_literal_evidence()
		{
			var loose = new DeclinesWithScores(
				new AskIntentScore("tasks.overdue", 0.379),
				new AskIntentScore("lab.critical", 0.269));

			var choice = new ChainedIntentResolver(new[] { loose })
				.ChooseAsync("ايه المتأخر في النتائج", Catalogue).Result;

			// Its ranked list survives — a refusal that can still offer the nearest questions as
			// SUGGESTIONS is the difference between a dead end and a next step.
			Assert.Null(choice.Intent);
			Assert.Equal(2, choice.Ranked.Count);

			// But nothing in it may be read as "the person said two things". THIS is the assertion
			// the defect would have failed: the old code built a clarification out of exactly this.
			Assert.Empty(choice.LiteralScores);
		}

		[Fact]
		public void The_old_tie_test_passes_on_scores_that_carry_no_literal_evidence()
		{
			// The numbers measured from the running engine for the owner's own question. Kept here
			// so the record of WHY the rule changed cannot drift from the rule.
			const double overdue = 0.379, critical = 0.269;
			const double oldFloor = 0.20, oldGap = 0.12;

			var oldRuleFires = overdue >= oldFloor && critical >= oldFloor && (overdue - critical) <= oldGap;
			Assert.True(oldRuleFires, "the old rule really did fire on these scores — that is the defect");

			// And it fired on a list with no literal evidence behind it at all.
			var choice = new ChainedIntentResolver(new[]
			{
				new DeclinesWithScores(new AskIntentScore("tasks.overdue", overdue),
									   new AskIntentScore("lab.critical", critical)),
			}).ChooseAsync("ايه المتأخر في النتائج", Catalogue).Result;
			Assert.Empty(choice.LiteralScores);
		}

		// ---- the literal matcher's scores ARE evidence ------------------------------------------------

		[Fact]
		public void The_keyword_matcher_reports_what_it_matched_verbatim()
		{
			var choice = new KeywordIntentResolver()
				.ChooseAsync("ايه المهام المتأخرة", Catalogue).Result;

			Assert.Equal("tasks.overdue", choice.Intent);
			Assert.NotEmpty(choice.LiteralScores);
			Assert.Contains(choice.LiteralScores, s => s.Intent == "tasks.overdue");
		}

		[Fact]
		public void A_sentence_naming_two_catalogues_leaves_two_literal_scores()
		{
			var choice = new KeywordIntentResolver()
				.ChooseAsync("المهام المتأخرة و نتائج حرجة", Catalogue).Result;

			// THIS is what a real ambiguity looks like: both phrases are in the sentence, verbatim.
			// A clarification built on this is a question; one built on the list above is a guess.
			Assert.Equal(2, choice.LiteralScores.Count);
			Assert.All(choice.LiteralScores, s => Assert.True(s.Score > 0));
		}

		[Fact]
		public void The_chain_carries_literal_evidence_past_a_loose_resolver_that_declined()
		{
			// Chain order is capability-first: the loose matcher goes first and declines, and the
			// keyword matcher behind it is the one that actually recognised the words. The literal
			// list must survive that journey, or the fix would only work when the loose engine is off.
			var chain = new ChainedIntentResolver(new IAskIntentResolver[]
			{
				new DeclinesWithScores(new AskIntentScore("lab.critical", 0.31)),
				new KeywordIntentResolver(),
			});

			var choice = chain.ChooseAsync("المهام المتأخرة", Catalogue).Result;

			Assert.Equal("tasks.overdue", choice.Intent);
			Assert.Contains(choice.LiteralScores, s => s.Intent == "tasks.overdue");
		}

		[Fact]
		public void Nothing_literal_and_nothing_loose_is_simply_nothing()
		{
			var choice = new ChainedIntentResolver(new IAskIntentResolver[] { new KeywordIntentResolver() })
				.ChooseAsync("طيب وبعدين", Catalogue).Result;

			Assert.Null(choice.Intent);
			Assert.Empty(choice.LiteralScores);
		}
	}
}
