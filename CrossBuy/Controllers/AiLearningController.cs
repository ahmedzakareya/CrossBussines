using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// THE QUEUE A MACHINE'S LEARNING WAITS IN.
	//
	// The store beside this (AskLearning) watches for one thing: a sentence the assistant did not
	// understand, followed minutes later by that same job getting done. That pair is evidence
	// about what the failed wording meant, and it is produced by people doing their work rather
	// than by anybody maintaining a list.
	//
	// What it may then DO with that evidence is split in two, and this screen is the half that
	// has a person in it:
	//
	//   · a wording for a QUESTION comes into force by itself once it repeats across visits. It
	//     is listed here so it can be read, and taken back if it is wrong.
	//   · a wording for an ACT — anything that writes — comes into force for nobody until
	//     somebody APPROVES it here. No count ever substitutes for that.
	//
	// AND THE APPROVER IS NOT "AN ADMINISTRATOR". The authority asked for is the act's OWN: to
	// approve a wording that will reach «صرف دواء», you must be somebody who may dispense. That
	// is checked through IPageAssistant — the same gate the assistant itself goes through — so
	// there is no second opinion about authority anywhere in this layer. It is checked when the
	// row is listed AND again when the verdict is posted, because a list rendered a minute ago
	// is not a permission.
	//
	// WHAT THIS SCREEN DOES NOT DO: it does not edit a phrase, and it does not delete one. A
	// verdict is appended; the record of what was learned and what was decided stays whole. That
	// is the product's own rule for corrections, and it applies to its own memory too.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Learning")]
	public sealed class AiLearningController : Controller
	{
		private readonly IAskLearning _learning;
		private readonly IPageAssistant _assistant;
		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IPageAction> _acts;
		private readonly IEnumerable<IModuleAccessService> _modules;
		private readonly IAskRefusalLog _refusals;
		private readonly IBusinessContextAccessor _context;
		private readonly IPlatformAdminIdentity _identity;

		public AiLearningController(IAskLearning learning, IPageAssistant assistant,
			IEnumerable<IPageAi> pages, IEnumerable<IPageAction> acts,
			IEnumerable<IModuleAccessService> modules, IAskRefusalLog refusals,
			IBusinessContextAccessor context, IPlatformAdminIdentity identity)
		{
			_learning = learning;
			_assistant = assistant;
			_pages = pages;
			_acts = acts;
			_modules = modules;
			_refusals = refusals;
			_context = context;
			_identity = identity;
		}

		public const int PageSize = 20;

		[HttpGet("")]
		public async Task<IActionResult> Index(string? q, int p = 1, CancellationToken ct = default)
		{
			var vm = new AiLearningVm { Query = (q ?? "").Trim(), Page = p < 1 ? 1 : p };

			// Asked ONCE per screen and once per act, not once per row: a queue with forty rows
			// about six screens would otherwise ask the same question forty times.
			var mayRead = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			var mayRun = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

			async Task<bool> MayReadAsync(string page)
			{
				if (string.IsNullOrWhiteSpace(page)) return false;
				if (mayRead.TryGetValue(page, out var had)) return had;
				var can = await _assistant.MayReadAsync(page, ct);
				mayRead[page] = can;
				return can;
			}

			async Task<bool> MayRunAsync(string page, string actKey)
			{
				var key = page + "|" + actKey;
				if (mayRun.TryGetValue(key, out var had)) return had;
				var open = await _assistant.ActionsAsync(page, ct);
				var can = open.Any(a => string.Equals(a.Key, actKey, StringComparison.OrdinalIgnoreCase));
				mayRun[key] = can;
				return can;
			}

			var rows = new List<AiLessonRow>();
			foreach (var c in _learning.Candidates())
			{
				var act = c.Kind == LessonKind.Act
					? _acts.FirstOrDefault(a => string.Equals(a.Key, c.Target, StringComparison.OrdinalIgnoreCase))
					: null;
				var screenKey = c.Kind == LessonKind.Act ? (act?.Page ?? c.Page) : c.Target;
				var screen = _pages.FirstOrDefault(x => string.Equals(x.Page, screenKey, StringComparison.OrdinalIgnoreCase));

				// A LESSON ABOUT SOMETHING THAT NO LONGER EXISTS IS NOT SHOWN AND NOT APPROVABLE.
				// An act removed from the product cannot be approved into a catalogue it has left.
				if (c.Kind == LessonKind.Act && act == null) continue;
				if (c.Kind == LessonKind.Ask && screen == null) continue;

				bool mine = c.Kind == LessonKind.Act
					? await MayRunAsync(act!.Page, act.Key)
					: await MayReadAsync(c.Target);
				if (!mine) continue;   // Not visible, not only not decidable.

				rows.Add(new AiLessonRow
				{
					Lesson = c,
					Title = act?.Title ?? screen?.Title ?? AskText.Of(c.Target, c.Target),
					Where = screen?.Where ?? AskText.Of("", ""),
					Url = screen?.Url ?? "",
					MayDecide = true,
				});
			}

			if (vm.Query.Length > 0)
			{
				var needle = vm.Query;
				rows = rows.Where(r =>
					r.Lesson.Phrase.Contains(needle, StringComparison.OrdinalIgnoreCase)
					|| r.Lesson.Target.Contains(needle, StringComparison.OrdinalIgnoreCase)
					|| r.Title.Ar.Contains(needle, StringComparison.OrdinalIgnoreCase)
					|| r.Title.En.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
			}

			vm.Waiting = rows.Count(r => r.Lesson.State == LessonState.AwaitingReview);
			vm.InForce = rows.Count(r => r.Lesson.State == LessonState.InForce
				|| r.Lesson.State == LessonState.Approved);
			vm.Total = rows.Count;
			vm.Pages = Math.Max(1, (int)Math.Ceiling(rows.Count / (double)PageSize));
			if (vm.Page > vm.Pages) vm.Page = vm.Pages;
			vm.Rows = rows.Skip((vm.Page - 1) * PageSize).Take(PageSize).ToList();

			// ---- what it could not answer at all -------------------------------------------------
			//
			// The refusal log has been writing since it was built and nothing has ever read it. It
			// belongs beside this: the queue is what the assistant worked out for itself, and this
			// is what it is still waiting for somebody to explain.
			//
			// A STRONGER GATE THAN THE REST OF THE SCREEN, on purpose. These are the sentences
			// people typed, in full, across the whole product — not a wording that already reaches
			// a screen they may read. Platform security holds it, and anybody else is told plainly
			// that the panel exists and is not theirs, rather than shown an empty box.
			var business = await _context.TryGetCurrentAsync(ct);
			vm.MaySeeRefusals = await PlatformAdministrationReader.CanReadAsync(business, _identity, ct);
			if (vm.MaySeeRefusals) vm.Refused = _refusals.Summarise(days: 14, top: 25);

			return View(vm);
		}

		[HttpPost("Decide")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> Decide(string? n, string? target, string? kind, bool approve,
			string? q, int p = 1, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(target)) return BadRequest();

			// ---- THE AUTHORITY, WRITTEN OUT HERE WHERE IT CAN BE READ -------------------------------
			//
			// The module and the action are not chosen here: they are the ones the ACT ITSELF declares
			// — the same pair IPageAssistant asks for before it will plan that act, and the same pair
			// the screen's own Save button is gated by. So this is not a second opinion about
			// authority, it is the same question asked of the same engine.
			//
			// It is asked HERE, in the endpoint's own body, rather than left to the gate next door,
			// because an authorization the reader of an endpoint cannot see is one every future
			// caller can bypass — which is what the analyzer refuses builds over, and it is right to.
			//
			// AND IT IS ASKED AGAIN. The list this form came from was rendered under a permission a
			// minute ago; a permission withdrawn since then stops the verdict here. Plan → run keeps
			// the same rule, for the same reason.
			string? scope = null, action = null;
			if (string.Equals(kind, nameof(LessonKind.Act), StringComparison.OrdinalIgnoreCase))
			{
				var act = _acts.FirstOrDefault(a => string.Equals(a.Key, target, StringComparison.OrdinalIgnoreCase));
				if (act == null) return NotFound();
				// NOT "read". The act's OWN action — approving a wording that will reach «صرف دواء»
				// is a decision only somebody who may dispense is entitled to take.
				scope = act.Module;
				action = act.Action;
			}
			else
			{
				var screen = _pages.FirstOrDefault(x => string.Equals(x.Page, target, StringComparison.OrdinalIgnoreCase));
				if (screen == null) return NotFound();
				scope = screen.Module;
				action = screen.Action;
			}

			var business = await _context.TryGetCurrentAsync(ct);
			var module = _modules.FirstOrDefault(m => string.Equals(m.Scope, scope, StringComparison.OrdinalIgnoreCase));
			// A module with no registered access service answers NOBODY, rather than falling through
			// to "no check was possible, so allow" — the same deny-by-default the gate keeps.
			if (module == null) return Forbid();
			if (!await module.CanAsync(business, action!, target: null, cancellationToken: ct)) return Forbid();

			// SIGNED, AND SIGNED WITH A NAME. The refusal log deliberately records no one; an
			// approval is the opposite kind of record — it is an exercise of authority, and one
			// that cannot say who exercised it is not a record of anything.
			//
			// The NAME is read from the session blob the sign-in already wrote, so the row says
			// «اعتمدته سارة المطيري» rather than a GUID nobody can check. The account id goes in
			// beside it: the name is for the person reading the queue, the id is for the audit,
			// and neither stands in for the other.
			_learning.Decide(n!, target!, approve, Who() ?? business?.UserId ?? "?", business?.UserId);

			return RedirectToAction(nameof(Index), new { q, p });
		}

		/// <summary>The signed-in person's name, from the blob the sign-in already wrote.</summary>
		/// <remarks>
		/// Read from the session rather than the database: it is already there, it is the same
		/// name the header shows them, and a second lookup is a second thing to be wrong.
		/// </remarks>
		private string? Who()
		{
			try
			{
				var blob = HttpContext.Session.GetString("Employee");
				if (string.IsNullOrWhiteSpace(blob)) return null;
				var me = System.Text.Json.JsonSerializer.Deserialize<ViewModel.EmployeeViewModel>(blob);
				if (me == null) return null;
				return DisplayName.Or(me.FullName, me.FullNameEn);
			}
			catch
			{
				// A blob shaped differently than expected must not stop a verdict being recorded.
				return null;
			}
		}
	}

	/// One learned wording as this screen shows it.
	public sealed class AiLessonRow
	{
		public AskLessonCandidate Lesson { get; init; } = new();
		public AskText Title { get; init; } = AskText.Of("", "");
		/// The menu path to the screen, DERIVED — never typed here. See ScreenDirectory.
		public AskText Where { get; init; } = AskText.Of("", "");
		public string Url { get; init; } = "";
		public bool MayDecide { get; init; }
	}

	public sealed class AiLearningVm
	{
		public string Query { get; set; } = "";
		public int Page { get; set; } = 1;
		public int Pages { get; set; } = 1;
		public int Total { get; set; }
		public int Waiting { get; set; }
		public int InForce { get; set; }
		public IReadOnlyList<AiLessonRow> Rows { get; set; } = Array.Empty<AiLessonRow>();
		public bool MaySeeRefusals { get; set; }
		public IReadOnlyList<AskRefusalGroup> Refused { get; set; } = Array.Empty<AskRefusalGroup>();
	}
}
