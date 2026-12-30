using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHICH SCREEN'S DATA ANSWERS THIS QUESTION — decided by MEANING, on the local model.
	//
	// Owner 2026-12-29: «الإجابات في معظم الأحيان لا علاقة لها بالأسئلة». Measured that day on 30 everyday
	// questions: the word lists decided the screen, and generic words live in many of them — the hospital's
	// open bills are titled «الفواتير» and claim «الباقي» and «حساب», the lab claims «كم طلب» and «في الانتظار».
	// So «كم فاتورة مبيعات اليوم؟» was answered with patient bills, «كم يوم إجازة باقي لي؟» with patient bills,
	// «كم طلب في المطبخ؟» with lab orders. Tightening the word rules moved the failure, it did not end it.
	//
	// A word list cannot tell a sales invoice from a patient bill; a language model can. This asks the
	// local engine ONE question with a CLOSED answer: one id out of the screens this product declares, or
	// "none". The schema is enforced by llama.cpp, so it cannot invent a screen or write prose, and "none"
	// is a first-class answer: a wrong screen reads as an answer, none lets the caller say so.
	//
	// It decides WHERE to look, never WHAT to say: the chosen screen still answers under its own gate, with
	// its own rows. Not ready / not reachable → Ran = false, and the caller keeps the word lists.
	// =================================================================================================

	/// <summary>The engine's choice. <see cref="Ran"/> false: no engine, use the word lists. Page null: none.</summary>
	public sealed record ScreenChoice(bool Ran, string? Page, string? Alternative = null, bool Agreed = false, string? Module = null)
	{
		public static readonly ScreenChoice NotRun = new(false, null);

		/// TWO READINGS DISAGREED (AI plan, phase 1). With TwoOrders on, the catalogue is read in two orders; when they
		/// differ, Page is the first reading and Alternative the second (a screen id or "none"). Measured on the
		/// development set: the two agree on 156 of 177 questions and are then right 152 times; of the 21 they differ
		/// on, one of the two is right 17 times - so a disagreement is worth a "did you mean" rather than a guess.
		public bool Uncertain => Ran && Alternative != null;

		// Agreed: both orders were read and named the same screen. Measured on the held-out set, such a choice was
		// wrong 3 times in 60, so it is trusted further than a single reading (PageAssistant reads its report).
	}

	public interface IScreenChooser
	{
		Task<ScreenChoice> ChooseAsync(string question, string? onPage, CancellationToken ct = default);
	}

	public sealed class ScreenChooser : IScreenChooser
	{
		private readonly ILocalChat _model;
		private readonly IReadOnlyList<IPageAi> _pages;
		private readonly ILogger<ScreenChooser>? _log;

		// One question is asked of the engine once per request, however many doors ask it.
		private readonly Dictionary<string, ScreenChoice> _asked = new(StringComparer.Ordinal);

		// The catalogue is the same text for every request with the same screens, which is what lets the
		// engine keep it cached (cache_prompt) and read only the question on the next call.
		private static readonly ConcurrentDictionary<string, (string Prompt, string Schema)> Built = new(StringComparer.Ordinal);
		private static int _logged;

		/// Read the catalogue in two orders and report a disagreement (off unless switched on: it doubles the engine's work).
		public const string TwoOrdersKey = "AiService:ScreenChooser:TwoOrders";
		private readonly bool _twoOrders;

		public ScreenChooser(ILocalChat model, IEnumerable<IPageAi> pages, ILogger<ScreenChooser>? log = null,
			IConfiguration? config = null, bool? twoOrders = null)
		{
			_twoOrders = twoOrders ?? config?.GetValue(TwoOrdersKey, false) ?? false;
			_model = model ?? throw new ArgumentNullException(nameof(model));
			_pages = (pages ?? Array.Empty<IPageAi>())
				.GroupBy(p => p.Page, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
				.OrderBy(p => p.Page, StringComparer.Ordinal).ToList();
			_log = log;
		}

		public const string None = "none";

		/// <summary>
		/// A catalogue answer that GUESSED what the question was about: a name search that found nothing («لا أحد بهذا
		/// الاسم — بحثت في 605 سجلًا… «عندي»»), an item offered as "did you mean", or an item the words were taken to
		/// mean («الصندوق» → «صندوق كرتون تغليف»). A figure stated without rows («رصيد الصندوق هذا الشهر: …») is NOT one.
		/// When the engine read the question as being about another screen, or none, a guess is not shown.
		/// </summary>
		public static bool Guessed(AskAnswer a) =>
			(a.Answered && a.IsRecordList && a.Rows.Count == 0)
			|| (a.Refusal == AskRefusal.NoData && a.Suggestions.Count > 0)
			|| (a.Understood?.Ar?.StartsWith("فهمت أنك تقصد", StringComparison.Ordinal) ?? false);

		/// <summary>The engine read the question as being about a screen other than the stores (where items and their
		/// names live), or about none — and the catalogue guessed. Then the guess is not shown.</summary>
		public static bool Distrusts(ScreenChoice choice, AskAnswer answer) =>
			(choice.Ran
			&& (choice.Page == null || !choice.Page.StartsWith("inventory.", StringComparison.OrdinalIgnoreCase))
			&& Guessed(answer))
			|| OffModule(choice, answer);

		/// <summary>Both readings agreed, and the catalogue answered from ANOTHER module — or from any, when both said "none".</summary>
		/// <remarks>
		/// MEASURED LIVE 2026-12-30: when the chosen screen had nothing to say, the catalogue answered «فيه اجتماع بكرة
		/// الصبح؟» with «You have 49 categories» and «how many staff do we have?» with the most common job title — the
		/// owner's first complaint, «اسأل في موضوع يرد في موضوع آخر». An answer from the module the engine chose may stand;
		/// an answer from elsewhere is not shown, and the caller says which screen the question belongs to instead.
		/// </remarks>
		public static bool OffModule(ScreenChoice choice, AskAnswer answer)
		{
			if (!choice.Ran || !choice.Agreed || !answer.Answered) return false;
			if (choice.Page == null) return true;
			if (string.IsNullOrWhiteSpace(choice.Module)) return false;
			var from = (answer.Provenance?.Authority ?? "").Split(':')[0];
			return !string.Equals(from, choice.Module, StringComparison.OrdinalIgnoreCase);
		}

		public async Task<ScreenChoice> ChooseAsync(string question, string? onPage, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question) || _pages.Count == 0) return ScreenChoice.NotRun;
			var memo = (onPage ?? "") + "\n" + question.Trim();
			if (_asked.TryGetValue(memo, out var known)) return known;

			var (prompt, schema) = Catalogue(_pages);
			var started = DateTime.UtcNow;
			ScreenChoice choice;
			if (!_twoOrders) choice = await AskOnceAsync(prompt, schema, question, onPage, ct);
			else
			{
				// POSITION BIAS, MEASURED: reversing the list moved the errors to the other screen of each confused pair
				// (sales orders <-> sales reps, sales invoices <-> selling). Two orders that agree are rarely wrong together.
				// ASKED TOGETHER, not one after the other: on an engine with two slots each order keeps its own cached
				// prompt and the pair costs about one reading (one after the other on one slot measured 8.6 s).
				var (back, _) = Catalogue(_pages, reversed: true);
				var both = await Task.WhenAll(AskOnceAsync(prompt, schema, question, onPage, ct),
					AskOnceAsync(back, schema, question, onPage, ct));
				choice = both[0].Ran ? both[0] : both[1];
				var second = both[0].Ran ? both[1] : both[0];
				if (both[0].Ran && second.Ran && !string.Equals(second.Page, choice.Page, StringComparison.Ordinal))
					choice = choice with { Alternative = second.Page ?? None };
				else if (both[0].Ran && second.Ran)
					choice = choice with { Agreed = true };
			}
			_log?.LogInformation("[AI-SCREENS] {Question} @ {On} -> {Page}{Alt} ({Ms} ms){NotRun}", question.Trim(), onPage ?? "-",
				choice.Page ?? (choice.Ran ? None : "-"), choice.Alternative == null ? "" : " | " + choice.Alternative,
				(int)(DateTime.UtcNow - started).TotalMilliseconds, choice.Ran ? "" : " not run");
			_asked[memo] = choice;
			return choice;
		}

		private async Task<ScreenChoice> AskOnceAsync(string prompt, string schema, string question, string? onPage, CancellationToken ct)
		{
			if (Interlocked.Exchange(ref _logged, 1) == 0)
				_log?.LogInformation("[AI-SCREENS] catalogue of {Count} screens, {Chars} chars:\n{Prompt}", _pages.Count, prompt.Length, prompt);

			var here = _pages.FirstOrDefault(p => string.Equals(p.Page, onPage, StringComparison.OrdinalIgnoreCase));
			var user = new StringBuilder();
			user.AppendLine(here == null ? "Current screen: (none)" : $"Current screen: {here.Page}");
			user.Append("Question: ").Append(question.Trim());

			string? raw;
			var started = DateTime.UtcNow;
			var turns = new List<ChatTurn>
			{
				new(ChatTurn.System, prompt),
				new(ChatTurn.User, user.ToString()),
			};
			try
			{
				raw = await _model.FillAsync(turns, schema, 40, ct);
				// A BUSY ENGINE IS ASKED ONCE MORE. FillAsync waits ~5 s for the one slot and gives up; measured, 3 of 45
				// questions fell back to the word lists that way — the lists this class exists to replace.
				if (raw == null && _model.Ready && DateTime.UtcNow - started < TimeSpan.FromSeconds(8))
					raw = await _model.FillAsync(turns, schema, 40, ct);
			}
			catch (OperationCanceledException) { throw; }
			catch (Exception e)
			{
				_log?.LogWarning(e, "[AI-SCREENS] the engine could not choose a screen; the word lists decide.");
				raw = null;
			}

			return Parse(raw);
		}

		private ScreenChoice Parse(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return ScreenChoice.NotRun;
			try
			{
				using var doc = JsonDocument.Parse(raw);
				if (!doc.RootElement.TryGetProperty("page", out var el) || el.ValueKind != JsonValueKind.String)
					return ScreenChoice.NotRun;
				var id = el.GetString();
				if (string.Equals(id, None, StringComparison.OrdinalIgnoreCase)) return new ScreenChoice(true, null);
				// The schema already holds it to the list; checked again because a schema is the engine's promise.
				var page = _pages.FirstOrDefault(p => string.Equals(p.Page, id, StringComparison.OrdinalIgnoreCase));
				return page == null ? ScreenChoice.NotRun : new ScreenChoice(true, page.Page, Module: page.Module);
			}
			catch (JsonException) { return ScreenChoice.NotRun; }
		}

		/// <summary>The screens as the engine reads them, and the closed answer it may give. Public for tests.</summary>
		public static (string Prompt, string Schema) Catalogue(IReadOnlyList<IPageAi> pages, bool reversed = false)
		{
			var key = (reversed ? "R|" : "") + string.Join("|", pages.Select(p => p.Page));
			return Built.GetOrAdd(key, _ =>
			{
				var sb = new StringBuilder();
				sb.AppendLine("You choose the ONE screen of a business system whose data answers the user's question.");
				sb.AppendLine("The system serves many kinds of business at once: trading and accounting, stores, purchasing, selling,");
				sb.AppendLine("restaurant and point of sale, CRM, tasks, HR, calendar, and a hospital. Each screen below belongs to one");
				sb.AppendLine("of them. First decide which kind of business the question is about, then the screen.");
				sb.AppendLine();
				sb.AppendLine("Rules:");
				sb.AppendLine("1. Judge by MEANING, not by a shared word. The same word means different things in different areas:");
				sb.AppendLine("   a hospital screen answers only about patients, doctors, clinics, wards, tests and medicine.");
				sb.AppendLine("2. Answer \"none\" when no screen's data answers the question. A wrong screen is worse than none.");
				sb.AppendLine("3. Prefer the current screen only when the question fits it as well as any other.");
				sb.AppendLine("4. The question may be Arabic (formal, Egyptian or Gulf) or English.");
				sb.AppendLine();
				sb.AppendLine("SCREENS (id | area | title | menu path | it answers about):");
				foreach (var p in reversed ? pages.Reverse() : pages)
				{
					var covers = p.Subjects.SelectMany(s => AskVocabulary.Of(s).Take(3))
						.Distinct(StringComparer.Ordinal).Take(8);
					var where = p.Where?.Ar;
					sb.Append(p.Page).Append(" | ").Append(p.Module).Append(" | ")
						.Append(p.Title?.Ar).Append(" / ").Append(p.Title?.En);
					if (!string.IsNullOrWhiteSpace(where)) sb.Append(" | ").Append(where);
					sb.Append(" | ").AppendLine(string.Join("، ", covers));
				}
				sb.AppendLine();
				sb.Append("Reply with JSON only: {\"page\": \"<id>\"} or {\"page\": \"none\"}.");

				var ids = pages.Select(p => p.Page).Append(None).ToArray();
				var schema = JsonSerializer.Serialize(new
				{
					type = "object",
					properties = new { page = new { type = "string", @enum = ids } },
					required = new[] { "page" },
					additionalProperties = false,
				});
				return (sb.ToString(), schema);
			});
		}
	}
}
