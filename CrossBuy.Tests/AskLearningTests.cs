using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE RED LINE, STATED SO IT CAN FAIL.
	//
	// The assistant now learns from being wrong: a sentence it did not understand, followed minutes
	// later by that same job getting done, is evidence about what the sentence meant. The whole of
	// what makes that safe is a single asymmetry —
	//
	//     a wording for a QUESTION may come into force on its own;
	//     a wording for an ACT, which writes, never may, at any count, by any path.
	//
	// That sentence is written in three comments and one method. A comment cannot fail a build, and
	// the one defect this layer keeps re-finding is a true statement about a smaller subject than
	// anybody was asking about. So the rule is asserted here against a store that has been fed far
	// MORE evidence than the question side ever needs — fifty sightings across ten visits — because
	// "not yet enough" and "never" look identical at three.
	// =================================================================================================
	public sealed class AskLearningTests : IDisposable
	{
		private readonly string _dir;

		public AskLearningTests()
		{
			_dir = Path.Combine(Path.GetTempPath(), "cb-learn-" + Guid.NewGuid().ToString("N")[..8]);
			Directory.CreateDirectory(_dir);
		}

		public void Dispose()
		{
			try { Directory.Delete(_dir, recursive: true); } catch { }
		}

		/// <summary>A store writing into this test's own folder, with a controllable visit and clock.</summary>
		private AskLearning Store(FakeVisit visit, IServiceScopeFactory? acts = null)
		{
			var config = new ConfigurationBuilder()
				.AddInMemoryCollection(new Dictionary<string, string?>
				{
					[AskLearning.DirectoryKey] = _dir,
					[AskLearning.EnabledKey] = "true",
				})
				.Build();
			return new AskLearning(config, visit, null, acts);
		}

		/// <summary>One browsing visit. The trail is derived from the connection, so this changes it.</summary>
		private sealed class FakeVisit : IHttpContextAccessor
		{
			private readonly DefaultHttpContext _ctx = new();
			public FakeVisit(string id) { _ctx.Connection.Id = id; }
			public HttpContext? HttpContext { get => _ctx; set { } }
		}

		/// <summary>Somebody is refused, and then gets the job done. One lesson.</summary>
		private static void RefusedThenDid(AskLearning store, string page, string said, string target, LessonKind kind)
		{
			store.Refused(page, said, AskRefusal.NotUnderstood);
			store.Did(page, target, kind);
		}

		// -------------------------------------------------------------------------------------------

		[Fact]
		public void The_red_line_is_one_expression_and_it_says_no()
		{
			Assert.True(AskLearning.MayComeIntoForceWithoutAPerson(LessonKind.Ask));
			Assert.False(AskLearning.MayComeIntoForceWithoutAPerson(LessonKind.Act));
		}

		[Fact]
		public void A_wording_for_an_act_never_comes_into_force_on_its_own()
		{
			// Ten different visits, five times each — far past anything the question side asks for.
			for (var visit = 0; visit < 10; visit++)
			{
				var store = Store(new FakeVisit("visit-" + visit));
				for (var i = 0; i < 5; i++)
					RefusedThenDid(store, "inventory.stock", "اعمللي تحويل مخزني", "inventory.transfer", LessonKind.Act);
			}

			var read = Store(new FakeVisit("reader"));
			var learned = read.Candidates().Single();

			Assert.Equal(50, learned.Count);
			Assert.Equal(10, learned.Trails);
			Assert.Equal(LessonState.AwaitingReview, learned.State);

			// AND THE MATCHER IS HANDED NOTHING. The state is the bookkeeping; this is the fact.
			Assert.Empty(read.PhrasesFor("inventory.transfer"));
		}

		[Fact]
		public void A_question_s_wording_that_also_says_what_an_act_says_waits_for_a_person()
		{
			// THE ONE HOLE THE RED LINE DOES NOT COVER, and it is not about what the phrase does.
			//
			// An act's wording never comes into force on a count — that rule is intact and tested
			// above. But a QUESTION's wording does, and if its words also say what an act says,
			// bringing it into force moves the line between asking and doing for everybody,
			// permanently, with nobody holding that act's authority having looked at it. Nothing
			// was promoted FOR the act; something was promoted BESIDE it, which is the same
			// boundary moved from the other side.
			//
			// «افتح ملف» is the registering act's own wording, and this product has already shipped
			// the mirror-image defect once: a sentence saying «افتح ملف…» was read as a question
			// and answered with eighty-two open bills.
			var acts = Catalogue();

			var one = Store(new FakeVisit("visit-a"), acts);
			RefusedThenDid(one, "hospital.frontdesk", "افتح ملف المريض", "hospital.frontdesk", LessonKind.Ask);
			RefusedThenDid(one, "hospital.frontdesk", "افتح ملف المريض", "hospital.frontdesk", LessonKind.Ask);
			var two = Store(new FakeVisit("visit-b"), acts);
			RefusedThenDid(two, "hospital.frontdesk", "افتح ملف المريض", "hospital.frontdesk", LessonKind.Ask);

			// Enough sightings, enough visits — and still not in force.
			var read = Store(new FakeVisit("reader"), acts);
			var learned = read.Candidates().Single();
			Assert.Equal(3, learned.Count);
			Assert.Equal(2, learned.Trails);
			Assert.Equal(LessonState.AwaitingReview, learned.State);

			// THE STATE IS BOOKKEEPING; THIS IS THE FACT. The matcher is handed nothing.
			Assert.Empty(read.PhrasesFor("hospital.frontdesk"));
		}

		[Fact]
		public void The_act_check_does_not_hold_back_an_ordinary_question()
		{
			// PROVED BY THE PAIR, not by one half. A guard that held everything back would pass the
			// test above while destroying the learning layer, so the same catalogue is used here
			// with a wording that says nothing any act says, and it must still come into force.
			var acts = Catalogue();
			var one = Store(new FakeVisit("visit-a"), acts);
			RefusedThenDid(one, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);
			RefusedThenDid(one, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);
			var two = Store(new FakeVisit("visit-b"), acts);
			RefusedThenDid(two, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);

			var read = Store(new FakeVisit("reader"), acts);
			Assert.Equal(LessonState.InForce, read.Candidates().Single().State);
			Assert.Contains("مين جه النهارده", read.PhrasesFor("hospital.frontdesk"));
		}

		/// <summary>Every act the product really ships, as the learning layer reads them.</summary>
		/// <remarks>
		/// THE REAL CATALOGUE, not two invented acts. The check exists to stop a learned phrase
		/// colliding with wording this product actually declares, so a test against a stub would
		/// prove the mechanism and nothing about the product.
		/// </remarks>
		private static IServiceScopeFactory Catalogue()
		{
			var services = new ServiceCollection();
			foreach (var act in PageAiInstances.All<IPageAction>())
				services.AddScoped(_ => act);
			return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
		}

		[Fact]
		public void A_wording_for_a_question_comes_into_force_once_it_repeats_across_visits()
		{
			var one = Store(new FakeVisit("visit-a"));
			RefusedThenDid(one, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);
			RefusedThenDid(one, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);

			var two = Store(new FakeVisit("visit-b"));
			RefusedThenDid(two, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);

			var read = Store(new FakeVisit("reader"));
			var learned = read.Candidates().Single();
			Assert.Equal(LessonState.InForce, learned.State);
			Assert.Contains("مين جه النهارده", read.PhrasesFor("hospital.frontdesk"));
		}

		[Fact]
		public void One_person_saying_it_three_times_is_not_three_people_saying_it()
		{
			var store = Store(new FakeVisit("the-only-visit"));
			for (var i = 0; i < 6; i++)
				RefusedThenDid(store, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);

			var learned = store.Candidates().Single();
			Assert.Equal(6, learned.Count);
			Assert.Equal(1, learned.Trails);
			// Six sightings, one opinion. Retrying is the situation this store is built OUT of, and
			// the last thing that should count as agreement with itself.
			Assert.Equal(LessonState.Learning, learned.State);
			Assert.Empty(store.PhrasesFor("hospital.frontdesk"));
		}

		[Fact]
		public void A_refusal_nobody_followed_up_teaches_nothing()
		{
			var store = Store(new FakeVisit("visit-a"));
			store.Refused("hospital.frontdesk", "اعمل حاجة", AskRefusal.NotUnderstood);
			Assert.Empty(store.Candidates());
		}

		[Fact]
		public void Work_done_with_nothing_refused_before_it_teaches_nothing()
		{
			var store = Store(new FakeVisit("visit-a"));
			store.Did("inventory.stock", "inventory.transfer", LessonKind.Act);
			Assert.Empty(store.Candidates());
		}

		[Fact]
		public void A_refusal_stops_being_evidence_once_the_window_has_passed()
		{
			var store = Store(new FakeVisit("visit-a"));
			var t0 = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
			store.UtcNow = () => t0;
			store.Refused("inventory.stock", "اعمللي تحويل", AskRefusal.NotUnderstood);

			// One minute past the window. The job got done, but not because of that sentence.
			store.UtcNow = () => t0 + AskLearning.PairWithin + TimeSpan.FromMinutes(1);
			store.Did("inventory.stock", "inventory.transfer", LessonKind.Act);

			Assert.Empty(store.Candidates());
		}

		[Fact]
		public void A_refusal_for_want_of_permission_is_never_a_lesson()
		{
			var store = Store(new FakeVisit("visit-a"));
			// Refused because they may not, not because nothing was understood. Them then getting
			// the work done another way says nothing about the words, and teaching from it would
			// teach the assistant to recognise sentences it must still refuse.
			store.Refused("hospital.pharmacy", "اصرف الدوا ده", AskRefusal.NotPermitted);
			store.Refused("hospital.pharmacy", "اصرف الدوا ده", AskRefusal.NoCompany);
			store.Refused("hospital.pharmacy", "اصرف الدوا ده", AskRefusal.NoData);
			store.Did("hospital.pharmacy", "pharmacy.dispense", LessonKind.Act);

			Assert.Empty(store.Candidates());
		}

		[Fact]
		public void The_wording_learned_is_the_last_one_said_before_it_worked()
		{
			var store = Store(new FakeVisit("visit-a"));
			store.Refused("inventory.stock", "ابعت بضاعة", AskRefusal.NotUnderstood);
			store.Refused("inventory.stock", "نقل من مخزن لمخزن", AskRefusal.NotUnderstood);
			store.Did("inventory.stock", "inventory.transfer", LessonKind.Act);

			// ONE lesson, not two. Pairing every unanswered sentence in the window with one success
			// would teach three lessons from one piece of evidence, and two of them about something
			// else.
			var learned = Assert.Single(store.Candidates());
			Assert.Equal("نقل من مخزن لمخزن", learned.Phrase);
		}

		[Fact]
		public void A_person_who_holds_the_act_can_bring_a_wording_into_force_and_take_it_back()
		{
			var store = Store(new FakeVisit("visit-a"));
			RefusedThenDid(store, "inventory.stock", "اعمللي تحويل مخزني", "inventory.transfer", LessonKind.Act);
			var waiting = store.Candidates().Single();
			Assert.Equal(LessonState.AwaitingReview, waiting.State);

			Assert.True(store.Decide(waiting.Normalised, waiting.Target, approve: true, by: "hr-7"));
			var approved = store.Candidates().Single();
			Assert.Equal(LessonState.Approved, approved.State);
			Assert.Equal("hr-7", approved.DecidedBy);
			Assert.Contains("اعمللي تحويل مخزني", store.PhrasesFor("inventory.transfer"));

			// Taking it back is a second verdict appended, not an edit of the first.
			Assert.True(store.Decide(waiting.Normalised, waiting.Target, approve: false, by: "hr-7"));
			Assert.Equal(LessonState.Withdrawn, store.Candidates().Single().State);
			Assert.Empty(store.PhrasesFor("inventory.transfer"));
		}

		[Fact]
		public void A_withdrawn_question_wording_stays_withdrawn_however_often_it_repeats()
		{
			// The person's verdict outranks the counting, in both directions. Otherwise withdrawing
			// a wrong phrase would last only until the next three people said it.
			var a = Store(new FakeVisit("visit-a"));
			RefusedThenDid(a, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);
			var seen = a.Candidates().Single();
			a.Decide(seen.Normalised, seen.Target, approve: false, by: "ops-1");

			foreach (var visit in new[] { "visit-b", "visit-c", "visit-d" })
			{
				var s = Store(new FakeVisit(visit));
				RefusedThenDid(s, "hospital.frontdesk", "مين جه النهارده", "hospital.frontdesk", LessonKind.Ask);
			}

			var read = Store(new FakeVisit("reader"));
			var learned = read.Candidates().Single();
			Assert.True(learned.Count >= AskLearning.MinSightings);
			Assert.True(learned.Trails >= AskLearning.MinTrails);
			Assert.Equal(LessonState.Withdrawn, learned.State);
			Assert.Empty(read.PhrasesFor("hospital.frontdesk"));
		}

		[Fact]
		public void A_wording_in_force_names_its_screen_and_that_is_what_changes_an_answer()
		{
			foreach (var visit in new[] { "visit-a", "visit-b", "visit-c" })
			{
				var s = Store(new FakeVisit(visit));
				RefusedThenDid(s, "hospital.frontdesk", "خد المريض ده من الدور", "hospital.frontdesk", LessonKind.Ask);
			}

			var read = Store(new FakeVisit("reader"));
			Assert.Equal(LessonState.InForce, read.Candidates().Single().State);

			// The sentence now names a screen. This is the whole point: without it a learned
			// wording only reorders screens that were going to be asked anyway.
			Assert.Equal("hospital.frontdesk", read.ScreenFor("خد المريض ده من الدور"));
			// The same wording inside a longer sentence still names it: the weigher asks whether
			// the learned phrase is IN what was said, not whether the two are the same string.
			// (It is not a paraphraser — «ممكن تاخد» shares no stem with «خد» and reaches nothing.
			// Learning adds wordings; it does not invent the ones nobody has said yet.)
			Assert.Equal("hospital.frontdesk", read.ScreenFor("خد المريض ده من الدور لو سمحت"));
			Assert.Null(read.ScreenFor("كام فاتورة اتسجلت امبارح"));
		}

		[Fact]
		public void An_approved_act_wording_still_names_no_screen()
		{
			var store = Store(new FakeVisit("visit-a"));
			RefusedThenDid(store, "hospital.frontdesk", "اعمل كارنيه للمريض ده",
				"hospital.patient.register", LessonKind.Act);
			var waiting = store.Candidates().Single();
			store.Decide(waiting.Normalised, waiting.Target, approve: true, by: "desk-1");

			// Approved, in force for the PLANNER — and still unreachable through the path that
			// answers questions, because that path hands a sentence to a screen and this wording
			// is an instruction. The two doors stay separate even after a person opened one.
			Assert.Contains("اعمل كارنيه للمريض ده", store.PhrasesFor("hospital.patient.register"));
			Assert.Null(store.ScreenFor("اعمل كارنيه للمريض ده"));
		}

		[Fact]
		public void Nothing_at_all_is_in_force_before_anything_is_learned()
		{
			var store = Store(new FakeVisit("visit-a"));
			Assert.Empty(store.Candidates());
			Assert.Empty(store.PhrasesFor("inventory.transfer"));
			Assert.Empty(store.PhrasesFor(""));
			Assert.Null(store.ScreenFor("مين مستني"));
			Assert.Null(store.ScreenFor(""));
		}
	}
}
