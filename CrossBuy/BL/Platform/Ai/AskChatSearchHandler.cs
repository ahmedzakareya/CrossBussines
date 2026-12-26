using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Communication;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// "Find the message about …" — chat search from the assistant (p135).
	//
	// NO SECOND SEARCH PATH. The handler holds IChatService and nothing else: no DbContext, no query of
	// its own. Every refusal the chat screen applies is applied here because it IS the chat screen's
	// search: ChatService.SearchAsync resolves the scope itself, checks Communication read, narrows to the
	// conversations the asker is a member of inside the resolved company, and refuses a one-letter query.
	// The assistant therefore never sees more than the person sees in their own Find box.
	//
	// SNIPPETS, NEVER CONVERSATIONS. A hit is a sender, the conversation as the asker names it, an age and
	// a short excerpt around the first matched word, with a link that opens THAT message in the chat
	// (the same ?c=&m= link the chat already honours). The full body never leaves this file.
	//
	// NOTHING HERE GOES TO A MODEL. The rows and the sentence are built by this handler; a language model,
	// when one is wired, only ever chose the intent.
	//
	// NOTHING FOUND IS AN ANSWER, NOT A REFUSAL. AskService writes the typed question of every refusal to
	// the refusal log on disk. What a person searched their own messages for is not a gap in the
	// catalogue and must not land in that file, so an empty search answers (Answered = true, no rows).
	// The one refusal left is the ask-back when no words were given, and then the question holds only
	// this intent's own keywords. No subject is remembered either: the search words stay in the turn.
	// =================================================================================================
	public sealed class AskChatSearchHandler : IAskHandler
	{
		public const string IntentId = "comm.chat-search";
		public const int PageSize = 10;
		public const int SnippetLength = 120;

		private readonly IChatService _chat;

		public AskChatSearchHandler(IChatService chat)
			=> _chat = chat ?? throw new ArgumentNullException(nameof(chat));

		public string Intent => IntentId;
		public string Module => EntityRegistry.ScopeCommunication;
		public string Action => "read";
		public IReadOnlyCollection<string> Parameters { get; } = new[] { "q" };

		public AskText Description => AskText.Of(
			"البحث في رسائل محادثاتك أنت: من كتب، وفي أي محادثة، ومتى، مع مقتطف ورابط يفتح الرسالة",
			"Search the messages of your own conversations: who wrote it, where, when, with an excerpt and a link to the message",
			"Rechercher dans les messages de vos propres conversations : auteur, conversation, date, extrait et lien vers le message");

		public AskText Example => AskText.Of(
			"ابحث في محادثاتي عن موعد الاجتماع",
			"Search my chats for the meeting time",
			"Rechercher dans mes discussions l'heure de la réunion");

		// PHRASES, NOT WORDS. «رسالة» alone is in the hospital's recall vocabulary («رسائل الاستدعاء») and
		// «ابحث» / "search" are courtesy words every surface strips; a phrase that says WHERE to look
		// («في محادثاتي», "in my chats") belongs to no other question. Every part of a matched phrase is
		// dropped from what is searched for, so «ابحث في رسائلي عن الفاتورة» searches for «الفاتورة».
		// Pinned against the rest of the catalogue by AskChatSearchTests.
		public static readonly string[] Phrases =
		{
			"ابحث في المحادثات", "ابحث في محادثاتي", "ابحث في الرسائل", "ابحث في رسائلي", "ابحث في الشات",
			"ابحث في الدردشة", "دور في الشات", "دور في رسائلي",
			"في المحادثات", "في محادثاتي", "في رسائلي", "في الرسائل", "في الشات", "في الدردشة",
			"رسالة عن", "رسالة فيها", "رسائل عن",
			"مين كتب", "مين قال",   // not «من قال»: the matcher reads inside words, and «من قالب» is a radiology instruction
			"search my chats", "search my messages", "search chats", "search messages",
			"in my chats", "in my messages", "in chat", "in the chat", "who wrote", "who said",
		};
		public IReadOnlyCollection<string> Keywords => Phrases;

		public async Task<AskAnswer> AnswerAsync(AskRequest request, AskScope scope, CancellationToken ct = default)
		{
			request.Parameters.TryGetValue("q", out var q);
			q = (q ?? "").Trim();
			var terms = ChatSearchText.Terms(q);
			if (terms.Count == 0)
				return new AskAnswer
				{
					Answered = false,
					Refusal = AskRefusal.NoData,
					NeedsParameter = "q",
					Spoken = AskText.Of("عمَّ تبحث في محادثاتك؟", "What should I look for in your chats?", "Que dois-je chercher dans vos discussions ?"),
				};

			var page = await _chat.SearchAsync(new ChatSearchQuery { Q = q, PageSize = PageSize });
			var now = DateTime.UtcNow;
			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			var rows = page.Items.Select(h => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["name"] = string.IsNullOrEmpty(h.ConversationTitle) || h.ConversationTitle == h.SenderName
					? h.SenderName
					: h.SenderName + " · " + h.ConversationTitle,
				["code"] = Snippet(h.Body, h.AttachmentName, terms),
				["onHandText"] = Age(h.CreatedAt, now, isAr),
				["photo"] = h.SenderAvatar,
				["href"] = Link(h),
			}).ToList();

			var provenance = new AskProvenance
			{
				CompanyId = scope.CompanyId,
				Sources = new[] { "ChatMessages" },
				Authority = "communication:read",
			};

			if (rows.Count == 0)
				return new AskAnswer
				{
					Answered = true,
					IsRecordList = true,
					Provenance = provenance,
					Spoken = AskText.Of("لم أجد رسالة بهذه الكلمات في محادثاتك.",
						"I found no message with those words in your conversations.",
						"Je n'ai trouvé aucun message avec ces mots dans vos conversations."),
				};

			var n = rows.Count.ToString(CultureInfo.InvariantCulture);
			return new AskAnswer
			{
				Answered = true,
				IsRecordList = true,
				Rows = rows,
				Provenance = provenance,
				Spoken = page.HasMore
					? AskText.Of($"أحدث الرسائل المطابقة في محادثاتك: {n}، وهناك غيرها.",
						$"Here are the newest {n} matching messages in your conversations; there are more.",
						$"Voici les {n} messages correspondants les plus récents ; il y en a d'autres.")
					: AskText.Of($"الرسائل المطابقة في محادثاتك: {n}، الأحدث أولًا.",
						$"I found {n} matching messages in your conversations, newest first.",
						$"J'ai trouvé {n} messages correspondants, du plus récent au plus ancien."),
			};
		}

		/// The chat's own deep link: it opens the conversation, scrolls to the message, and opens its thread.
		public static string Link(ChatSearchHitDto h)
			=> "/Chat?c=" + h.ConversationId.ToString(CultureInfo.InvariantCulture)
				+ "&m=" + h.MessageId.ToString(CultureInfo.InvariantCulture)
				+ (h.ThreadRootId is int t ? "&thread=" + t.ToString(CultureInfo.InvariantCulture) : "");

		/// At most SnippetLength characters of the message, around the first searched word; an attachment
		/// with no text shows its file name. Never the whole of a long message.
		public static string Snippet(string? body, string? attachmentName, IReadOnlyList<string> terms)
		{
			var text = Squash(body);
			if (text.Length == 0) { var a = Squash(attachmentName); return a.Length > SnippetLength ? a[..SnippetLength] + " …" : a; }
			if (text.Length <= SnippetLength) return text;

			// Fold the text one character at a time, keeping where each folded character came from, so a
			// match on the folded form («اشعه») points back into what was written («الأشعة»).
			var folded = new StringBuilder(text.Length);
			var from = new List<int>(text.Length);
			for (int i = 0; i < text.Length; i++)
			{
				var f = ArabicText.Fold(text[i].ToString());
				if (f.Length == 0) { if (char.IsWhiteSpace(text[i]) || char.IsPunctuation(text[i])) { folded.Append(' '); from.Add(i); } continue; }
				foreach (var ch in f) { folded.Append(ch); from.Add(i); }
			}
			var hay = folded.ToString();
			int at = -1;
			foreach (var t in terms)
			{
				var k = hay.IndexOf(t, StringComparison.Ordinal);
				if (k >= 0 && (at < 0 || k < at)) at = k;
			}
			int pos = at < 0 ? 0 : from[at];

			int start = Math.Max(0, pos - SnippetLength / 3);
			if (start > 0) { var sp = text.LastIndexOf(' ', start); start = sp >= 0 && start - sp < 15 ? sp + 1 : start; }
			int end = Math.Min(text.Length, start + SnippetLength);
			if (end < text.Length) { var sp = text.LastIndexOf(' ', end, end - start); if (sp > start + SnippetLength / 2) end = sp; }
			return (start > 0 ? "… " : "") + text[start..end].Trim() + (end < text.Length ? " …" : "");
		}

		private static string Squash(string? s)
			=> string.IsNullOrWhiteSpace(s) ? "" : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

		/// How long ago, which needs no time zone: messages are stored in UTC and the product has no zone per
		/// company. Older than two days is the date alone (Western digits, invariant, no RLM).
		public static string Age(DateTime createdUtc, DateTime nowUtc, bool isAr)
		{
			var d = nowUtc - createdUtc;
			if (d < TimeSpan.Zero) d = TimeSpan.Zero;
			string N(double v) => ((int)v).ToString(CultureInfo.InvariantCulture);
			if (d.TotalMinutes < 1) return isAr ? "الآن" : "just now";
			if (d.TotalHours < 1) return isAr ? $"منذ {N(d.TotalMinutes)} د" : $"{N(d.TotalMinutes)} min ago";
			if (d.TotalDays < 1) return isAr ? $"منذ {N(d.TotalHours)} س" : $"{N(d.TotalHours)} h ago";
			if (d.TotalDays < 2) return isAr ? "أمس" : "yesterday";
			return createdUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		}
	}
}
