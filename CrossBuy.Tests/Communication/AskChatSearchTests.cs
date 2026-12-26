using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Chat;
using Xunit;

namespace CrossBuy.Tests.Communication
{
	// =============================================================================================
	// THE ASSISTANT'S CHAT SEARCH (p135) — database-free.
	//
	// The handler is run against a recording IChatService: it must reach the chat ONLY through
	// SearchAsync, with the asked words, and build snippets and links from the page it gets back.
	// The membership rule is the chat search's own (ChatSearchFilter), run here over plain lists for
	// the case the assistant must never widen: a person asking for words written in a conversation
	// they are not in. The source pins keep the handler free of any store or model, and its phrases
	// clear of every other question's wording.
	// =============================================================================================
	public class AskChatSearchTests
	{
		// ---- a chat service that records what it was asked -------------------------------------
		public class Recorder : DispatchProxy
		{
			public List<string> Calls = new();
			public List<ChatSearchQuery> Queries = new();
			public ChatSearchPage Page = new();
			protected override object? Invoke(MethodInfo? m, object?[]? args)
			{
				Calls.Add(m!.Name);
				if (m.Name == nameof(IChatService.SearchAsync)) { Queries.Add((ChatSearchQuery)args![0]!); return Task.FromResult(Page); }
				throw new InvalidOperationException("the assistant called " + m.Name);
			}
		}

		private static (AskChatSearchHandler H, Recorder R) Make(params ChatSearchHitDto[] hits)
		{
			var chat = DispatchProxy.Create<IChatService, Recorder>();
			var rec = (Recorder)(object)chat;
			rec.Page = new ChatSearchPage { Items = hits.ToList(), Page = 1, PageSize = AskChatSearchHandler.PageSize };
			return (new AskChatSearchHandler(chat), rec);
		}

		private static AskAnswer Ask(AskChatSearchHandler h, string? q)
			=> h.AnswerAsync(new AskRequest { Intent = AskChatSearchHandler.IntentId, Parameters = new Dictionary<string, string?> { ["q"] = q } },
				new AskScope { CompanyId = 1, Granted = new[] { "read" } }).GetAwaiter().GetResult();

		private static ChatSearchHitDto Hit(int id = 77, int conv = 5, string? body = "موعد الأشعة غدا الساعة العاشرة", int? root = null)
			=> new() { MessageId = id, ConversationId = conv, ConversationTitle = "فريق الأشعة", IsGroup = true, SenderId = 21, SenderName = "سارة علي",
				Body = body, CreatedAt = DateTime.UtcNow.AddMinutes(-5), ThreadRootId = root };

		[Fact]
		public void It_searches_only_through_SearchAsync_with_the_asked_words()
		{
			var (h, r) = Make(Hit());
			Ask(h, "موعد الأشعة");
			Assert.Equal(new[] { nameof(IChatService.SearchAsync) }, r.Calls);
			var q = Assert.Single(r.Queries);
			Assert.Equal("موعد الأشعة", q.Q);
			Assert.Equal(AskChatSearchHandler.PageSize, q.PageSize);
			Assert.Null(q.ConversationId); Assert.Null(q.FromEmployeeId); Assert.Null(q.Has);   // nothing chosen for the person
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("ب")]
		public void No_words_asks_back_and_reads_nothing(string? q)
		{
			var (h, r) = Make(Hit());
			var a = Ask(h, q);
			Assert.False(a.Answered);
			Assert.Equal("q", a.NeedsParameter);
			Assert.Empty(r.Calls);
		}

		[Fact]
		public void Nothing_found_is_an_answer_not_a_refusal_so_the_words_never_reach_the_refusal_log()
		{
			var (h, _) = Make();
			var a = Ask(h, "زعفران");
			Assert.True(a.Answered);
			Assert.Equal(AskRefusal.None, a.Refusal);
			Assert.Empty(a.Rows);
			Assert.Null(a.Subject);   // the search words are not remembered for a follow-up
		}

		[Fact]
		public void A_hit_is_a_snippet_with_a_link_never_the_message()
		{
			var longBody = string.Concat(Enumerable.Repeat("كلام عادي لا علاقة له بالموضوع ", 20)) + "موعد الأشعة غدا الساعة العاشرة " + string.Concat(Enumerable.Repeat("ثم كلام آخر طويل ", 20));
			var (h, _) = Make(Hit(body: longBody, root: 70));
			var a = Ask(h, "الأشعة");
			Assert.True(a.Answered); Assert.True(a.IsRecordList);
			var row = Assert.Single(a.Rows);
			Assert.Equal(new[] { "code", "href", "name", "onHandText", "photo" }, row.Keys.OrderBy(k => k, StringComparer.Ordinal));
			var snip = (string)row["code"]!;
			Assert.True(snip.Length <= AskChatSearchHandler.SnippetLength + 4, snip.Length.ToString());
			Assert.Contains("الأشعة", snip);
			Assert.NotEqual(longBody.Trim(), snip);
			Assert.Equal("/Chat?c=5&m=77&thread=70", row["href"]);
			Assert.Equal("سارة علي · فريق الأشعة", row["name"]);
			Assert.Equal("communication:read", a.Provenance.Authority);
		}

		[Fact]
		public void The_snippet_finds_the_word_as_folded_and_shows_it_as_written()
		{
			var body = new string('x', 300).Replace("xxxxx", "xxxx ") + " نتيجة الأشعّة جاهزة " + new string('y', 200).Replace("yyyyy", "yyyy ");
			var s = AskChatSearchHandler.Snippet(body, null, ChatSearchText.Terms("اشعه"));
			Assert.Contains("الأشعّة", s);
			Assert.StartsWith("… ", s); Assert.EndsWith(" …", s);
		}

		[Fact]
		public void A_short_message_is_shown_whole_and_an_attachment_by_its_name()
		{
			Assert.Equal("موعد الأشعة غدا", AskChatSearchHandler.Snippet("موعد   الأشعة\nغدا", null, ChatSearchText.Terms("اشعه")));
			Assert.Equal("تقرير الأشعة.pdf", AskChatSearchHandler.Snippet(null, "تقرير الأشعة.pdf", ChatSearchText.Terms("تقرير")));
		}

		[Fact]
		public void A_message_without_a_thread_links_to_the_conversation_and_the_message()
			=> Assert.Equal("/Chat?c=9&m=3", AskChatSearchHandler.Link(new ChatSearchHitDto { ConversationId = 9, MessageId = 3 }));

		[Theory]
		[InlineData(0.5, true, "الآن")]
		[InlineData(5, true, "منذ 5 د")]
		[InlineData(180, true, "منذ 3 س")]
		[InlineData(1500, true, "أمس")]
		[InlineData(5, false, "5 min ago")]
		[InlineData(4000, false, "2026-12-23")]
		public void The_age_needs_no_time_zone(double minutesAgo, bool ar, string expected)
		{
			var now = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);
			Assert.Equal(expected, AskChatSearchHandler.Age(now.AddMinutes(-minutesAgo), now, ar));
		}

		// ---- a non-member gets nothing: hyper1 (1042) asking for words 1014 wrote ----------------
		[Fact]
		public void A_person_asking_for_words_from_a_conversation_they_are_not_in_gets_nothing()
		{
			const int Company = 1, Writer = 1014, Cairo = 20, Hyper = 1042;
			var convs = new List<Conversation>
			{
				new() { ID = 9, CompanyID = Company, Kind = "Direct" },                     // 1014 and 20
				new() { ID = 10, CompanyID = 2, Kind = "Group", Title = "elsewhere" },      // another company, crafted row for 1042
				new() { ID = 11, CompanyID = Company, Kind = "Direct" },                    // 1042 and 20, the word not in it
			};
			var members = new List<ConversationMember>
			{
				new() { ConversationId = 9, EmployeeId = Writer }, new() { ConversationId = 9, EmployeeId = Cairo },
				new() { ConversationId = 10, EmployeeId = Hyper }, new() { ConversationId = 10, EmployeeId = Writer },
				new() { ConversationId = 11, EmployeeId = Hyper }, new() { ConversationId = 11, EmployeeId = Cairo },
			};
			int id = 0;
			ChatMessage Msg(int conv, int by, string body) => new() { ID = ++id, ConversationId = conv, SenderEmployeeId = by, Body = body, CreatedAt = DateTime.UtcNow, SearchText = ChatSearchText.Build(body, null) };
			var msgs = new List<ChatMessage> { Msg(9, Writer, "سعر الزعفران الجديد"), Msg(10, Writer, "الزعفران وصل"), Msg(11, Hyper, "موعد التسليم") };

			List<ChatMessage> Run(int me)
			{
				var q = new ChatSearchQuery { Q = "الزعفران", PageSize = AskChatSearchHandler.PageSize };
				var terms = ChatSearchText.Terms(q.Q);
				Assert.True(ChatSearchFilter.Asks(q, terms));
				var reach = ChatSearchFilter.Reach(members.AsQueryable(), convs.AsQueryable(), Company, me);
				return ChatSearchFilter.Apply(msgs.AsQueryable(), reach, q, terms).ToList();
			}

			Assert.Empty(Run(Hyper));                                     // not in 9; 10 is another company
			Assert.Equal(new[] { 9 }, Run(Writer).Select(m => m.ConversationId));
			Assert.Equal(new[] { 9 }, Run(Cairo).Select(m => m.ConversationId));
		}

		// ---- source pins -------------------------------------------------------------------------
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "BL", "Platform", "Ai", "AskChatSearchHandler.cs"))) return d.FullName;
			throw new DirectoryNotFoundException("AskChatSearchHandler.cs");
		}
		private static string Source(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

		[Fact]
		public void The_handler_has_no_store_and_no_model_of_its_own()
		{
			var src = Source("CrossBuy/BL/Platform/Ai/AskChatSearchHandler.cs");
			foreach (var banned in new[] { "CrossDbContext", "_db", "DbSet", "FromSql", "ExecuteSql", "ILocalChat", "IAiService", "HttpClient", "ILogger", "IAskRefusalLog" })
				Assert.DoesNotContain(banned, src);
			Assert.Single(Regex.Matches(src, @"_chat\.\w+\(").Cast<Match>());
			Assert.Contains("_chat.SearchAsync(new ChatSearchQuery { Q = q, PageSize = PageSize })", src);
		}

		[Fact]
		public void It_is_registered_once_as_a_question()
		{
			var program = Source("CrossBuy/Program.cs");
			Assert.Single(Regex.Matches(program, @"AddScoped<CrossBuy\.BL\.Platform\.Ai\.IAskHandler, CrossBuy\.BL\.Platform\.Ai\.AskChatSearchHandler>\(\);").Cast<Match>());
		}

		// ---- the phrases select this question and no other -------------------------------------
		[Fact]
		public void No_other_question_in_the_catalogue_uses_these_phrases()
		{
			var mine = AskChatSearchHandler.Phrases.Select(AskSearch.Normalise).ToList();
			var dir = Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai");
			var clashes = new List<string>();
			foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
			{
				if (file.EndsWith("AskChatSearchHandler.cs", StringComparison.Ordinal)) continue;
				foreach (Match lit in Regex.Matches(File.ReadAllText(file), "\"([^\"\\\\\\r\\n]{2,80})\""))
				{
					var n = AskSearch.Normalise(lit.Groups[1].Value);
					foreach (var p in mine)
						if (n.Contains(p, StringComparison.Ordinal) || (n.Length >= 4 && p == n))
							clashes.Add(Path.GetFileName(file) + ": \"" + lit.Groups[1].Value + "\" ~ \"" + p + "\"");
				}
			}
			Assert.True(clashes.Count == 0, string.Join("\n", clashes));
		}

		[Theory]
		[InlineData("ابحث في محادثاتي عن موعد الأشعة")]
		[InlineData("ابحث في رسائلي عن الفاتورة")]
		[InlineData("مين كتب عن الزعفران في الشات")]
		[InlineData("search my chats for the invoice")]
		public void The_keyword_matcher_picks_this_question(string asked)
		{
			var others = new IAskHandler[] { Make().H };
			var choice = new KeywordIntentResolver().ChooseAsync(asked, others).GetAwaiter().GetResult();
			Assert.Equal(AskChatSearchHandler.IntentId, choice.Intent);
		}
	}
}
