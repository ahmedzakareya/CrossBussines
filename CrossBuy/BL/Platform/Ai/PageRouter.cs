using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using CrossBuy.BL;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE MODEL READS THE SENTENCE. THE LISTS ARE THE FALLBACK.
	//
	// WHAT WAS WRONG, SAID PLAINLY. Everything this layer did to understand a question was a
	// hand-written vocabulary: a list of phrasings per subject, matched by stems and weighed by
	// length. Every defect the owner found was answered by adding another phrasing — «ماوصلش»
	// beside «ماوصلتش», «إلى فاتورة» beside «حوّل لفاتورة», «محتاج انتباه» beside «في حاجة
	// محتاجة». That is a rulebook, and a rulebook has no end, because people do not speak from a
	// list. The owner said so directly: a person should be able to ask ANYTHING.
	//
	// THE MODEL WAS ALREADY HERE AND WAS BEING USED AS A TYPIST. Qwen3-4B runs locally and the
	// assistant already holds it — but only to PHRASE an answer the lists had already chosen. The
	// understanding was the part that needed it and the part that never got it.
	//
	// SO THE MODEL CHOOSES, AND NOTHING ELSE CHANGES.
	//
	//   · IT CHOOSES FROM A CLOSED LIST. The pages and acts registered in this process, by id. An
	//     id it invents is dropped here, not passed on. It cannot reach a screen nobody built.
	//   · IT HAS NO AUTHORITY. Whatever it picks, PageAssistant re-derives the company and the
	//     module permission exactly as before — twice for an act, once to plan and once to run. A
	//     wrong pick can only land on something this person was already allowed to see.
	//   · IT NEVER SEES A ROW. The catalogue it reads is titles and example sentences. No patient,
	//     no customer, no figure. Wrong choice, no leak.
	//   · IT NEVER WRITES. It returns a kind and an id. Every act still goes through plan → show →
	//     confirm → run, with the person reading what will be saved.
	//
	// AND IT IS LOCAL. The standing instruction is that nothing external may be used, and nothing
	// is: this is the same llama-server on 127.0.0.1 that already writes the replies.
	//
	// WHEN IT IS DOWN, THE LISTS STILL WORK. The vocabulary does not go away; it stops being the
	// first thing asked. A machine with no model keeps exactly the assistant it has today.
	// =================================================================================================

	/// <summary>What kind of sentence this is, and what it is about.</summary>
	public sealed record PageRoute(PageRouteKind Kind, string? PageKey, string? ActKey, string Engine)
	{
		public static PageRoute None(string engine) => new(PageRouteKind.Unknown, null, null, engine);
	}

	public enum PageRouteKind
	{
		/// The model could not place it. The caller falls back to the vocabularies.
		Unknown = 0,
		/// A question about figures — answered by a page.
		Ask,
		/// An instruction to carry work out — planned by an act.
		Do,
		/// "How do I…" — answered with the screen, the authority and the steps.
		HowTo,
	}

	public interface IPageRouter
	{
		/// <summary>Which kind of sentence, and which page or act — or Unknown.</summary>
		Task<PageRoute> RouteAsync(string question, string onPage, IReadOnlyList<IPageAi> pages,
			IReadOnlyList<IPageAction> acts, CancellationToken ct = default);
	}

	public sealed class PageRouter : IPageRouter
	{
		private readonly ILocalChat _model;
		private readonly ILogger<PageRouter>? _log;

		public PageRouter(ILocalChat model, ILogger<PageRouter>? log = null)
		{
			_model = model ?? throw new ArgumentNullException(nameof(model));
			_log = log;
		}

		public const string Engine = "local-router";

		/// <summary>How long the catalogue may get before it is worth trimming.</summary>
		/// <remarks>
		/// A 4B model reading thirty screens and thirty acts is a prompt of a few hundred tokens
		/// and answers in well under a second, which is the budget a keystroke-to-answer path has.
		/// If the catalogue grows past this the right move is to send the pages only and ask for
		/// the act in a second turn — not to silently truncate, which would make an act invisible
		/// for reasons nobody could see.
		/// </remarks>
		private const int MaxCatalogue = 80;

		public async Task<PageRoute> RouteAsync(string question, string onPage, IReadOnlyList<IPageAi> pages,
			IReadOnlyList<IPageAction> acts, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return PageRoute.None(Engine);

			// NEVER BLOCK A REQUEST ON A MODEL LOADING. Ready is asked, not waited for; a cold
			// engine means this turn is answered by the vocabularies and the next one by the model.
			if (!_model.Ready) { _model.WarmUp(); return PageRoute.None(Engine); }
			if (pages.Count + acts.Count > MaxCatalogue) return PageRoute.None(Engine);

			// ---- TWO STAGES, BECAUSE THE SECOND ONE IS THE EASY ONE --------------------------------
			//
			// Measured: with three screens offered the model placed five sentences out of five.
			// With twenty screens and thirty acts it places about two in three — «ايه اكتر
			// الاصناف مبيعا وارباحا» goes to selling because «مبيعا» is a selling word, selling is
			// in the module the person is standing in, and menu engineering is one line among
			// twenty. The sentences did not get harder; the list did.
			//
			// So it is asked twice. First: WHICH MODULE — four or five choices, each a word anybody
			// would recognise. Then: which screen INSIDE that module, which is the three-screen
			// problem it already solves. Two small questions instead of one large one, and the
			// second prompt is a fraction of the size.
			//
			// A module it does not name, or names outside the list, costs nothing: the full
			// catalogue is used, exactly as before. This can only narrow, never exclude.
			var modules = pages.Select(p => p.Module)
				.Concat(acts.Select(a => a.Module))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(m => m, StringComparer.Ordinal)
				.ToList();

			// ---- THE FIRST NARROWING IS FREE --------------------------------------------------------
			//
			// It used to be a MODEL CALL that asked which module the sentence was about. Measured,
			// that was a bad trade twice over:
			//   · the engine has ONE slot (total_slots=1), so the two stages never run together —
			//     they queue, and the question waits for both;
			//   · and the two stages have DIFFERENT prompts, so each call evicted the other's
			//     prompt cache. Measured on the running engine: n_prompt_tokens_cache = 0 on a
			//     675-token prompt. The two-stage design was paying for two stages AND destroying
			//     the caching that would have paid for one.
			//
			// But the answer it was buying is usually free: somebody standing on a stock screen is
			// almost always asking about stock. So the module of the CURRENT SCREEN narrows the
			// catalogue with no call at all, and the model is asked once, against a short list.
			//
			// AND THE DOOR STAYS OPEN. If the model finds nothing it can place in the narrowed list,
			// it is asked again with everything — that is what keeps «محتاج تقرير مبيعات» on a
			// stock screen reaching selling. The second call is paid only when it is needed, which
			// measurement says is the minority of questions.
			var allPages = pages;
			var allActs = acts;
			var hereModule = pages.FirstOrDefault(p =>
				string.Equals(p.Page, onPage, StringComparison.OrdinalIgnoreCase))?.Module;

			if (hereModule != null && modules.Count > 1)
			{
				var inModule = pages.Where(p => string.Equals(p.Module, hereModule, StringComparison.OrdinalIgnoreCase)).ToList();
				var actsIn = acts.Where(a => string.Equals(a.Module, hereModule, StringComparison.OrdinalIgnoreCase)).ToList();
				if (inModule.Count > 0) { pages = inModule; acts = actsIn; }
			}

			var route = await AskAsync(question, onPage, pages, acts, ct);

			// Nothing in this module fits — ask again with the whole product.
			if (route.Kind == PageRouteKind.Unknown && pages.Count < allPages.Count)
				route = await AskAsync(question, onPage, allPages, allActs, ct);

			_log?.LogDebug("Page route: kind={Kind} page={Page} act={Act} from {Pages} screens/{Acts} acts",
				route.Kind, route.PageKey ?? "-", route.ActKey ?? "-", pages.Count, acts.Count);
			return route;
		}

		/// <summary>One question to the model, against whatever catalogue it is given.</summary>
		private async Task<PageRoute> AskAsync(string question, string onPage, IReadOnlyList<IPageAi> pages,
			IReadOnlyList<IPageAction> acts, CancellationToken ct)
		{
			var prompt = Catalogue(onPage, pages, acts);
			var turns = new List<ChatTurn>
			{
				new(ChatTurn.System, prompt),
				new(ChatTurn.User, question.Trim()),
			};

			var sb = new StringBuilder();
			try
			{
				await foreach (var piece in _model.StreamAsync(turns, 64, ct, exact: true))
				{
					sb.Append(piece);
					if (sb.Length > 400) break;   // a routing answer is one short line
				}
			}
			catch (OperationCanceledException) { throw; }
			catch (Exception ex)
			{
				_log?.LogWarning(ex, "Page routing failed; falling back to the vocabularies.");
				return PageRoute.None(Engine);
			}

			return Parse(sb.ToString(), question, pages, acts);
		}

		// ModuleAsync WAS HERE, and it is gone rather than left unused.
		// It asked the model which module a sentence belonged to. Measurement killed it: the
		// engine has one slot, so its call and the next one queued rather than overlapped, and
		// the two prompts evicted each other's cache (n_prompt_tokens_cache = 0 on 675 tokens).
		// The screen the person is standing on answers the same question for nothing, and the
		// full catalogue is still tried when the narrowed one yields nothing.

		/// <summary>The closed list the model chooses from, and the rules it answers by.</summary>
		/// <remarks>
		/// TITLES AND EXAMPLES ONLY — no rows, no figures, no names. The catalogue is a description
		/// of what this product HAS, which the person is already looking at a menu of.
		/// </remarks>
		private static string Catalogue(string onPage, IReadOnlyList<IPageAi> pages, IReadOnlyList<IPageAction> acts)
		{
			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// WHERE THEY ARE STANDING IS EVIDENCE, AND IT WAS BEING THROWN AWAY.
			//
			// Asked with three screens the model placed every sentence correctly. Asked with the
			// whole product — sixteen screens and thirty acts — it sent «كام فلوس بضاعة عندنا» to
			// the hospital's billing screen and «اتباعت للزباين» to the operating theatre. The
			// sentences had not got harder; the list had.
			//
			// The person's own screen is the strongest clue in the room and costs nothing to pass.
			// Its module's screens are listed FIRST and the current one is marked, so a question
			// that could belong to several lands on the one they are looking at. It is a
			// preference, not a filter: the rest of the product is still listed, because "ask
			// anything from anywhere" is the point and a question about sales asked in a warehouse
			// must still reach selling.
			var hereModule = pages.FirstOrDefault(p =>
				string.Equals(p.Page, onPage, StringComparison.OrdinalIgnoreCase))?.Module;
			var ordered = pages
				.OrderByDescending(p => string.Equals(p.Module, hereModule, StringComparison.OrdinalIgnoreCase))
				.ThenBy(p => p.Page, StringComparer.Ordinal)
				.ToList();
			var orderedActs = acts
				.OrderByDescending(a => string.Equals(a.Module, hereModule, StringComparison.OrdinalIgnoreCase))
				.ThenBy(a => a.Key, StringComparer.Ordinal)
				.ToList();
			pages = ordered;
			acts = orderedActs;

			var sb = new StringBuilder();
			sb.AppendLine("You route a user's sentence to one screen or one action in a business system.");
			sb.AppendLine("Answer with ONE line of JSON and nothing else:");
			sb.AppendLine("{\"kind\":\"ask\"|\"do\"|\"how\"|\"none\",\"page\":\"<page id or null>\",\"act\":\"<act id or null>\"}");
			sb.AppendLine();
			sb.AppendLine("kind=ask  : they want to KNOW something (a figure, a list, the state of something). Give the page id.");
			sb.AppendLine("kind=do   : they are TELLING the system to carry something out. Give the act id.");
			sb.AppendLine("kind=how  : they are asking HOW to do something, or where a screen is. Give the act id if one fits, else the page id.");
			sb.AppendLine("kind=none : nothing in the lists below covers it. Use this rather than guessing.");
			sb.AppendLine();
			sb.AppendLine("Ids MUST come from these lists. Never invent one.");
			sb.AppendLine();
			// EACH SCREEN SAYS WHAT IT IS ABOUT, NOT JUST WHAT IT IS CALLED.
			//
			// The first prompt carried titles alone — "Inventory", "Purchasing", "Selling" — and
			// the model had to guess that «البضاعة اللي قربت تبوظ» (goods about to spoil) belongs
			// to Inventory. A title is a label; what routes a sentence is the SUBJECTS the screen
			// answers about, and every page already declares those for the weighting. Handing the
			// model the same declaration means the two cannot disagree about what a screen covers.
			//
			// A few phrasings per subject, not the whole vocabulary: the model generalises from
			// examples, and a wall of near-synonyms would crowd out the sentence being routed.
			sb.AppendLine("SCREENS:");
			foreach (var p in pages)
			{
				sb.AppendLine($"  {p.Page} = {(isAr ? p.Title.Ar : p.Title.En)}");
				var subjects = p.Subjects
					.SelectMany(key => AskVocabulary.Of(key).Take(4))
					.Distinct(StringComparer.Ordinal)
					.Take(14)
					.ToList();
				if (subjects.Count > 0)
					sb.AppendLine($"      covers: {string.Join("; ", subjects)}");
			}
			sb.AppendLine();
			sb.AppendLine("ACTIONS:");
			foreach (var a in acts)
				sb.AppendLine($"  {a.Key} = {(isAr ? a.Title.Ar : a.Title.En)}  (e.g. \"{(isAr ? a.Example.Ar : a.Example.En)}\")");
			sb.AppendLine();
			sb.AppendLine("The sentence may be in Arabic (formal or Egyptian) or English. Judge by MEANING, not by matching words.");
			if (!string.IsNullOrWhiteSpace(onPage))
			{
				sb.AppendLine();
				sb.AppendLine($"The user is CURRENTLY LOOKING AT the screen \"{onPage}\". When the sentence could");
				sb.AppendLine("belong to more than one screen, prefer that one. When it plainly belongs to another,");
				sb.AppendLine("say that other one - they are allowed to ask about anything from anywhere.");
			}
			return sb.ToString();
		}

		/// <summary>Reads the model's line, and refuses anything outside the catalogue.</summary>
		/// <remarks>
		/// THE CLOSED LIST IS ENFORCED HERE RATHER THAN TRUSTED. A model that returns an id nobody
		/// offered gets it dropped at this line, not passed to something downstream that assumes
		/// it was checked. Same rule the question-understanding resolver already applies.
		/// </remarks>
		private PageRoute Parse(string raw, string question, IReadOnlyList<IPageAi> pages, IReadOnlyList<IPageAction> acts)
		{
			if (string.IsNullOrWhiteSpace(raw)) return PageRoute.None(Engine);

			int open = raw.IndexOf('{'), close = raw.LastIndexOf('}');
			if (open < 0 || close <= open) return PageRoute.None(Engine);

			string? kindText = null, page = null, act = null;
			try
			{
				using var doc = JsonDocument.Parse(raw.Substring(open, close - open + 1));
				var root = doc.RootElement;
				kindText = Str(root, "kind");
				page = Str(root, "page");
				act = Str(root, "act");
			}
			catch (JsonException) { return PageRoute.None(Engine); }

			var kind = kindText?.Trim().ToLowerInvariant() switch
			{
				"ask" => PageRouteKind.Ask,
				"do" => PageRouteKind.Do,
				"how" => PageRouteKind.HowTo,
				_ => PageRouteKind.Unknown,
			};
			if (kind == PageRouteKind.Unknown) return PageRoute.None(Engine);

			// Dropped, not corrected: an id outside the catalogue means the model did not choose
			// from what it was given, and whatever it meant is not ours to guess at.
			if (act != null && !acts.Any(a => string.Equals(a.Key, act, StringComparison.OrdinalIgnoreCase))) act = null;
			if (page != null && !pages.Any(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase))) page = null;

			// An act implies its own page, so a "do" with a real act needs no page of its own.
			if (kind == PageRouteKind.Do && act == null) return PageRoute.None(Engine);
			if (kind == PageRouteKind.Ask && page == null) return PageRoute.None(Engine);
			if (kind == PageRouteKind.HowTo && act == null && page == null) return PageRoute.None(Engine);

			// THE SAME TWO GATES THE KEYWORD MATCHER KEEPS, applied to the model's opinion.
			// Measured on the agent evaluation set: the model called «هو أنا أقدر ألغي موعد من هنا؟»
			// an order to cancel, and invented an act for 15 of 20 staff requests the product has no
			// act for — «أقفل الفترة المحاسبية» became closing a patient's bill. "Can I" is a
			// how-question; an act whose module owns none of the objects the sentence names, while
			// another module owns one, is not that act. See ArabicAbility and ActObjects.
			if (kind == PageRouteKind.Do && ArabicAbility.Asked(question))
				return new PageRoute(PageRouteKind.HowTo, page, act, Engine);
			if (kind == PageRouteKind.Do)
			{
				var chosen = acts.First(a => string.Equals(a.Key, act, StringComparison.OrdinalIgnoreCase));
				var said = ArabicLexicon.Said(question);
				if (ActObjects.Foreign(said, chosen.Module)) return PageRoute.None(Engine);

				// AND A SENTENCE THAT NEGATES THE ACT IS NOT AN ORDER TO DO IT. «لا تلغِ موعد سالم»
				// was routed as cancelling Salem's appointment. A negator counts only if none of the
				// act's own phrases uses it — «مريض بدون موعد» names the walk-in act through «بدون».
				var negators = ArabicNegation.In(said);
				if (negators.Count > 0
					&& !chosen.Keywords.Any(k => ArabicNegation.Accounts(ArabicLexicon.Stems(k), negators)))
					return PageRoute.None(Engine);
			}

			return new PageRoute(kind, page, act, Engine);
		}

		private static string? Str(JsonElement root, string name) =>
			root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
				? el.GetString() : null;
	}
}
