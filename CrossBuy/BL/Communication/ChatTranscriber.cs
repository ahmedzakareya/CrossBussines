using System.Text.Json;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Chat;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Communication
{
	// ==========================================================================================
	// SPEECH TO TEXT for voice messages (owner, 2026-11-19: approved, "start").
	//
	// The words of a voice message, ON REQUEST: someone who may read the message presses «النص»; the recording goes
	// to the internal AI service (crossbuy_ai /speech/transcribe, Whisper on this machine's processor) and the text
	// is stored, so the next reader gets it at once and the recording is never transcribed twice.
	//
	// The recording is PERSONAL DATA (a person's voice). It leaves .NET only through the egress policy, under its own
	// purpose (SpeechTranscription), and the policy lets that purpose — and only that one — carry personal data, and
	// only to an Internal destination. Who may ask is the caller's job: the controllers ask the chat's own authority
	// (communication "read" on that conversation) before calling here.
	// ==========================================================================================
	public sealed class ChatTranscriber
	{
		/// The policy carries at most 2 MB of JSON; base64 adds a third. 1.4 MB of opus is about three minutes.
		public const int MaxAudioBytes = 1_400_000;

		private readonly CrossDbContext _db;
		private readonly IAiService _ai;
		private readonly IAiEgressPolicy _egress;
		private readonly IAiProviderAuthority _providers;
		private readonly IConfiguration _config;
		private readonly IWebHostEnvironment _env;
		private readonly ILogger<ChatTranscriber> _log;
		private readonly CrossBuy.BL.Documents.IPlatformDocumentService _documents;   // §28b: voice notes kept as documents

		public ChatTranscriber(CrossDbContext db, IAiService ai, IAiEgressPolicy egress, IAiProviderAuthority providers, IConfiguration config, IWebHostEnvironment env, ILogger<ChatTranscriber> log,
			CrossBuy.BL.Documents.IPlatformDocumentService documents)
		{ _db = db; _ai = ai; _egress = egress; _providers = providers; _config = config; _env = env; _log = log; _documents = documents; }

		public sealed record Result(bool Ok, string Status, string? Text, string? Language, string? Code);

		/// The stored words of these messages (for the messages a reader just loaded).
		public static async Task<Dictionary<int, ChatTranscript>> StoredAsync(CrossDbContext db, IReadOnlyCollection<int> ids)
			=> ids.Count == 0 ? new() : await db.Set<ChatTranscript>().AsNoTracking().Where(t => ids.Contains(t.MessageId)).ToDictionaryAsync(t => t.MessageId);

		public async Task<Result> TranscribeAsync(int companyId, int meId, int messageId, CancellationToken ct)
		{
			var have = await _db.Set<ChatTranscript>().AsNoTracking().FirstOrDefaultAsync(t => t.MessageId == messageId, ct);
			if (have != null && have.Status != "failed") return From(have);

			var m = await _db.ChatMessages.AsNoTracking().Where(x => x.ID == messageId && x.DeletedAt == null)
				.Select(x => new { x.ConversationId, x.AttachmentPath, x.AttachmentType }).FirstOrDefaultAsync(ct);
			if (m == null || m.AttachmentType != "audio" || m.AttachmentPath == null) return new(false, "none", null, null, "not_a_voice_message");
			bool mine = await _db.Conversations.AsNoTracking().AnyAsync(c => c.ID == m.ConversationId && c.CompanyID == companyId, ct);
			if (!mine) return new(false, "none", null, null, "not_found");

			// §28b: a voice note kept on the document platform is opened through it (the platform asks the conversation's
			// rule again); one kept before the change is read by its path on the server
			byte[] bytes;
			var kept = ChatFileStore.FileIdOf(m.AttachmentPath) is int fid
				? await ChatFileStore.OpenDocumentAsync(_db, _documents, companyId, fid, ct) : null;
			if (kept != null) bytes = await ChatFileStore.ReadAllAsync(kept.Content, ct);
			else
			{
				var full = await ChatAttachmentFiles.ResolveAsync(_db, _env, companyId, m.AttachmentPath, ct);
				if (full == null) return new(false, "none", null, null, "file_missing");
				bytes = await File.ReadAllBytesAsync(full, ct);
			}
			if (bytes.Length > MaxAudioBytes) return From(await SaveAsync(new ChatTranscript { MessageId = messageId, CompanyId = companyId, Status = "too_long", RequestedByEmployeeId = meId }, ct));

			// The egress approval and the call are LocalSpeech's, shared with the clinic scribe and the page assistant.
			var heard = await LocalSpeech.TranscribeAsync(_ai, _egress, _providers, _config, companyId, bytes, null, ct);
			if (heard.Status == 0)
			{
				_log.LogInformation("Voice message {Id} not transcribed: egress denied ({Reason}).", messageId, heard.Refusal);
				return new(false, "none", null, null, "not_available");
			}
			if (heard.Status == -1)
			{
				// the service is down or took too long: nothing is stored, the next press tries again
				_log.LogWarning("Voice message {Id}: the speech service did not answer ({Kind}).", messageId, heard.Refusal);
				return new(false, "none", null, null, "not_available");
			}
			if (heard.Unavailable) return new(false, "none", null, null, "not_available");
			// longer than the service will take on (about a minute and a half: the reply must come inside our 120 s)
			if (heard.TooLong) return From(await SaveAsync(new ChatTranscript { MessageId = messageId, CompanyId = companyId, Status = "too_long", RequestedByEmployeeId = meId }, ct));
			if (!heard.Ok)
				return From(await SaveAsync(new ChatTranscript { MessageId = messageId, CompanyId = companyId, Status = "failed", Error = "http " + heard.Status, RequestedByEmployeeId = meId }, ct));

			var row = new ChatTranscript
			{
				MessageId = messageId, CompanyId = companyId, Status = "done", RequestedByEmployeeId = meId,
				Text = heard.Text,
				Language = heard.Language,
				Model = heard.Model,
				AudioSeconds = heard.AudioSeconds,
				WorkSeconds = heard.WorkSeconds,
			};
			return From(await SaveAsync(row, ct));
		}

		private async Task<ChatTranscript> SaveAsync(ChatTranscript row, CancellationToken ct)
		{
			row.CreatedAt = DateTime.UtcNow;
			var old = await _db.Set<ChatTranscript>().FirstOrDefaultAsync(t => t.MessageId == row.MessageId, ct);
			if (old != null) _db.Remove(old);
			_db.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				// two readers pressed at once: the other one's words are as good as these
				_db.ChangeTracker.Clear();
				return await _db.Set<ChatTranscript>().AsNoTracking().FirstAsync(t => t.MessageId == row.MessageId, ct);
			}
			// chat search (SQL-184): what was heard is found like what was typed
			if (row.Status == "done")
			{
				var m = await _db.ChatMessages.FirstOrDefaultAsync(x => x.ID == row.MessageId, ct);
				if (m != null) { await ChatSearchText.RefreshAsync(_db, m, ct); await _db.SaveChangesAsync(ct); }
			}
			return row;
		}

		private static Result From(ChatTranscript t) => new(t.Status == "done", t.Status, t.Text, t.Language, t.Status == "done" ? null : t.Status);
	}

	/// Where a chat attachment lives on disk: a plain /uploads/ path, or a File Manager item (…fileId=N) resolved
	/// to its stored path — inside wwwroot only. One place, for the app's file endpoint and the transcriber.
	public static class ChatAttachmentFiles
	{
		public static async Task<string?> ResolveAsync(CrossDbContext db, IWebHostEnvironment env, int companyId, string attachmentPath, CancellationToken ct)
		{
			string? rel = attachmentPath;
			var fid = System.Text.RegularExpressions.Regex.Match(rel, @"fileId=(\d+)");
			if (fid.Success)
			{
				int id = int.Parse(fid.Groups[1].Value);
				rel = await db.Set<CrossBuy.Models.Context.Library.LibraryItem>().AsNoTracking().Where(i => i.Id == id && i.CompanyID == companyId).Select(i => i.StoredPath).FirstOrDefaultAsync(ct);
			}
			if (string.IsNullOrEmpty(rel) || !rel.StartsWith("/uploads/", StringComparison.Ordinal) || rel.Contains("..")) return null;
			var root = Path.GetFullPath(env.WebRootPath);
			var full = Path.GetFullPath(Path.Combine(env.WebRootPath, rel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
			return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
		}

		/// The type a chat file kept by path is served as (a video message's .webm is video, a voice note's is audio).
		public static string ContentTypeOf(string path, string? attachmentType)
		{
			var ext = Path.GetExtension(path).ToLowerInvariant();
			if (attachmentType == "video" && ext is ".webm" or ".mp4") return ext == ".mp4" ? "video/mp4" : "video/webm";
			return ext switch
			{
				".png" => "image/png", ".jpg" or ".jpeg" or ".jfif" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp",
				".avif" => "image/avif", ".webm" => "audio/webm", ".ogg" => "audio/ogg", ".m4a" => "audio/mp4", ".mp3" => "audio/mpeg",
				".wav" => "audio/wav", ".pdf" => "application/pdf", _ => "application/octet-stream",
			};
		}
	}
}
