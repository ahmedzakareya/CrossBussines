using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using CrossBuy.Models.Context.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// AI-9: EVERY ACT THE ASSISTANT CAN DO, ON ONE SCREEN.
	//
	// Read from the acts themselves (IPageAction), never from a list kept by hand: an act added tomorrow is on this
	// screen tomorrow, and one taken away is gone. Per act: its screen, the module and permission it needs, how it can
	// be undone, whether it moves money, the limits the company has set on it (AI-3/4) and whether the person
	// reading may ask for it. Read-only: the limits are changed on the controls screen, and an act is asked for in
	// the assistant panel of its screen. It doubles as the sales sheet: the same rows, for whoever asks what the
	// assistant does.
	//
	// NO PERMISSION of its own, like the controls screen: what the assistant can do is not a secret from the people
	// it works for, and the «available to you» column answers each reader with their own authority.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Acts")]
	public sealed class AiActsController : Controller
	{
		private readonly IEnumerable<IPageAction> _acts;
		private readonly IEnumerable<IModuleAccessService> _modules;
		private readonly IBusinessContextAccessor _context;
		private readonly IAiActPolicyStore _store;
		private readonly ICurrencyService _currency;

		public AiActsController(IEnumerable<IPageAction> acts, IEnumerable<IModuleAccessService> modules,
			IBusinessContextAccessor context, IAiActPolicyStore store, ICurrencyService currency)
		{
			_acts = acts;
			_modules = modules;
			_context = context;
			_store = store;
			_currency = currency;
		}

		public const int PageSize = 20;

		/// <summary>The acts, one per key, in module then key order: the list every view of the catalogue reads.</summary>
		public static IReadOnlyList<IPageAction> Distinct(IEnumerable<IPageAction> acts) => acts
			.GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
			.OrderBy(a => a.Module, StringComparer.Ordinal).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();

		/// <summary>
		/// What the rules allow the assistant on one act FOR THIS READER: the gate's own resolver (AiActPolicyRules),
		/// asked with the reader's roles, so the screen can never describe a limit the gate does not apply. A ceiling
		/// counts only on an act that moves money, exactly as in the gate. ByRole: other roles have rules of their own.
		/// </summary>
		public static AiActLimit LimitOf(IPageAction act, IReadOnlyList<AiActPolicy> rules, IReadOnlyCollection<string> roles)
		{
			var rule = AiActPolicyRules.Resolve(rules, act.Key, roles);
			bool byRole = rules.Any(r => r.RemovedAtUtc == null && r.Role != null && !roles.Contains(r.Role, StringComparer.Ordinal)
				&& (r.ActKey == AiActPolicy.EveryAct || string.Equals(r.ActKey, act.Key, StringComparison.OrdinalIgnoreCase)));
			if (rule.Stopped) return new(AiActLimitKind.Stopped, null, byRole);
			if (!rule.Enabled) return new(AiActLimitKind.Disabled, null, byRole);
			if (act is IPageMoneyAct && rule.Ceiling is decimal max) return new(AiActLimitKind.Ceiling, max, byRole);
			bool any = rules.Any(r => r.RemovedAtUtc == null
				&& (r.ActKey == AiActPolicy.EveryAct || string.Equals(r.ActKey, act.Key, StringComparison.OrdinalIgnoreCase))
				&& (r.Role == null || roles.Contains(r.Role, StringComparer.Ordinal)));
			return new(any ? AiActLimitKind.Rule : AiActLimitKind.None, null, byRole);
		}

		[HttpGet("")]
		public async Task<IActionResult> Index(string? q, string? m, int p = 1, CancellationToken ct = default)
		{
			var who = await _context.TryGetCurrentAsync(ct);
			if (who is not { CompanyId: > 0 } || who.IsExternalPortal) return Forbid();

			var all = Distinct(_acts);
			var rules = await _store.ListAsync(who.CompanyId, ct);
			var vm = new AiActsVm
			{
				Query = (q ?? "").Trim(),
				Module = (m ?? "").Trim(),
				Total = all.Count,
				Modules = all.Select(a => a.Module).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList(),
				MovingMoney = all.Count(a => a is IPageMoneyAct),
				Final = all.Count(a => a.Undo == PageUndo.Final),
				Stopped = rules.Any(r => r.ActKey == AiActPolicy.EveryAct && r.Role == null && !r.Enabled),
			};
			var functional = await _currency.GetFunctionalCurrencyIdAsync(who.CompanyId, null);
			vm.Currency = (await _currency.GetCurrencyAsync(functional))?.Code ?? "";

			IEnumerable<IPageAction> shown = all;
			if (vm.Module.Length > 0) shown = shown.Where(a => string.Equals(a.Module, vm.Module, StringComparison.Ordinal));
			if (vm.Query.Length > 0)
			{
				var n = vm.Query;
				shown = shown.Where(a => a.Title.Ar.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Title.En.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Example.Ar.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Example.En.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Key.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Module.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| a.Page.Contains(n, StringComparison.OrdinalIgnoreCase));
			}
			var list = shown.ToList();
			vm.Found = list.Count;
			vm.Pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)PageSize));
			vm.Page = Math.Clamp(p, 1, vm.Pages);

			// «Available to you» and the reader's own limit are asked only for the rows on this page: each answer is the
			// module's own gate, and the roles are the ones the assistant itself would pass to the policy gate.
			var roles = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (var a in list.Skip((vm.Page - 1) * PageSize).Take(PageSize))
			{
				var module = _modules.FirstOrDefault(x => string.Equals(x.Scope, a.Module, StringComparison.OrdinalIgnoreCase));
				bool mine = false;
				if (!roles.TryGetValue(a.Module, out var held))
				{
					try { held = module == null ? Array.Empty<string>() : (await module.RolesAsync(who, ct)).ToList(); }
					catch (Exception e) when (e is not OperationCanceledException) { held = Array.Empty<string>(); }
					roles[a.Module] = held;
				}
				try { mine = module != null && await module.CanAsync(who, a.Action, cancellationToken: ct); }
				catch (Exception e) when (e is not OperationCanceledException) { mine = false; }   // unknown is "no"
				vm.Rows.Add(new AiActRow(a.Key, a.Title, a.Example, a.Module, a.Action, a.Page, a.AlsoOn.ToList(), a.Undo,
					a is IPageMoneyAct, a is IPageMoneyAct { Files: true }, LimitOf(a, rules, held), mine));
			}
			return View(vm);
		}
	}

	public enum AiActLimitKind { None, Rule, Ceiling, Disabled, Stopped }

	/// <summary>What the company's rules allow the assistant on one act. ByRole: some roles have a rule of their own.</summary>
	public sealed record AiActLimit(AiActLimitKind Kind, decimal? Max, bool ByRole);

	public sealed record AiActRow(string Key, AskText Title, AskText Example, string Module, string Permission, string Page,
		IReadOnlyList<string> AlsoOn, PageUndo Undo, bool MovesMoney, bool Files, AiActLimit Limit, bool Mine);

	public sealed class AiActsVm
	{
		public string Query { get; set; } = "";
		public string Module { get; set; } = "";
		public int Page { get; set; } = 1;
		public int Pages { get; set; } = 1;
		public int Total { get; set; }
		public int Found { get; set; }
		public int MovingMoney { get; set; }
		public int Final { get; set; }
		public bool Stopped { get; set; }
		public string Currency { get; set; } = "";
		public IReadOnlyList<string> Modules { get; set; } = Array.Empty<string>();
		public List<AiActRow> Rows { get; } = new();
	}
}
