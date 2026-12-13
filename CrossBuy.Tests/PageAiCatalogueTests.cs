using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE CATALOGUE ITSELF — the mistakes that make an act UNREACHABLE and break nothing.
	//
	// Every failure this file looks for is silent. An act whose Page names a screen no IPageAi serves
	// is never offered and never refused; it simply does not exist, and the only way anybody finds
	// out is by typing the sentence and being told the assistant did not understand. The same is true
	// of two acts sharing a Key, of an empty Keywords list, and of an Action that is not one of the
	// hospital's permissions — that last one would be checked against the module and always fail,
	// which reads to the person as "you are not allowed" rather than "this was wired wrong".
	//
	// It is reflection over the assembly rather than over the DI container on purpose: a type that
	// exists and is correct but was never registered in Program.cs is caught by the registration
	// test below, while a type that is registered and WRONG is caught here. Neither test sees the
	// other's failure, and both failures have happened on this layer.
	// =================================================================================================
	public class PageAiCatalogueTests
	{
		/// A context accessor that resolves nothing. None of the properties under test touch it;
		/// it exists because the constructors refuse a null and are right to.
		private sealed class NoContext : IBusinessContextAccessor
		{
			public Task<BusinessContext> GetCurrentAsync(CancellationToken ct = default)
				=> throw new InvalidOperationException("no context in a catalogue test");
			public Task<BusinessContext?> TryGetCurrentAsync(CancellationToken ct = default)
				=> Task.FromResult<BusinessContext?>(null);
		}

		private static IServiceProvider Sp =>
			new ServiceCollection().BuildServiceProvider();

		private static IEnumerable<T> Instantiate<T>() where T : class
		{
			var asm = typeof(IPageAi).Assembly;
			foreach (var t in asm.GetTypes())
			{
				if (t.IsAbstract || t.IsInterface || !typeof(T).IsAssignableFrom(t)) continue;
				var ctor = t.GetConstructor(new[] { typeof(IServiceProvider), typeof(IBusinessContextAccessor) });
				if (ctor == null) continue;   // a page built another way is not this test's business
				yield return (T)ctor.Invoke(new object[] { Sp, new NoContext() });
			}
		}

		private static readonly HashSet<string> HospitalPermissions =
			typeof(HospitalActions).GetFields(BindingFlags.Public | BindingFlags.Static)
				.Where(f => f.IsLiteral && f.FieldType == typeof(string))
				.Select(f => (string)f.GetRawConstantValue()!)
				.ToHashSet(StringComparer.Ordinal);

		/// <summary>Every page key in the assembly, read off the `PageKey` constants.</summary>
		/// <remarks>
		/// NOT from instantiated pages. The first version of this built the list by constructing
		/// every IPageAi, and HospitalPage takes a different constructor — so it was skipped, and
		/// the test then reported that `hospital.any` (which HospitalPage serves perfectly well)
		/// belonged to nothing. A test that reports a healthy thing as broken is worse than no
		/// test: the next person deletes a correct line to make the build go green. The constants
		/// are declared by every page and need nothing built.
		/// </remarks>
		private static HashSet<string> PageKeys() =>
			typeof(IPageAi).Assembly.GetTypes()
				.Where(t => typeof(IPageAi).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
				.Select(t => t.GetField("PageKey", BindingFlags.Public | BindingFlags.Static))
				.Where(f => f != null && f!.IsLiteral && f.FieldType == typeof(string))
				.Select(f => (string)f!.GetRawConstantValue()!)
				.ToHashSet(StringComparer.Ordinal);

		[Fact]
		public void Every_page_declares_its_key_as_a_constant()
		{
			// The contract PageKeys() leans on, asserted rather than assumed: a page that keeps its
			// key only in its Page property makes every act pointing at it look unwired.
			var pages = typeof(IPageAi).Assembly.GetTypes()
				.Where(t => typeof(IPageAi).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
				.ToList();
			Assert.NotEmpty(pages);
			foreach (var t in pages)
				Assert.True(t.GetField("PageKey", BindingFlags.Public | BindingFlags.Static)?.IsLiteral == true,
					$"{t.Name} has no public const string PageKey.");
		}

		[Fact]
		public void Every_act_is_wired_to_a_screen_that_actually_exists()
		{
			var pages = PageKeys();
			Assert.NotEmpty(pages);

			foreach (var a in Instantiate<IPageAction>())
			{
				// THE SILENT ONE. A typo here does not fail, does not refuse and does not log: the
				// act is simply never offered on any screen.
				Assert.True(pages.Contains(a.Page),
					$"{a.Key} is wired to page “{a.Page}”, which no IPageAi serves.");
				foreach (var also in a.AlsoOn)
					Assert.True(pages.Contains(also),
						$"{a.Key} also claims page “{also}”, which no IPageAi serves.");
			}
		}

		[Fact]
		public void No_two_acts_answer_to_the_same_key()
		{
			var keys = Instantiate<IPageAction>().Select(a => a.Key).ToList();
			Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
		}

		[Fact]
		public void No_two_screens_claim_the_same_page_key()
		{
			var pages = typeof(IPageAi).Assembly.GetTypes()
				.Where(t => typeof(IPageAi).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
				.Select(t => t.GetField("PageKey", BindingFlags.Public | BindingFlags.Static))
				.Where(f => f?.IsLiteral == true)
				.Select(f => (string)f!.GetRawConstantValue()!)
				.ToList();
			Assert.Equal(pages.Count, pages.Distinct(StringComparer.Ordinal).Count());
		}

		[Fact]
		public void Every_act_names_a_permission_the_module_actually_has()
		{
			foreach (var a in Instantiate<IPageAction>().Where(a => a.Module == EntityRegistry.ScopeHospital))
				Assert.True(HospitalPermissions.Contains(a.Action),
					$"{a.Key} asks for “{a.Action}”, which is not a hospital permission.");
		}

		[Fact]
		public void Every_screen_reads_under_a_permission_the_module_actually_has()
		{
			foreach (var p in Instantiate<IPageAi>().Where(p => p.Module == EntityRegistry.ScopeHospital))
				Assert.True(HospitalPermissions.Contains(p.Action),
					$"{p.Page} reads under “{p.Action}”, which is not a hospital permission.");
		}

		[Fact]
		public void Every_act_can_be_reached_by_at_least_one_sentence_in_each_language()
		{
			foreach (var a in Instantiate<IPageAction>())
			{
				Assert.True(a.Keywords.Count > 0, $"{a.Key} has no keywords and can never be selected.");
				// AND THE KEYWORDS MUST NOT BE ONLY ENGLISH. The product is read in Arabic; an act
				// reachable only by typing English is an act the people who use this cannot reach.
				Assert.True(a.Keywords.Any(k => k.Any(c => c >= 'ء' && c <= 'ي')),
					$"{a.Key} has no Arabic phrasing.");
				Assert.True(a.Keywords.Any(k => k.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')),
					$"{a.Key} has no English phrasing.");
			}
		}

		[Theory]
		// A QUESTION, even though an act claims one of its words.
		[InlineData("مين مجاش", true)]              // dialysis.miss claims «مجاش»
		[InlineData("ايه الحالات", true)]            // frontdesk.walkin claims «حالا»
		[InlineData("مين الحضور اليوم", true)]        // frontdesk.arrive claims «حضور»
		[InlineData("تنتظر الاعتماد", true)]          // lab.verify claims «اعتماد»
		[InlineData("الفواتير اللي لم تسدد", true)]    // billing.collect claims «سدد»
		[InlineData("جاهزة للاقفال", true)]           // billing.close claims «اقفال»
		// AN INSTRUCTION, even though a concept claims one of its words.
		[InlineData("سجل غياب سالم", false)]
		[InlineData("سجل وصول سالم", false)]
		[InlineData("اصرف الروشتة RX-000001", false)]
		[InlineData("اعتمد النتيجة 24-000123", false)]
		[InlineData("حصل 20 كاش من سالم", false)]
		[InlineData("اقفل الفاتورة BILL-000015", false)]
		public void Whichever_says_more_decides_whether_it_is_asked_or_done(string sentence, bool question)
		{
			// THE INVARIANT THAT REPLACED A BAN ON OVERLAPPING WORDS.
			//
			// The overlap cannot be removed: «صرف» is how a pharmacist says dispense and part of how
			// anybody asks about dispensing; «غياب» is how a desk records a no-show and how a
			// dialysis unit asks who missed. Eighteen such pairs exist, and deleting either side
			// breaks the half that needs it.
			//
			// What was wrong was resolving the overlap by which was TRIED FIRST — acts always were,
			// so «مين مجاش؟» planned an absence instead of answering. Now both are weighed on the
			// same scale and more words win, which is what ArabicLexicon.Weigh has always meant.
			//
			// Weighed here against EVERY act in the catalogue rather than one screen's, which is
			// the strictest version of the question: if a sentence survives all of them it survives
			// any page. The live dispatcher weighs only the acts a person may actually run.
			var said = ArabicLexicon.Said(sentence);
			int act = 0;
			foreach (var a in Instantiate<IPageAction>())
				foreach (var k in a.Keywords)
					act = Math.Max(act, ArabicLexicon.Weigh(said, k));

			int asked = AskVocabulary.AskWeight(said);
			Assert.True(question ? asked > act : act >= asked,
				$"“{sentence}” weighs {asked} as a question and {act} as an act; expected the "
				+ (question ? "question" : "act") + " to win.");
		}

		[Fact]
		public void Every_act_shows_an_example_and_a_title_in_both_languages()
		{
			foreach (var a in Instantiate<IPageAction>())
			{
				Assert.False(string.IsNullOrWhiteSpace(a.Title.Ar), a.Key);
				Assert.False(string.IsNullOrWhiteSpace(a.Title.En), a.Key);
				// The example is what the panel offers somebody who has not thought of a sentence
				// yet, so an empty one is a blank space where the only instruction would have been.
				Assert.False(string.IsNullOrWhiteSpace(a.Example.Ar), a.Key);
				Assert.False(string.IsNullOrWhiteSpace(a.Example.En), a.Key);
			}
		}

		[Fact]
		public void Every_screen_and_act_in_the_assembly_is_registered_in_program()
		{
			// THE OTHER HALF OF THE SILENT FAILURE. A page can be perfectly written, pass every test
			// above, and never run — because nothing added it to the container. The check is on the
			// source rather than on a built container: Program.cs is where the omission happens, and
			// naming the missing line is more useful than "the catalogue is one page short".
			var program = System.IO.File.ReadAllText(SolutionFile("CrossBuy/Program.cs"));
			foreach (var name in Instantiate<IPageAi>().Select(p => p.GetType().Name)
						.Concat(Instantiate<IPageAction>().Select(a => a.GetType().Name)))
				Assert.True(program.Contains("Pages." + name + ">", StringComparison.Ordinal),
					$"{name} exists but is not registered in Program.cs — it will never run.");
		}

		/// Walks up from the test binary to the folder that holds the solution.
		private static string SolutionFile(string relative)
		{
			var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, relative)))
				dir = dir.Parent;
			Assert.NotNull(dir);
			return System.IO.Path.Combine(dir!.FullName, relative);
		}
	}
}
