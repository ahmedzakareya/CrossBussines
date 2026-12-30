using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Owner 2026-12-29: «الإجابات في معظم الأحيان لا علاقة لها بالأسئلة». The word lists handed «كم فاتورة مبيعات اليوم؟» to
	// the hospital's bills (titled «الفواتير»), and a tooth-numbering sentence answered «ما رصيد الصندوق؟». The screen is now
	// chosen by meaning on the local engine, from a CLOSED list or "none". These pin the contract, with no engine.
	public class ScreenChooserTests
	{
		private sealed class Model : ILocalChat
		{
			public Queue<string?> Says = new();
			public int Calls;
			public string? Schema;
			public bool Ready => true;
			public void WarmUp() { }
			public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
				[EnumeratorCancellation] CancellationToken ct = default, bool exact = false)
			{ await Task.Yield(); yield break; }
			public Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens, CancellationToken ct = default)
			{ Calls++; Schema = jsonSchema; return Task.FromResult(Says.Count > 0 ? Says.Dequeue() : null); }
		}

		/// A screen whose answer has no guard of its own: it answers whatever it is asked.
		private sealed class Screen : IPageAi
		{
			public Screen(string page, string title, string subject) { Page = page; Title = AskText.Of(title, title); Subjects = new[] { subject }; }
			public string Page { get; }
			public string Module => EntityRegistry.ScopeTasks;
			public string Action => "read";
			public AskText Title { get; }
			public IReadOnlyCollection<string> Subjects { get; }
			public int Asked;
			public Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default) => Task.FromResult(new PageReport { Answered = false });
			public Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
			{
				Asked++;
				return Task.FromResult<PageAnswer?>(new PageAnswer { Answered = true, Page = Page, Spoken = AskText.Of(Page, Page) });
			}
		}

		private sealed class Context : IBusinessContextAccessor
		{
			public static readonly BusinessContext Me = new()
			{ CompanyId = 1, EmployeeId = 7, UserId = "u7", Source = BusinessContextSource.Http, CorrelationId = Guid.NewGuid() };
			public Task<BusinessContext> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(Me);
			public Task<BusinessContext?> TryGetCurrentAsync(CancellationToken ct = default) => Task.FromResult<BusinessContext?>(Me);
		}
		private sealed class Company : IRequestCompanyResolver
		{
			public Task<CompanyResolution> ResolveAsync(int? requestSuppliedCompanyId = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(new CompanyResolution { Ok = true, CompanyId = 1, EmployeeId = 7 });
		}
		private sealed class Module : IModuleAccessService
		{
			public string Scope => EntityRegistry.ScopeTasks;
			public IReadOnlyCollection<string> Actions => new[] { "read" };
			public bool Allowed = true;
			public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(Allowed);
			public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default)
				=> Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}
		private sealed class Plans : IPagePlanStore
		{
			public void Keep(PagePlan plan) { }
			public PagePlan? Take(string? planId) => null;
		}

		// The bills screen claims the word «فاتورة»; the selling screen is what the question means.
		private static Screen[] Screens() => new[]
		{
			new Screen("z.bills", "الفواتير", AskVocabulary.BillsOpen),
			new Screen("z.selling", "المبيعات", AskVocabulary.SellOpen),
			new Screen("z.tasks", "مهامي", AskVocabulary.TaskMine),
		};

		[Fact]
		public void The_answer_is_closed_to_the_screens_and_none()
		{
			var screens = Screens();
			var (prompt, schema) = ScreenChooser.Catalogue(screens);
			var ids = JsonDocument.Parse(schema).RootElement.GetProperty("properties").GetProperty("page").GetProperty("enum")
				.EnumerateArray().Select(e => e.GetString()).ToList();
			Assert.Equal(new[] { "z.bills", "z.selling", "z.tasks", "none" }, ids);
			foreach (var s in screens) Assert.Contains(s.Page + " | ", prompt);
		}

		[Theory]
		[InlineData("{\"page\":\"z.selling\"}", true, "z.selling")]
		[InlineData("{\"page\":\"none\"}", true, null)]
		[InlineData("{\"page\":\"z.invented\"}", false, null)]   // outside the list: not trusted, the word lists decide
		[InlineData("not json", false, null)]
		public async Task The_engines_word_is_read_strictly(string says, bool ran, string? page)
		{
			var model = new Model(); model.Says.Enqueue(says);
			var choice = await new ScreenChooser(model, Screens()).ChooseAsync("كم فاتورة مبيعات اليوم؟", null);
			Assert.Equal(ran, choice.Ran);
			Assert.Equal(page, choice.Page);
		}

		[Fact]
		public async Task A_busy_engine_is_asked_once_more_and_a_question_only_once_per_request()
		{
			var model = new Model(); model.Says.Enqueue(null); model.Says.Enqueue("{\"page\":\"z.tasks\"}");
			var chooser = new ScreenChooser(model, Screens());
			Assert.Equal("z.tasks", (await chooser.ChooseAsync("ما المهام المتأخرة عندي؟", null)).Page);
			Assert.Equal("z.tasks", (await chooser.ChooseAsync("ما المهام المتأخرة عندي؟", null)).Page);
			Assert.Equal(2, model.Calls);
		}

		// Phase 1: the catalogue read in two orders. Agreement is a plain choice; a disagreement keeps the first reading and
		// carries the second, so a door can ask "did you mean" instead of guessing. Off by default: one engine call only.
		[Theory]
		[InlineData("{\"page\":\"z.selling\"}", "{\"page\":\"z.selling\"}", null)]
		[InlineData("{\"page\":\"z.selling\"}", "{\"page\":\"z.bills\"}", "z.bills")]
		[InlineData("{\"page\":\"z.selling\"}", "{\"page\":\"none\"}", "none")]
		public async Task Two_orders_that_disagree_say_so(string first, string second, string? alternative)
		{
			var model = new Model(); model.Says.Enqueue(first); model.Says.Enqueue(second);
			var choice = await new ScreenChooser(model, Screens(), twoOrders: true).ChooseAsync("كم أمر بيع لم يُسلَّم؟", null);
			Assert.Equal("z.selling", choice.Page);
			Assert.Equal(alternative, choice.Alternative);
			Assert.Equal(alternative != null, choice.Uncertain);
			Assert.Equal(2, model.Calls);

			var once = new Model(); once.Says.Enqueue(first);
			Assert.False((await new ScreenChooser(once, Screens()).ChooseAsync("كم أمر بيع لم يُسلَّم؟", null)).Uncertain);
			Assert.Equal(1, once.Calls);                                   // off by default: the engine is asked once
		}

		// Measured 2026-12-29: «ما رصيد الصندوق؟» came back as the stock of «صندوق كرتون تغليف», «ما المهام المتأخرة عندي؟» as a name
		// search on «عندي». A figure stated without rows («رصيد الصندوق هذا الشهر: …») must still be shown.
		[Fact]
		public void A_guess_is_withheld_when_the_engine_read_another_screen_but_a_rowless_figure_is_not()
		{
			var nameSearchFoundNothing = new AskAnswer { Answered = true, IsRecordList = true };
			var didYouMeanItems = AskAnswer.Refuse(AskRefusal.NoData, AskText.Of("هل تقصد:", "Did you mean:"),
				new[] { new AskSuggestion { Label = "صندوق كرتون", Question = "رصيد صندوق كرتون" } });
			var takenToMean = new AskAnswer { Answered = true, Refusal = AskRefusal.NoData, Understood = AskText.Of("فهمت أنك تقصد: صندوق كرتون تغليف", "Taken to mean: carton box") };
			var figure = new AskAnswer { Answered = true, Spoken = AskText.Of("رصيد الصندوق هذا الشهر: 1,205.982", "Cash this month: 1,205.982") };

			var tasks = new ScreenChoice(true, "tasks.mine");
			var none = new ScreenChoice(true, null);
			foreach (var guess in new[] { nameSearchFoundNothing, didYouMeanItems, takenToMean })
			{
				Assert.True(ScreenChooser.Distrusts(tasks, guess));
				Assert.True(ScreenChooser.Distrusts(none, guess));
				Assert.False(ScreenChooser.Distrusts(new ScreenChoice(true, "inventory.stock"), guess));   // items live there
				Assert.False(ScreenChooser.Distrusts(ScreenChoice.NotRun, guess));                        // no engine: as before
			}
			Assert.False(ScreenChooser.Distrusts(none, figure));
		}

		private static (PageAssistant Pages, Screen[] Screens) Assistant(string engineSays)
		{
			var screens = Screens();
			var model = new Model(); model.Says.Enqueue(engineSays);
			var pages = new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module() }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens));
			return (pages, screens);
		}

		[Fact]
		public async Task The_chosen_screen_answers_not_the_one_that_shares_a_word()
		{
			var (pages, screens) = Assistant("{\"page\":\"z.selling\"}");
			var answer = await pages.AnswerAnywhereAsync("z.tasks", "كم فاتورة مبيعات اليوم؟");
			Assert.Equal("z.selling", answer?.Page);
			Assert.Equal(0, screens[0].Asked);   // the bills screen was never asked
		}

		[Fact]
		public async Task None_sends_no_screen_hunting_but_the_screen_in_front_keeps_its_own_answer()
		{
			var (pages, screens) = Assistant("{\"page\":\"none\"}");
			var answer = await pages.AnswerAnywhereAsync("z.tasks", "ما حالة الطقس اليوم؟");
			Assert.Equal("z.tasks", answer?.Page);
			Assert.Equal(0, screens[0].Asked);
			Assert.Equal(0, screens[1].Asked);

			var (nowhere, others) = Assistant("{\"page\":\"none\"}");
			Assert.Null(await nowhere.AnswerAnywhereAsync("", "ما حالة الطقس اليوم؟"));
			Assert.All(others, s => Assert.Equal(0, s.Asked));
		}

		private static string? AgentEvalTests_Find(string name)
		{
			for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = System.IO.Path.Combine(dir.FullName, "AiEval", name);
				if (System.IO.File.Exists(f)) return f;
				var g = System.IO.Path.Combine(dir.FullName, "CrossBuy.Tests", "AiEval", name);
				if (System.IO.File.Exists(g)) return g;
			}
			return null;
		}

		/// A screen with no answer of its own, only a report (45 of 80 real screens are like this).
		private sealed class Quiet : IPageAi
		{
			public Quiet(string page, string title, params string[] subjects) { Page = page; Title = AskText.Of(title, title); Subjects = subjects; }
			public string Page { get; }
			public string Module => EntityRegistry.ScopeTasks;
			public string Action => "read";
			public AskText Title { get; }
			public IReadOnlyCollection<string> Subjects { get; }
			public Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default) =>
				Task.FromResult(new PageReport { Answered = true, Spoken = AskText.Of("تقرير " + Page, "report " + Page) });
		}

		private static PageAssistant QuietAssistant(string engineSays, params IPageAi[] screens)
		{
			var model = new Model(); model.Says.Enqueue(engineSays);
			return new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module() }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens));
		}

		[Theory]
		[InlineData("z.staff", "عدد الموظفين كام دلوقتي؟", true)]            // the subject is named: the report is said
		[InlineData("z.leave", "فاضل لي كام يوم إجازة؟", true)]               // named by the screen's own title «إجازاتي»
		[InlineData("z.staff", "فين طلبات العملاء اللي لسه ماتشحنتش؟", false)] // a wrong choice reads out nothing
		public async Task A_chosen_screen_speaks_its_report_only_when_the_words_agree(string engine, string question, bool said)
		{
			var pages = QuietAssistant("{\"page\":\"" + engine + "\"}",
				new Quiet("z.staff", "الموظفون والحضور", AskVocabulary.HrEmployees), new Quiet("z.leave", "إجازاتي"));
			var answer = await pages.AnswerAnywhereAsync("", question);
			if (said) Assert.Equal("تقرير " + engine, answer?.Spoken?.Ar);
			else Assert.Null(answer);
		}

		// THE SECOND READING GETS ITS TURN: the forward order says «إجازاتي», the reversed order the staff screen. The
		// sentence names the staff, so with two orders the staff screen's report is said; with one order nothing is.
		[Theory]
		[InlineData(true, "تقرير z.staff")]
		[InlineData(false, null)]
		public async Task When_the_two_readings_differ_the_second_screen_answers_if_the_first_has_nothing(bool two, string? said)
		{
			var screens = new IPageAi[] { new Quiet("z.staff", "الموظفون والحضور", AskVocabulary.HrEmployees), new Quiet("z.leave", "إجازاتي") };
			var model = new Model();
			model.Says.Enqueue("{\"page\":\"z.leave\"}");
			model.Says.Enqueue("{\"page\":\"z.staff\"}");
			var pages = new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module() }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens, twoOrders: two));
			var answer = await pages.AnswerAnywhereAsync("", "عدد الموظفين كام دلوقتي؟");
			Assert.Equal(said, answer?.Spoken?.Ar);
		}

		// TWO READINGS THAT AGREE ARE TRUSTED WITH THE REPORT, even when the sentence uses none of the screen's words.
		// One reading alone still needs the words (A_chosen_screen_speaks_its_report_only_when_the_words_agree).
		[Theory]
		[InlineData(true, "تقرير z.staff")]
		[InlineData(false, null)]
		public async Task Two_readings_that_agree_read_the_screens_report_without_its_words(bool two, string? said)
		{
			var screens = new IPageAi[] { new Quiet("z.staff", "الموظفون والحضور", AskVocabulary.HrEmployees), new Quiet("z.leave", "إجازاتي") };
			var model = new Model();
			model.Says.Enqueue("{\"page\":\"z.staff\"}");
			model.Says.Enqueue("{\"page\":\"z.staff\"}");
			var pages = new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module() }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens, twoOrders: two));
			var answer = await pages.AnswerAnywhereAsync("", "فين طلبات العملاء اللي لسه ماتشحنتش؟");
			Assert.Equal(said, answer?.Spoken?.Ar);
		}

		// AN AGREED CHOICE KEEPS THE CATALOGUE TO ITS OWN MODULE: «فيه اجتماع بكرة الصبح؟» was answered with the item
		// categories. Same module stands; another module, or any module under an agreed "none", is not shown.
		[Fact]
		public void An_agreed_choice_holds_back_a_catalogue_answer_from_another_module()
		{
			AskAnswer From(string module) => new AskAnswer
			{
				Answered = true, Spoken = AskText.Of("x", "x"),
				Provenance = new AskProvenance { Authority = module + ":read" },
			};
			var calendar = new ScreenChoice(true, "calendar.events", Agreed: true, Module: EntityRegistry.ScopeCalendar);
			Assert.True(ScreenChooser.Distrusts(calendar, From(EntityRegistry.ScopeInventory)));
			Assert.False(ScreenChooser.Distrusts(calendar, From(EntityRegistry.ScopeCalendar)));
			Assert.True(ScreenChooser.Distrusts(new ScreenChoice(true, null, Agreed: true), From(EntityRegistry.ScopeInventory)));
			// one reading, or two that disagreed: as before (only a guess is held back)
			Assert.False(ScreenChooser.Distrusts(calendar with { Agreed = false }, From(EntityRegistry.ScopeInventory)));
			Assert.False(ScreenChooser.Distrusts(ScreenChoice.NotRun, From(EntityRegistry.ScopeInventory)));
		}

		// "DID YOU MEAN": an answer from the first reading is followed by the second reading's screen, by name — only
		// when the two disagreed, and never naming the screen that answered.
		[Theory]
		[InlineData("{\"page\":\"z.staff\"}", "الموظفون والحضور")]
		[InlineData("{\"page\":\"z.leave\"}", null)]
		public async Task A_disagreeing_second_reading_is_offered_by_name_under_the_answer(string second, string? offered)
		{
			var screens = new IPageAi[] { new Quiet("z.staff", "الموظفون والحضور", AskVocabulary.HrEmployees), new Quiet("z.leave", "إجازاتي") };
			var model = new Model();
			model.Says.Enqueue("{\"page\":\"z.leave\"}");
			model.Says.Enqueue(second);
			IPageAssistant pages = new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module() }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens, twoOrders: true));
			const string q = "فاضل لي كام يوم إجازة؟";
			var answer = await pages.AnswerAnywhereAsync("", q);
			Assert.Equal("z.leave", answer?.Page);
			var also = await pages.AlsoAsync(await pages.ChooseScreenAsync("", q), answer!.Page);
			if (offered == null) Assert.Null(also);
			else Assert.Contains(offered, also!.Ar);
		}

		private sealed class Unanswering : IAskService
		{
			public Task<AskAnswer> AskAsync(AskRequest request, CancellationToken ct = default) => AskTextAsync("", null, ct);
			public Task<AskAnswer> AskTextAsync(string question, string? conversationId = null, CancellationToken ct = default)
				=> Task.FromResult(new AskAnswer { Answered = false });
			public Task<IReadOnlyList<IAskHandler>> AvailableAsync(CancellationToken ct = default)
				=> Task.FromResult<IReadOnlyList<IAskHandler>>(Array.Empty<IAskHandler>());
		}

		// "NOT YOURS TO SEE" IS NOT "NO ANSWER": a screen chosen outside the asker's permissions is named as closed to
		// them, and the trail records it apart, so the gaps screen does not count it as missing data.
		[Theory]
		[InlineData(false, AskTrail.Outcomes.NotPermitted, "your current permissions do not include it")]
		[InlineData(true, AskTrail.Outcomes.NoAnswer, "That belongs to the")]
		public async Task A_screen_outside_the_askers_permissions_is_said_as_closed_not_as_empty(bool allowed, string outcome, string says)
		{
			var screens = new IPageAi[] { new Quiet("z.staff", "الموظفون والحضور", AskVocabulary.HrEmployees) };
			var model = new Model(); model.Says.Enqueue("{\"page\":\"z.staff\"}");
			var pages = new PageAssistant(new Company(), new Context(), screens, Array.Empty<IPageAction>(),
				new IModuleAccessService[] { new Module { Allowed = allowed } }, new Plans(), NullLogger<PageAssistant>.Instance,
				chooser: new ScreenChooser(model, screens));
			var http = new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };
			var chat = new AssistantChat(pages, new Unanswering(), model,
				new ChatMemory(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), http),
				NullLogger<AssistantChat>.Instance);
			// a question the screen's words do not name, so its report is not read out either way
			var opening = await chat.OpenAsync("", "فين طلبات العملاء اللي لسه ماتشحنتش؟");
			Assert.Equal(outcome, opening.Outcome);
			Assert.Contains(says, opening.Ready);
			Assert.Contains("الموظفون والحضور", opening.Ready);
		}

		// ---- live: the real engine, on a question set kept OUTSIDE the repo -------------------------------
		// CROSSBUY_SCREENS_EVAL=1 and CROSSBUY_SCREENS_EVAL_SET=<a .jsonl of {"id","q","want"}>, want = page ids
		// separated by '|' or "none". It measures and writes a report; it asserts nothing about the score, so a
		// miss is read and reported, never silenced by a word taken from the set.
		[SkippableFact]
		public async Task The_real_engine_measured_on_a_question_set()
		{
			Skip.IfNot(Environment.GetEnvironmentVariable("CROSSBUY_SCREENS_EVAL") == "1",
				"Runs only with CROSSBUY_SCREENS_EVAL=1 (it calls the local model for every question).");
			// "dev" and "heldout" name the sets kept in AiEval/ (see README-screens.md); anything else is a path.
			var set = Environment.GetEnvironmentVariable("CROSSBUY_SCREENS_EVAL_SET");
			if (set is "dev" or "heldout") set = AgentEvalTests_Find("screens-" + set + ".jsonl");
			Skip.If(string.IsNullOrWhiteSpace(set) || !System.IO.File.Exists(set), "CROSSBUY_SCREENS_EVAL_SET names no file.");
			int port = int.TryParse(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_PORT"), out var p) ? p : 8091;

			var sp = Microsoft.Extensions.DependencyInjection.HttpClientFactoryServiceCollectionExtensions
				.AddHttpClient(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
			var http = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
				.GetRequiredService<System.Net.Http.IHttpClientFactory>(
					Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(sp));
			// CROSSBUY_SCREENS_TWO=1 reads the catalogue in two orders; a disagreement is scored as a "did you mean".
			bool two = Environment.GetEnvironmentVariable("CROSSBUY_SCREENS_TWO") == "1";
			// The client gate must match the engine's slots, as the app's does (AiService:LocalChat:Slots); left at one,
			// the two readings queue behind each other and the measured time is the one-slot time.
			int slots = int.TryParse(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_SLOTS"), out var sl) ? sl : two ? 2 : 1;
			var chat = new LocalChat(new LocalChatOptions { Port = port, Slots = slots }, http, NullLogger<LocalChat>.Instance);
			Skip.IfNot(chat.Ready, $"No model answers on port {port}.");
			var pages = PageAiInstances.All<IPageAi>();
			var timer = System.Diagnostics.Stopwatch.StartNew();
			int sureRight = 0, sureWrong = 0, unsure = 0, unsureCovered = 0;

			var lines = new List<string>();
			int right = 0, total = 0;
			var known = new HashSet<string>(pages.Select(x => x.Page), StringComparer.Ordinal) { ScreenChooser.None };
			// Per area (the id's first part, "none" on its own), and for out-of-scope: how often "none" was right when
			// it was wanted (recall) and how often a "none" answer was right (precision).
			var byArea = new SortedDictionary<string, (int Right, int Total)>(StringComparer.Ordinal);
			int noneWanted = 0, noneFound = 0, noneSaid = 0, noneSaidRight = 0;
			foreach (var line in System.IO.File.ReadAllLines(set!).Where(l => l.Trim().Length > 0))
			{
				using var doc = JsonDocument.Parse(line);
				var id = doc.RootElement.GetProperty("id").GetString();
				var q = doc.RootElement.GetProperty("q").GetString()!;
				var want = doc.RootElement.GetProperty("want").GetString()!.Split('|');
				var sw = System.Diagnostics.Stopwatch.StartNew();
				var choice = await new ScreenChooser(chat, pages, twoOrders: two).ChooseAsync(q, null);   // a fresh chooser: no memo
				var got = !choice.Ran ? "(not run)" : choice.Page ?? "none";
				bool ok = want.Contains(got, StringComparer.Ordinal);
				total++; if (ok) right++;
				if (choice.Uncertain)
				{
					unsure++;
					if (ok || want.Contains(choice.Alternative!, StringComparer.Ordinal)) unsureCovered++;
					got += " | " + choice.Alternative;
				}
				else if (ok) sureRight++; else sureWrong++;
				var bad = want.Where(w => !known.Contains(w)).ToList();
				if (bad.Count > 0) lines.Add($"BADWANT {id}: {string.Join(",", bad)} is not a screen id");
				var area = want[0] == ScreenChooser.None ? ScreenChooser.None : want[0].Split('.')[0];
				var a = byArea.TryGetValue(area, out var had) ? had : (Right: 0, Total: 0);
				byArea[area] = (a.Right + (ok ? 1 : 0), a.Total + 1);
				bool wantsNone = want.Contains(ScreenChooser.None, StringComparer.Ordinal);
				if (wantsNone) { noneWanted++; if (got == ScreenChooser.None) noneFound++; }
				if (got == ScreenChooser.None) { noneSaid++; if (wantsNone) noneSaidRight++; }
				lines.Add($"{(ok ? "OK  " : "MISS")} {id} {sw.ElapsedMilliseconds,6} ms  got={got,-24} want={string.Join("|", want)}  {q}");
			}
			foreach (var kv in byArea) lines.Add($"  {kv.Key,-12} {kv.Value.Right}/{kv.Value.Total}");
			lines.Add($"  none recall {noneFound}/{noneWanted}, none precision {noneSaidRight}/{noneSaid}");
			if (two) lines.Add($"  two orders: sure-right {sureRight}, sure-wrong {sureWrong}, unsure {unsure} (right one offered {unsureCovered})");
			lines.Add($"  slots {slots}, two orders {two}, {timer.ElapsedMilliseconds / Math.Max(1, total)} ms a question on average");
			lines.Add($"{right}/{total}");
			var outDir = Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_OUT") is { Length: > 0 } o ? o : @"C:\temp\cb-ai-eval";
			System.IO.Directory.CreateDirectory(outDir);
			System.IO.File.WriteAllLines(System.IO.Path.Combine(outDir, $"screens-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), lines);
			Assert.True(total > 0);
		}
	}
}
