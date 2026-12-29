using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// EVERY QUESTION, AND HOW IT ENDED (development plan, phase 0 — owner 2026-12-29: «النتيجة الحالية غير
	// مرضية على الإطلاق»).
	//
	// WHY. Every measurement of this assistant so far was a set of sentences somebody wrote at a desk. What
	// people actually ask, and which of those come back wrong, was unknown: the refusal log beside this
	// (AskRefusalLog) sees only the catalogue's refusals, not a wrong screen that answered fluently, not a
	// «no answer came back», and not a reply the person found useless. The research behind the plan was
	// unanimous that the golden set is built from logged real questions and scored stage by stage, so this
	// records, per question: the door, the screen it was asked on, the screen the engine chose, the one
	// that answered, the outcome, and the time it took — and lets the person mark the reply useful or not.
	//
	// SAME DISCIPLINE AS THE REFUSAL LOG, ON PURPOSE:
	//   · who asked is NOT recorded — the company is, because coverage differs per tenant; the question is
	//     the signal, and a named log of what each person asked is a surveillance artifact nobody requested;
	//   · it stays on this machine (free-text business content goes to Internal destinations only);
	//   · a day's file is capped, a question is cut at 400 characters;
	//   · a failure to write is swallowed — a diagnostic must never break the answer it watches;
	//   · a conversation id starting with "probe:" is not recorded, so testing does not rank itself.
	//
	// A RATING IS APPENDED, NEVER AN EDIT. It names the question's id and is accepted only for a question
	// of the same company asked in the last two days, so a guessed id cannot rate another tenant's line.
	// =================================================================================================
	public interface IAskTrail
	{
		/// Record one question; returns its id ("" when nothing was written). Never throws.
		string Record(AskTrailEntry entry);

		/// Mark a recorded reply useful (+1) or not (-1). False when the id is unknown to this company.
		bool Rate(string id, int companyId, int vote);

		/// The recorded question with this id, of this company, from the last two days; null otherwise.
		AskTrailLine? Find(string id, int companyId);

		/// What the last days looked like, for the weekly reading and for whoever decides what to build.
		AskTrailSummary Summarise(int companyId, int days = 7, int top = 40);
	}

	public sealed class AskTrailEntry
	{
		public string Door { get; init; } = "";          // "chat" | "ask"
		public string? Page { get; init; }               // the screen the question was typed on
		public string Question { get; init; } = "";
		public string? Chosen { get; init; }             // the engine's screen, "none", or null when it did not run
		public string? AnsweredBy { get; init; }         // the screen (or the catalogue) whose data answered
		public string Outcome { get; init; } = "";       // AskTrail.Outcomes
		public long Ms { get; init; }
		public int CompanyId { get; init; }
		public string? ConversationId { get; init; }
	}

	public sealed class AskTrailSummary
	{
		public int Questions { get; init; }
		public IReadOnlyDictionary<string, int> ByOutcome { get; init; } = new Dictionary<string, int>();
		public IReadOnlyDictionary<string, int> ByDoor { get; init; } = new Dictionary<string, int>();
		public IReadOnlyDictionary<string, int> ByChosen { get; init; } = new Dictionary<string, int>();
		public int Liked { get; init; }
		public int Disliked { get; init; }
		public long MedianMs { get; init; }
		/// Questions that came back without an answer, grouped by their folded wording, most frequent first.
		public IReadOnlyList<AskTrailGroup> Unanswered { get; init; } = Array.Empty<AskTrailGroup>();
		/// Replies marked not useful, newest first — each one is a candidate for the golden set.
		public IReadOnlyList<AskTrailLine> DislikedLines { get; init; } = Array.Empty<AskTrailLine>();
	}

	public sealed record AskTrailGroup(string Example, int Count, string Outcome, string? Chosen, DateTime LastSeen);
	public sealed record AskTrailLine(string Id, string Question, string? Page, string? Chosen, string? AnsweredBy, string Outcome, DateTime At);

	public sealed class AskTrail : IAskTrail
	{
		public const string DirectoryKey = "AiService:QuestionTrail:Directory";
		public const string EnabledKey = "AiService:QuestionTrail:Enabled";

		/// The answering "screen" when the fixed question catalogue answered rather than a page assistant.
		public const string Catalogue = "catalogue";

		public static class Outcomes
		{
			public const string Answered = "answered";      // a screen or the catalogue answered from data
			public const string NoAnswer = "no-answer";     // the engine chose a screen; it returned nothing for this
			public const string NoScreen = "no-screen";     // the engine said no screen answers this
			public const string Elsewhere = "elsewhere";    // pointed at another screen by the word lists (no engine)
			public const string Model = "model";            // only the screen report went to the model
			public const string HowTo = "howto";            // a procedure was shown
			public const string Act = "act";                // it became a plan to confirm
			public const string Refused = "refused";        // the catalogue refused (not understood, not permitted, …)
			public const string NotPermitted = "not-permitted"; // the screen that answers this is outside the caller's permissions
		}

		private const long MaxBytesPerDay = 16L * 1024 * 1024;
		private const int MaxQuestionLength = 400;
		private const int RateWindowDays = 2;

		private readonly IConfiguration _config;
		private readonly ILogger<AskTrail>? _log;
		private static readonly object Gate = new();

		public AskTrail(IConfiguration config, ILogger<AskTrail>? log = null)
		{
			_config = config ?? throw new ArgumentNullException(nameof(config));
			_log = log;
		}

		private bool Enabled => _config.GetValue(EnabledKey, true);

		private string Directory()
		{
			var configured = _config[DirectoryKey];
			return string.IsNullOrWhiteSpace(configured)
				? Path.Combine(AppContext.BaseDirectory, "App_Data", "ask-trail")
				: configured!;
		}

		private string PathFor(DateTime dayUtc) =>
			Path.Combine(Directory(), "trail-" + dayUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

		private bool Append(object line)
		{
			var dir = Directory();
			System.IO.Directory.CreateDirectory(dir);
			var path = PathFor(DateTime.UtcNow);
			lock (Gate)
			{
				var file = new FileInfo(path);
				if (file.Exists && file.Length >= MaxBytesPerDay) return false;
				File.AppendAllText(path, JsonSerializer.Serialize(line) + Environment.NewLine, Encoding.UTF8);
				return true;
			}
		}

		public string Record(AskTrailEntry e)
		{
			if (!Enabled || e == null || string.IsNullOrWhiteSpace(e.Question) || e.CompanyId <= 0) return "";
			if (e.ConversationId != null
				&& e.ConversationId.StartsWith(AskRefusalLog.ProbeConversationPrefix, StringComparison.Ordinal)) return "";
			try
			{
				var id = Guid.NewGuid().ToString("N")[..12];
				var q = e.Question.Trim();
				var written = Append(new
				{
					kind = "q",
					id,
					at = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
					company = e.CompanyId,
					door = e.Door,
					page = e.Page,
					q = q.Length > MaxQuestionLength ? q[..MaxQuestionLength] : q,
					n = string.Join(' ', AskSearch.Tokens(q)),
					chosen = e.Chosen,
					by = e.AnsweredBy,
					outcome = e.Outcome,
					ms = e.Ms,
				});
				return written ? id : "";
			}
			catch (Exception ex)
			{
				_log?.LogDebug(ex, "Could not record a question in the trail.");
				return "";
			}
		}

		public bool Rate(string id, int companyId, int vote)
		{
			if (!Enabled || string.IsNullOrWhiteSpace(id) || id.Length > 32 || companyId <= 0 || (vote != 1 && vote != -1))
				return false;
			try
			{
				bool known = Lines(RateWindowDays).Any(l => l.Kind == "q" && l.Id == id && l.Company == companyId);
				if (!known) return false;
				return Append(new
				{
					kind = "rate",
					id,
					at = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
					company = companyId,
					vote,
				});
			}
			catch (Exception ex)
			{
				_log?.LogDebug(ex, "Could not record a rating in the trail.");
				return false;
			}
		}

		public AskTrailLine? Find(string id, int companyId)
		{
			if (string.IsNullOrWhiteSpace(id) || companyId <= 0) return null;
			try
			{
				var q = Lines(RateWindowDays).LastOrDefault(l => l.Kind == "q" && l.Id == id && l.Company == companyId);
				return q == null ? null : new AskTrailLine(q.Id, q.Question, q.Page, q.Chosen, q.AnsweredBy, q.Outcome, q.At);
			}
			catch (Exception) { return null; }
		}

		public AskTrailSummary Summarise(int companyId, int days = 7, int top = 40)
		{
			if (days < 1) days = 1;
			if (top < 1) top = 1;
			var all = Lines(days).Where(l => l.Company == companyId).ToList();
			var questions = all.Where(l => l.Kind == "q").ToList();
			// THE LAST RATING WINS: a person who clicked the wrong thumb and corrected it meant the second one.
			var votes = all.Where(l => l.Kind == "rate").GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.Last().Vote);

			static Dictionary<string, int> Count(IEnumerable<string?> keys) =>
				keys.GroupBy(k => k ?? "—").OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());

			var ms = questions.Select(q => q.Ms).OrderBy(v => v).ToList();
			var unanswered = new[] { Outcomes.NoAnswer, Outcomes.NoScreen, Outcomes.Elsewhere, Outcomes.Refused, Outcomes.Model, Outcomes.NotPermitted };
			return new AskTrailSummary
			{
				Questions = questions.Count,
				ByOutcome = Count(questions.Select(q => q.Outcome)),
				ByDoor = Count(questions.Select(q => q.Door)),
				ByChosen = Count(questions.Select(q => q.Chosen)),
				Liked = votes.Values.Count(v => v > 0),
				Disliked = votes.Values.Count(v => v < 0),
				MedianMs = ms.Count == 0 ? 0 : ms[ms.Count / 2],
				Unanswered = questions.Where(q => unanswered.Contains(q.Outcome))
					.GroupBy(q => q.Normalised)
					.Select(g => new AskTrailGroup(g.Last().Question, g.Count(), g.Last().Outcome, g.Last().Chosen, g.Max(x => x.At)))
					.OrderByDescending(g => g.Count).ThenByDescending(g => g.LastSeen).Take(top).ToList(),
				DislikedLines = questions.Where(q => votes.TryGetValue(q.Id, out var v) && v < 0)
					.OrderByDescending(q => q.At).Take(top)
					.Select(q => new AskTrailLine(q.Id, q.Question, q.Page, q.Chosen, q.AnsweredBy, q.Outcome, q.At)).ToList(),
			};
		}

		private sealed record Line(string Kind, string Id, int Company, string Door, string? Page, string Question,
			string Normalised, string? Chosen, string? AnsweredBy, string Outcome, long Ms, int Vote, DateTime At);

		private IEnumerable<Line> Lines(int days)
		{
			for (var i = days - 1; i >= 0; i--)
			{
				var path = PathFor(DateTime.UtcNow.AddDays(-i));
				if (!File.Exists(path)) continue;
				List<string> raw;
				lock (Gate) raw = File.ReadAllLines(path).ToList();
				foreach (var text in raw)
				{
					if (string.IsNullOrWhiteSpace(text)) continue;
					Line? line = null;
					try
					{
						using var doc = JsonDocument.Parse(text);
						var r = doc.RootElement;
						string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
						long N(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
						var at = DateTime.TryParse(S("at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
							? parsed : DateTime.MinValue;
						line = new Line(S("kind") ?? "q", S("id") ?? "", (int)N("company"), S("door") ?? "", S("page"),
							S("q") ?? "", S("n") ?? S("q") ?? "", S("chosen"), S("by"), S("outcome") ?? "", N("ms"), (int)N("vote"), at);
					}
					catch (JsonException)
					{
						// A half-written line from a kill mid-append. Skipped, not fatal.
					}
					if (line != null) yield return line;
				}
			}
		}
	}
}
