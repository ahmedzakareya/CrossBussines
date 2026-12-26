using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Chat;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Communication
{
	/// <summary>
	/// The ONE normaliser chat search uses, on both sides: what a message is stored as (ChatMessages.SearchText) and what
	/// a typed search is turned into are built by the same two functions here, so the column and the query cannot drift.
	/// </summary>
	/// <remarks>
	/// No rule of its own: <see cref="ArabicText.Fold"/> (diacritics, tatweel, invisible marks, punctuation as a gap,
	/// أ/إ/آ→ا, ى→ي, ة→ه, Latin lower case), then every word through <see cref="ArabicLexicon.NameSafeStem"/> — the
	/// article and the forms it fuses into («ال», «وال», «بال», «لل» …) and the attached endings come off, never a bare
	/// one-letter preposition, so a NAME in a message survives («ليان» stays «ليان»), and nothing leaves fewer than three
	/// letters («الي» stays a word). «المستشفى», «مستشفى», «بالمستشفى» and «المستشفي» are one word; so are «فاتورة»,
	/// «الفاتوره» and «فاتورتي». Only Arabic-Indic digits are added here (as Western ones). The stored form is those words
	/// with a space at each end, and a typed word is matched anywhere inside a stored one, as the old search did.
	///
	/// CHANGING THESE RULES makes every stored row stale. Clear the column (UPDATE dbo.ChatMessages SET SearchText = NULL)
	/// and the search fills it again from the message itself (<see cref="FillAsync"/>): the column is an index, never
	/// the record.
	/// </remarks>
	public static class ChatSearchText
	{
		/// The shortest term a search runs on: one letter is a scan of everything the caller can reach.
		public const int MinTerm = 2;

		/// One folded word, normalised: the lexicon's name-safe stem (no second copy of the clitic rules).
		public static string Word(string folded) => string.IsNullOrEmpty(folded) ? "" : ArabicLexicon.NameSafeStem(folded);

		/// The normalised words of a text, in order.
		public static List<string> Words(string? text)
		{
			var folded = ArabicText.Fold(Digits(text));
			if (folded.Length == 0) return new();
			return folded.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Word).Where(w => w.Length > 0).ToList();
		}

		/// What a message is stored as: its text, its file's name and its voice transcript, normalised. NULL only for a
		/// message with neither text nor a file name; one whose text folds to nothing (only punctuation) is stored as one
		/// space, so it counts as filled and matches no term.
		public static string? Build(string? body, string? attachmentName, string? transcript = null)
		{
			var words = new List<string>();
			words.AddRange(Words(body));
			words.AddRange(Words(attachmentName));
			words.AddRange(Words(transcript));
			if (words.Count == 0) return string.IsNullOrEmpty(body) && string.IsNullOrEmpty(attachmentName) ? null : " ";
			return " " + string.Join(' ', words) + " ";
		}

		/// What a typed search is turned into: its distinct normalised words, each of at least <see cref="MinTerm"/>
		/// letters. A message matches when its stored text holds every one of them.
		public static List<string> Terms(string? q)
			=> Words(q).Where(w => w.Length >= MinTerm).Distinct(StringComparer.Ordinal).ToList();

		private static string Digits(string? s)
		{
			if (string.IsNullOrEmpty(s)) return "";
			var sb = new StringBuilder(s.Length);
			foreach (var ch in s)
				sb.Append(ch is >= '٠' and <= '٩' ? (char)('0' + (ch - '٠')) : ch is >= '۰' and <= '۹' ? (char)('0' + (ch - '۰')) : ch);
			return sb.ToString();
		}

		/// <summary>
		/// The message's stored text, from the message and its finished transcript. Every writer that changes what a
		/// message says calls this (or <see cref="Build"/> when it knows there is no transcript yet).
		/// </summary>
		public static async Task RefreshAsync(CrossDbContext db, ChatMessage m, CancellationToken ct = default)
		{
			if (m.DeletedAt != null) { m.SearchText = null; return; }
			string? heard = m.ID > 0
				? await db.Set<ChatTranscript>().AsNoTracking().Where(t => t.MessageId == m.ID && t.Status == "done").Select(t => t.Text).FirstOrDefaultAsync(ct)
				: null;
			m.SearchText = Build(m.Body, m.AttachmentName, heard);
		}

		/// <summary>The rows a fill may index: unfilled, live, with something to find, and ONLY in the given reach (the
		/// searcher's member conversations inside the company: ChatSearchFilter.Reach). Pinned by ChatSearchTests.</summary>
		public static IQueryable<ChatMessage> FillCandidates(IQueryable<ChatMessage> msgs, IQueryable<int> reach)
			=> msgs.Where(m => reach.Contains(m.ConversationId) && m.SearchText == null && m.DeletedAt == null && (m.Body != null || m.AttachmentName != null));

		/// <summary>
		/// Rows written before the column existed (or cleared after a rule change) are filled before a search reads
		/// them, in the caller's own conversations only, a batch at a time. Its own short unit of work, apart from the
		/// search: every row is one UPDATE of SearchText alone, guarded on SearchText IS NULL, through no tracked entity,
		/// so it touches no edit mark, no UpdatedAt and nothing else a writer owns, and a row filled meanwhile is left as
		/// it is. Idempotent. The caller treats a failure here as no fill, never as a failed search.
		/// </summary>
		public static async Task<int> FillAsync(CrossDbContext db, IQueryable<int> reach, CancellationToken ct = default)
		{
			int filled = 0;
			for (int round = 0; round < 20; round++)
			{
				var rows = await FillCandidates(db.ChatMessages.AsNoTracking(), reach)
					.OrderBy(m => m.ID).Take(500)
					.Select(m => new { m.ID, m.Body, m.AttachmentName }).ToListAsync(ct);
				if (rows.Count == 0) break;
				var ids = rows.Select(r => r.ID).ToList();
				var heard = await db.Set<ChatTranscript>().AsNoTracking().Where(t => ids.Contains(t.MessageId) && t.Status == "done")
					.Select(t => new { t.MessageId, t.Text }).ToListAsync(ct);
				var byId = heard.GroupBy(h => h.MessageId).ToDictionary(g => g.Key, g => g.First().Text);
				foreach (var r in rows)
				{
					var text = Build(r.Body, r.AttachmentName, byId.GetValueOrDefault(r.ID)) ?? " ";
					filled += await db.ChatMessages.Where(m => m.ID == r.ID && m.SearchText == null && m.DeletedAt == null)
						.ExecuteUpdateAsync(u => u.SetProperty(m => m.SearchText, text), ct);
				}
				if (rows.Count < 500) break;
			}
			return filled;
		}
	}
}
