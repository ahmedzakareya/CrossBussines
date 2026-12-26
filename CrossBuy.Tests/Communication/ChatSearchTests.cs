using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.Models.Context.Chat;
using Xunit;

namespace CrossBuy.Tests.Communication
{
	// =============================================================================================
	// CHAT SEARCH (SQL-184, gap P1.1) — database-free.
	//
	// The normaliser is pinned on the Arabic variants a person really types. The predicate (ChatSearchFilter) is run over
	// plain lists, which is how its membership rule is proved without a store: a conversation the caller is not in, one in
	// another company with a crafted membership row, a public channel they never joined, and one that does not exist all
	// give the same empty answer. Paging is pinned with no total cap. The writers are pinned on their source: every new
	// message is built with its search text, and every deletion clears it.
	// The refusals before the store (length, scope, authority) are ChatSearchGuardTests', which run SearchAsync through
	// SearchMessagesAsync.
	// =============================================================================================
	public class ChatSearchTests
	{
		// ---- the one normaliser ------------------------------------------------------------------
		[Theory]
		[InlineData("الأشعة", "اشعه")]
		[InlineData("مستوى", "مستوي")]
		[InlineData("إسراء", "اسراء")]
		[InlineData("آمنة", "امنه")]
		[InlineData("فاتورتي", "الفاتورة")]
		[InlineData("فاتورة", "فاتوره")]
		[InlineData("مستشفى", "مستشفي")]
		[InlineData("المستشفى", "مستشفى")]
		[InlineData("المستشفى", "مستشفي")]
		[InlineData("مُسْتَشْفَى", "مستشفى")]
		[InlineData("مستـــشفى", "مستشفى")]
		[InlineData("Invoice", "INVOICE")]
		[InlineData("٢٠٢٦", "2026")]
		public void Variants_a_person_types_are_one_term(string typed, string other)
			=> Assert.Equal(ChatSearchText.Terms(typed), ChatSearchText.Terms(other));

		[Fact]
		public void A_three_letter_word_keeps_its_al_and_a_longer_one_drops_it()
		{
			Assert.Equal(new[] { "الي" }, ChatSearchText.Terms("إلى"));
			Assert.Equal(new[] { "قسم" }, ChatSearchText.Terms("القسم"));
			Assert.Equal(ChatSearchText.Terms("مستشفى"), ChatSearchText.Terms("بالمستشفى"));
		}

		[Theory]
		[InlineData("ليان")] [InlineData("بيان")] [InlineData("لمياء")] [InlineData("سالم")]
		public void A_name_keeps_its_first_letter(string name)
			=> Assert.StartsWith(ArabicText.Fold(name)[..2], ChatSearchText.Terms(name)[0]);

		[Fact]
		public void Two_names_that_share_an_ending_stay_two()
			=> Assert.NotEqual(ChatSearchText.Terms("ليان"), ChatSearchText.Terms("بيان"));

		[Fact]
		public void The_word_rule_is_the_lexicons_not_a_second_copy()
		{
			foreach (var w in new[] { "المستشفى", "والفاتورة", "للمرضى", "بيان", "تقارير" })
				Assert.Equal(ArabicLexicon.NameSafeStem(ArabicText.Fold(w)), ChatSearchText.Terms(w)[0]);
			Assert.DoesNotContain("\"ال\"", Source("BL/Communication/ChatSearchText.cs"));
		}

		[Theory]
		[InlineData("زرت المستشفى اليوم", "مستشفي")]
		[InlineData("زرت مستشفى السلام", "المستشفى")]
		[InlineData("والمستشفى قريب", "مستشفى")]
		[InlineData("الفاتورة رقم ١٢٣", "فاتوره 123")]
		[InlineData("أرسلت التقرير", "ارسلت")]
		[InlineData("Monthly REPORT", "report")]
		public void The_stored_text_holds_every_term_of_a_variant(string message, string typed)
		{
			var stored = ChatSearchText.Build(message, null)!;
			var terms = ChatSearchText.Terms(typed);
			Assert.NotEmpty(terms);
			Assert.All(terms, t => Assert.Contains(t, stored, StringComparison.Ordinal));
		}

		[Fact]
		public void The_file_name_and_the_transcript_are_found_too()
		{
			var stored = ChatSearchText.Build(null, "تقرير_المختبر.pdf", "النتيجة طبيعية")!;
			Assert.Contains(ChatSearchText.Terms("مختبر")[0], stored, StringComparison.Ordinal);
			Assert.Contains(ChatSearchText.Terms("طبيعيه")[0], stored, StringComparison.Ordinal);
		}

		[Fact]
		public void Nothing_to_find_is_null_and_punctuation_only_is_filled_but_matches_nothing()
		{
			Assert.Null(ChatSearchText.Build(null, null));
			Assert.Null(ChatSearchText.Build("", null));
			Assert.Equal(" ", ChatSearchText.Build("؟!...", null));
			Assert.Empty(ChatSearchText.Terms("؟!"));
			Assert.Empty(ChatSearchText.Terms("ا"));
		}

		[Fact]
		public async Task A_deleted_message_is_cleared_without_reading_anything()
		{
			// a null store on purpose: clearing a deleted message must not need one
			var m = new ChatMessage { ID = 5, Body = null, AttachmentName = "x.pdf", SearchText = " x pdf ", DeletedAt = DateTime.UtcNow };
			await ChatSearchText.RefreshAsync(null!, m);
			Assert.Null(m.SearchText);
		}

		// ---- the predicate, over plain lists -----------------------------------------------------
		private const int Me = 20, Other = 21, Company = 1;

		private sealed class World
		{
			public List<Conversation> Convs = new()
			{
				new Conversation { ID = 1, CompanyID = Company, Kind = "Direct" },                    // mine
				new Conversation { ID = 2, CompanyID = Company, Kind = "Group", Title = "private" },  // not mine
				new Conversation { ID = 3, CompanyID = 2, Kind = "Group", Title = "elsewhere" },      // another company, crafted membership
				new Conversation { ID = 4, CompanyID = Company, Kind = "Group", Title = "channel", IsPublic = true },   // public, never joined
				new Conversation { ID = 5, CompanyID = Company, Kind = "Group", Title = "team" },      // mine
			};
			public List<ConversationMember> Members = new()
			{
				new ConversationMember { ConversationId = 1, EmployeeId = Me }, new ConversationMember { ConversationId = 1, EmployeeId = Other },
				new ConversationMember { ConversationId = 2, EmployeeId = Other },
				new ConversationMember { ConversationId = 3, EmployeeId = Me },
				new ConversationMember { ConversationId = 4, EmployeeId = Other },
				new ConversationMember { ConversationId = 5, EmployeeId = Me }, new ConversationMember { ConversationId = 5, EmployeeId = Other },
			};
			public List<ChatMessage> Msgs = new();
			private int _id;
			public ChatMessage Add(int conv, int sender, string? body, DateTime? at = null, string? attType = null, string? attName = null, bool deleted = false)
			{
				var m = new ChatMessage
				{
					ID = ++_id, ConversationId = conv, SenderEmployeeId = sender, Body = body, AttachmentType = attType, AttachmentName = attName,
					AttachmentPath = attType == null ? null : "/Chat/Attachment/" + (_id), CreatedAt = at ?? new DateTime(2026, 12, 1).AddMinutes(_id),
					SearchText = ChatSearchText.Build(body, attName),
				};
				if (deleted) { m.DeletedAt = m.CreatedAt; m.Body = null; m.AttachmentPath = null; m.SearchText = null; }
				Msgs.Add(m); return m;
			}
			public List<ChatMessage> Run(ChatSearchQuery q, int me = Me, int company = Company)
			{
				var terms = ChatSearchText.Terms(q.Q);
				if (!ChatSearchFilter.Asks(q, terms)) return new();
				var reach = ChatSearchFilter.Reach(Members.AsQueryable(), Convs.AsQueryable(), company, me);
				var (skip, take, _, _) = ChatSearchFilter.Window(q);
				return ChatSearchFilter.Apply(Msgs.AsQueryable(), reach, q, terms).OrderByDescending(m => m.ID).Skip(skip).Take(take).ToList();
			}
		}

		private static World Hospital()
		{
			var w = new World();
			foreach (var c in new[] { 1, 2, 3, 4, 5 }) w.Add(c, Other, "موعد في المستشفى غدا");
			return w;
		}

		[Fact]
		public void Only_conversations_I_am_in_inside_my_company_are_searched()
		{
			var hits = Hospital().Run(new ChatSearchQuery { Q = "مستشفي" });
			Assert.Equal(new[] { 5, 1 }, hits.Select(h => h.ConversationId));   // not 2 (not mine), 3 (other company), 4 (public, not joined)
		}

		[Fact]
		public void A_conversation_I_am_not_in_and_one_that_does_not_exist_answer_the_same()
		{
			var w = Hospital();
			var notMine = w.Run(new ChatSearchQuery { Q = "مستشفى", ConversationId = 2 });
			var otherCompany = w.Run(new ChatSearchQuery { Q = "مستشفى", ConversationId = 3 });
			var publicChannel = w.Run(new ChatSearchQuery { Q = "مستشفى", ConversationId = 4 });
			var missing = w.Run(new ChatSearchQuery { Q = "مستشفى", ConversationId = 999 });
			Assert.Empty(notMine); Assert.Empty(otherCompany); Assert.Empty(publicChannel); Assert.Empty(missing);
			Assert.Single(w.Run(new ChatSearchQuery { Q = "مستشفى", ConversationId = 1 }));
		}

		[Fact]
		public void The_non_member_finds_nothing_where_the_member_finds_the_message()
		{
			var w = new World();
			w.Add(2, Other, "الفاتورة جاهزة");
			Assert.Empty(w.Run(new ChatSearchQuery { Q = "فاتوره" }, me: Me));
			Assert.Single(w.Run(new ChatSearchQuery { Q = "فاتوره" }, me: Other));
		}

		[Theory]
		[InlineData("الأشعة")] [InlineData("اشعه")] [InlineData("الفاتورة")] [InlineData("فاتوره")] [InlineData("مستشفى")] [InlineData("المستشفي")]
		public void Every_variant_finds_the_same_messages(string typed)
		{
			var w = new World();
			w.Add(1, Other, "نتيجة الأشعة مع فاتورة المستشفى");
			w.Add(5, Other, "اشعه: الفاتوره من مستشفي السلام");
			w.Add(5, Other, "لا علاقة");
			Assert.Equal(new[] { 2, 1 }, w.Run(new ChatSearchQuery { Q = typed }).Select(m => m.ID));
		}

		[Fact]
		public void Every_word_must_be_present()
		{
			var w = new World();
			w.Add(1, Other, "فاتورة المستشفى");
			w.Add(1, Other, "فاتورة الصيدلية");
			Assert.Equal(new[] { 1 }, w.Run(new ChatSearchQuery { Q = "الفاتورة مستشفى" }).Select(m => m.ID));
		}

		[Fact]
		public void The_fill_never_reaches_outside_my_conversations_and_my_company()
		{
			var w = Hospital();                                    // one message in each of conversations 1..5
			foreach (var m in w.Msgs) m.SearchText = null;          // as before SQL-184
			w.Add(1, Other, "حذفت", deleted: true);
			w.Add(5, Other, null);                                  // nothing to find
			var reach = ChatSearchFilter.Reach(w.Members.AsQueryable(), w.Convs.AsQueryable(), Company, Me);
			var picked = ChatSearchText.FillCandidates(w.Msgs.AsQueryable(), reach).Select(m => m.ConversationId).OrderBy(c => c).ToList();
			Assert.Equal(new[] { 1, 5 }, picked);                   // not 2 (not mine), 3 (crafted row, other company), 4 (public channel)
			var otherCompany = ChatSearchFilter.Reach(w.Members.AsQueryable(), w.Convs.AsQueryable(), 2, Me);
			Assert.Equal(new[] { 3 }, ChatSearchText.FillCandidates(w.Msgs.AsQueryable(), otherCompany).Select(m => m.ConversationId).ToList());
			w.Msgs[0].SearchText = ChatSearchText.Build(w.Msgs[0].Body, null);
			Assert.Equal(new[] { 5 }, ChatSearchText.FillCandidates(w.Msgs.AsQueryable(), reach).Select(m => m.ConversationId).ToList());   // a filled row is not read again
		}

		[Fact]
		public void The_fill_writes_only_the_search_text_and_a_failure_never_fails_the_search()
		{
			var fill = Source("BL/Communication/ChatSearchText.cs");
			int a = fill.IndexOf("public static async Task<int> FillAsync", StringComparison.Ordinal);
			var body = fill[a..fill.IndexOf("return filled;", a, StringComparison.Ordinal)];
			Assert.Contains(".ExecuteUpdateAsync(u => u.SetProperty(m => m.SearchText, text), ct)", body);
			Assert.Equal(1, Regex.Matches(body, @"SetProperty\(").Count);
			Assert.DoesNotContain("SaveChanges", body);
			Assert.Contains("m.SearchText == null && m.DeletedAt == null", body);   // a row filled or deleted meanwhile is left alone
			var chat = Source("BL/ChatService.cs");
			Assert.Contains("try { await ChatSearchText.FillAsync(_db, reach); }", chat);
			Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException)", chat);
		}

		[Fact]
		public void Deleted_messages_are_not_found()
		{
			var w = new World();
			w.Add(1, Other, "المستشفى", deleted: true);
			Assert.Empty(w.Run(new ChatSearchQuery { Q = "مستشفى" }));
		}

		[Fact]
		public void Person_dates_and_attachment_filters_narrow()
		{
			var w = new World();
			w.Add(1, Other, "تقرير", new DateTime(2026, 11, 30, 23, 0, 0));
			w.Add(1, Me, "تقرير", new DateTime(2026, 12, 1, 8, 0, 0));
			w.Add(5, Other, "تقرير", new DateTime(2026, 12, 2, 23, 59, 0), attType: "file", attName: "تقرير.pdf");
			w.Add(5, Other, null, new DateTime(2026, 12, 3), attType: "image", attName: "صورة.jpg");
			w.Add(5, Other, "انظر https://example.test", new DateTime(2026, 12, 3));
			Assert.Equal(new[] { 2 }, w.Run(new ChatSearchQuery { Q = "تقرير", FromEmployeeId = Me }).Select(m => m.ID));
			Assert.Equal(new[] { 3, 2 }, w.Run(new ChatSearchQuery { Q = "تقرير", FromDate = new DateTime(2026, 12, 1), ToDate = new DateTime(2026, 12, 2) }).Select(m => m.ID));
			Assert.Equal(new[] { 3 }, w.Run(new ChatSearchQuery { Q = "تقرير", Has = "file" }).Select(m => m.ID));
			Assert.Equal(new[] { 4 }, w.Run(new ChatSearchQuery { Has = "image" }).Select(m => m.ID));
			Assert.Equal(new[] { 5 }, w.Run(new ChatSearchQuery { Has = "link" }).Select(m => m.ID));
			Assert.Equal(new[] { 4, 3 }, w.Run(new ChatSearchQuery { Has = "any" }).Select(m => m.ID));
		}

		[Fact]
		public void A_filter_alone_searches_but_a_typed_letter_alone_does_not()
		{
			Assert.False(ChatSearchFilter.Asks(new ChatSearchQuery { Q = "" }, ChatSearchText.Terms("")));
			Assert.False(ChatSearchFilter.Asks(new ChatSearchQuery { Q = "ب", Has = "file" }, ChatSearchText.Terms("ب")));
			Assert.False(ChatSearchFilter.Asks(new ChatSearchQuery { Has = "anything" }, new List<string>()));
			Assert.True(ChatSearchFilter.Asks(new ChatSearchQuery { Has = "file" }, new List<string>()));
			Assert.True(ChatSearchFilter.Asks(new ChatSearchQuery { FromEmployeeId = 3 }, new List<string>()));
		}

		[Fact]
		public void Pages_reach_every_match_with_no_total_cap()
		{
			var w = new World();
			for (int i = 0; i < 250; i++) w.Add(i % 2 == 0 ? 1 : 5, Other, "المستشفى " + i);
			var seen = new List<int>();
			for (int page = 1; ; page++)
			{
				var q = new ChatSearchQuery { Q = "مستشفى", Page = page, PageSize = 40 };
				var (_, _, _, size) = ChatSearchFilter.Window(q);
				var rows = w.Run(q);
				bool more = rows.Count > size;
				seen.AddRange(rows.Take(size).Select(r => r.ID));
				if (!more) break;
				Assert.True(page < 20);
			}
			Assert.Equal(250, seen.Count);
			Assert.Equal(250, seen.Distinct().Count());
			Assert.Equal(seen.OrderByDescending(x => x), seen);
		}

		[Fact]
		public void The_page_window_is_bounded()
		{
			Assert.Equal((0, 31, 1, 30), ChatSearchFilter.Window(new ChatSearchQuery()));
			Assert.Equal((0, 101, 1, 100), ChatSearchFilter.Window(new ChatSearchQuery { PageSize = 5000 }));
			Assert.Equal((0, 2, 1, 1), ChatSearchFilter.Window(new ChatSearchQuery { PageSize = 0, Page = -3 }));
			Assert.Equal((60, 31, 3, 30), ChatSearchFilter.Window(new ChatSearchQuery { Page = 3 }));
		}

		// ---- the writers, on their source --------------------------------------------------------
		private static string Source(string rel)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", rel);
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException("CrossBuy/" + rel);
		}

		private static IEnumerable<string> BlSources()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
			{
				var bl = Path.Combine(d.FullName, "CrossBuy", "BL");
				if (Directory.Exists(bl) && File.Exists(Path.Combine(bl, "ChatService.cs")))
					return Directory.EnumerateFiles(Path.Combine(d.FullName, "CrossBuy"), "*.cs", SearchOption.AllDirectories)
						.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
			}
			throw new DirectoryNotFoundException("CrossBuy/BL");
		}

		[Fact]
		public void Every_new_message_is_built_with_its_search_text()
		{
			int found = 0;
			foreach (var f in BlSources())
			{
				var src = File.ReadAllText(f);
				foreach (Match m in Regex.Matches(src, @"new ChatMessage\s*\{"))
				{
					found++;
					int end = src.IndexOf("};", m.Index, StringComparison.Ordinal);
					Assert.True(src[m.Index..end].Contains("SearchText = ChatSearchText.Build(", StringComparison.Ordinal), Path.GetFileName(f) + " builds a chat message without its search text");
				}
			}
			Assert.True(found >= 2, "the two senders (ChatService, ChatPlusService) were not found");
		}

		[Fact]
		public void Every_deletion_clears_and_every_edit_and_transcript_refreshes_the_search_text()
		{
			foreach (var rel in new[] { "BL/ChatService.cs", "BL/Communication/ChatPlusService.cs" })
				foreach (var line in Source(rel).Split('\n').Where(l => Regex.IsMatch(l, @"\bm\.DeletedAt = ")))
					Assert.Contains("m.SearchText = null", line);
			var chat = Source("BL/ChatService.cs");
			int edit = chat.IndexOf("m.Body = newBody;", StringComparison.Ordinal);
			Assert.True(edit > 0);
			Assert.Contains("ChatSearchText.RefreshAsync(_db, m)", chat.Substring(edit, 200));
			Assert.Contains("ChatSearchText.RefreshAsync(", Source("BL/Communication/ChatTranscriber.cs"));
		}

		[Fact]
		public void Every_search_door_uses_the_one_search()
		{
			Assert.Contains("_chat.SearchAsync(", Source("Controllers/ChatController.Plus.cs"));
			Assert.Contains("_chat.SearchAsync(", Source("Controllers/Api/ChatApiController.cs"));
			Assert.Contains("SearchAsync(new ChatSearchQuery", Source("BL/ChatService.cs"));
			Assert.DoesNotContain("Body.Contains(term)", Source("BL/ChatService.cs"));
			Assert.DoesNotContain("FindAsync(int companyId", Source("BL/Communication/ChatPlusService.cs"));
		}

		[Fact]
		public void The_slice_adds_the_column_and_its_filtered_index()
		{
			var sql = HospitalSliceParity.Slice("chat_message_search_text.sql");
			Assert.Contains("ALTER TABLE dbo.ChatMessages ADD SearchText nvarchar(max) NULL;", sql);
			Assert.Contains("CREATE INDEX IX_ChatMessages_Search ON dbo.ChatMessages (ConversationId, ID)", sql);
			Assert.Contains("WHERE SearchText IS NOT NULL", sql);
			Assert.DoesNotContain("UPDATE dbo.ChatMessages", sql);   // the application fills rows: one normaliser
			Assert.Equal(typeof(string), typeof(ChatMessage).GetProperty(nameof(ChatMessage.SearchText))!.PropertyType);
		}
	}
}
