using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// AI-3 + AI-4 — «ضوابط المساعد»: what the assistant may run, for whom, and up to what amount.
	//
	// READ: everybody signed in to the company — the limits that apply to a person are not a secret from them.
	// WRITE: company administration or platform security - declared on each POST by [PlatformOps(requireElevated: true)]
// (identity roles Admin, Administrator, SuperAdmin, PlatformOps: exactly those two tiers, never the accounting tier),
// and asked AGAIN in each POST's own body through the same lists (not left to the view),
	// and every change goes through IAiActPolicyStore, which records who, when and old/new in the same SaveChanges.
	// Every save is confirmed on a themed card first, and each rule is checked field by field with the reason in red
	// under the field.
	//
	// NO ROWS = TODAY'S BEHAVIOUR, and the screen says so in one line.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Policies")]
	public sealed class AiActPoliciesController : Controller
	{
		private readonly CrossDbContext _db;
		private readonly IAiActPolicyStore _store;
		private readonly IEnumerable<IPageAction> _acts;
		private readonly IBusinessContextAccessor _context;
		private readonly IPlatformPermissionVocabularyRegistry _vocabulary;
		private readonly ICurrencyService _currency;

		public AiActPoliciesController(CrossDbContext db, IAiActPolicyStore store, IEnumerable<IPageAction> acts,
			IBusinessContextAccessor context, IPlatformPermissionVocabularyRegistry vocabulary,
			ICurrencyService currency)
		{
			_db = db;
			_store = store;
			_acts = acts;
			_context = context;
			_vocabulary = vocabulary;
			_currency = currency;
		}

		public const int PageSize = 20;

		private async Task<(BusinessContext? Who, bool Writer)> WhoAsync(CancellationToken ct)
		{
			var who = await _context.TryGetCurrentAsync(ct);
			if (who is not { CompanyId: > 0 } || who.IsExternalPortal) return (null, false);
			// the same signal [PlatformOps(requireElevated: true)] reads on every POST: the signed-in identity's roles
			var held = PlatformOpsAttribute.AdminRoles.Where(r => User.IsInRole(r)).ToArray();
			return (who, MayWrite(held));
		}

		/// <summary>Who may change the rules: company administration or platform security.</summary>
		public static bool MayWrite(IEnumerable<string> roles) => roles.Any(r =>
			GrantAdminIdentityRoles.CompanyAdministration.Contains(r, StringComparer.Ordinal)
			|| GrantAdminIdentityRoles.PlatformSecurity.Contains(r, StringComparer.Ordinal));

		/// <summary>The acts, one per key, as the screen lists them.</summary>
		private IReadOnlyList<AiActPolicyAct> Catalogue() => _acts
			.GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
			.Select(a => new AiActPolicyAct(a.Key, a.Title, a.Module, a is IPageMoneyAct, Roles(a.Module)))
			.OrderBy(a => a.Module, StringComparer.Ordinal).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();

		private IReadOnlyList<string> Roles(string module) =>
			_vocabulary.KnownRoles(module).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Where(r => _vocabulary.IsKnownRole(module, r)).ToList();

		private bool RoleIsKnown(string actKey, string? role)
		{
			if (role == null) return true;
			if (actKey == AiActPolicy.EveryAct) return _vocabulary.AdministrableScopes.Any(s => _vocabulary.IsKnownRole(s, role));
			var act = _acts.FirstOrDefault(a => string.Equals(a.Key, actKey, StringComparison.OrdinalIgnoreCase));
			return act != null && _vocabulary.IsKnownRole(act.Module, role);
		}

		private bool ActIsKnown(string key) => _acts.Any(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
		private bool ActMovesMoney(string key) => _acts.Any(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase) && a is IPageMoneyAct);

		[HttpGet("")]
		public async Task<IActionResult> Index(string? q, int p = 1, int hp = 1, CancellationToken ct = default)
		{
			var (who, writer) = await WhoAsync(ct);
			if (who == null) return Forbid();
			return View(await BuildAsync(who, writer, q, p, hp, null, ct));
		}

		private async Task<AiActPoliciesVm> BuildAsync(BusinessContext who, bool writer, string? q, int p, int hp,
			AiActPolicyForm? form, CancellationToken ct)
		{
			var company = who.CompanyId;
			var catalogue = Catalogue();
			var vm = new AiActPoliciesVm
			{
				Query = (q ?? "").Trim(),
				Page = p < 1 ? 1 : p,
				HistoryPage = hp < 1 ? 1 : hp,
				Writer = writer,
				Acts = catalogue,
				Form = form,
			};
			var functional = await _currency.GetFunctionalCurrencyIdAsync(company, null);
			vm.Currency = (await _currency.GetCurrencyAsync(functional))?.Code ?? "";

			var rules = await _store.ListAsync(company, ct);
			vm.Stopped = rules.Any(r => r.ActKey == AiActPolicy.EveryAct && r.Role == null && !r.Enabled);
			vm.StopRuleId = rules.FirstOrDefault(r => r.ActKey == AiActPolicy.EveryAct && r.Role == null && !r.Enabled)?.Id;
			vm.AnyRule = rules.Count > 0;
			// What the notice names once rules exist: the acts no rule names, so the assistant runs them with no limit
			// of its own. Counted over every live rule, not the page or the search shown.
			vm.EveryActRule = rules.Any(r => r.Id != vm.StopRuleId && r.ActKey == AiActPolicy.EveryAct);
			vm.Unruled = catalogue.Where(a => !rules.Any(r => string.Equals(r.ActKey, a.Key, StringComparison.OrdinalIgnoreCase)))
				.Select(a => a.Title).ToList();

			var listed = rules.Where(r => r.Id != vm.StopRuleId).Select(r =>
			{
				var act = catalogue.FirstOrDefault(a => string.Equals(a.Key, r.ActKey, StringComparison.OrdinalIgnoreCase));
				return new AiActPolicyRow(r, r.ActKey == AiActPolicy.EveryAct ? AskText.Of("كل الإجراءات", "Every act") : act?.Title ?? AskText.Of(r.ActKey, r.ActKey),
					act?.Module ?? "", act?.MovesMoney ?? false);
			}).ToList();
			if (vm.Query.Length > 0)
			{
				var n = vm.Query;
				listed = listed.Where(r => r.Title.Ar.Contains(n, StringComparison.OrdinalIgnoreCase) || r.Title.En.Contains(n, StringComparison.OrdinalIgnoreCase)
					|| r.Rule.ActKey.Contains(n, StringComparison.OrdinalIgnoreCase) || (r.Rule.Role ?? "").Contains(n, StringComparison.OrdinalIgnoreCase)
					|| r.Module.Contains(n, StringComparison.OrdinalIgnoreCase)).ToList();
			}
			vm.Total = listed.Count;
			vm.Pages = Math.Max(1, (int)Math.Ceiling(listed.Count / (double)PageSize));
			if (vm.Page > vm.Pages) vm.Page = vm.Pages;
			vm.Rows = listed.Skip((vm.Page - 1) * PageSize).Take(PageSize).ToList();

			vm.HistoryTotal = await _store.ChangeCountAsync(company, ct);
			vm.HistoryPages = Math.Max(1, (int)Math.Ceiling(vm.HistoryTotal / (double)PageSize));
			if (vm.HistoryPage > vm.HistoryPages) vm.HistoryPage = vm.HistoryPages;
			vm.History = await _store.ChangesAsync(company, (vm.HistoryPage - 1) * PageSize, PageSize, ct);

			var ids = vm.History.Select(h => h.ByEmployeeId).Concat(rules.Select(r => r.UpdatedByEmployeeId ?? r.CreatedByEmployeeId))
				.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
			if (ids.Count > 0)
				foreach (var e in await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == company && ids.Contains(e.ID))
					.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct))
					vm.People[e.ID] = new AiActPolicyPerson(DisplayName.Of(e.FullName, e.FullNameEn),
						CrossBuy.BL.Hr.PersonTile.Photo(e.ProfileImage), CrossBuy.BL.Hr.PersonTile.Initials(e.FullName, e.FullNameEn));
			return vm;
		}

		[HttpPost("Save")]
		[ValidateAntiForgeryToken]
		[PlatformOps(requireElevated: true)]
		public async Task<IActionResult> Save(AiActPolicyForm form, string? q, int p = 1, CancellationToken ct = default)
		{
			// THE AUTHORITY, ASKED HERE IN THE ENDPOINT'S OWN BODY.
			var (who, writer) = await WhoAsync(ct);
			if (who == null || !writer) return Forbid();

			decimal? max = null;
			var raw = (form.MaxAmount ?? "").Trim();
			if (raw.Length > 0)
			{
				if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var m))
					return View("Index", await Failed(who, form, q, p, "MaxAmount", AskText.Of("اكتب رقمًا، مثل 500 أو 1250.5.", "Write a number, such as 500 or 1250.5."), ct));
				max = m;
			}
			var (field, error) = await _store.SaveAsync(who.CompanyId, who.EmployeeId,
				new AiActPolicyInput(form.Id, form.ActKey ?? "", form.Role, form.Enabled, max),
				RoleIsKnown, ActIsKnown, ActMovesMoney, ct);
			if (field != null) return View("Index", await Failed(who, form, q, p, field, error!, ct));
			TempData["AiPolicySaved"] = "1";
			return RedirectToAction(nameof(Index), new { q, p });
		}

		private async Task<AiActPoliciesVm> Failed(BusinessContext who, AiActPolicyForm form, string? q, int p, string field, AskText error, CancellationToken ct)
		{
			form.Errors[field] = error;
			return await BuildAsync(who, true, q, p, 1, form, ct);
		}

		[HttpPost("Remove")]
		[ValidateAntiForgeryToken]
		[PlatformOps(requireElevated: true)]
		public async Task<IActionResult> Remove(int id, string? q, int p = 1, CancellationToken ct = default)
		{
			var (who, writer) = await WhoAsync(ct);
			if (who == null || !writer) return Forbid();
			await _store.RemoveAsync(who.CompanyId, who.EmployeeId, id, ct);
			TempData["AiPolicySaved"] = "1";
			return RedirectToAction(nameof(Index), new { q, p });
		}

		/// <summary>The company-wide stop: on adds the ('*', everyone, off) rule; off removes it.</summary>
		[HttpPost("Stop")]
		[ValidateAntiForgeryToken]
		[PlatformOps(requireElevated: true)]
		public async Task<IActionResult> Stop(bool stop, CancellationToken ct = default)
		{
			var (who, writer) = await WhoAsync(ct);
			if (who == null || !writer) return Forbid();
			var rules = await _store.ListAsync(who.CompanyId, ct);
			var current = rules.FirstOrDefault(r => r.ActKey == AiActPolicy.EveryAct && r.Role == null && !r.Enabled);
			if (stop && current == null)
				await _store.SaveAsync(who.CompanyId, who.EmployeeId, new AiActPolicyInput(null, AiActPolicy.EveryAct, null, false, null),
					RoleIsKnown, ActIsKnown, ActMovesMoney, ct);
			else if (!stop && current != null)
				await _store.RemoveAsync(who.CompanyId, who.EmployeeId, current.Id, ct);
			TempData["AiPolicySaved"] = "1";
			return RedirectToAction(nameof(Index));
		}
	}

	public sealed record AiActPolicyAct(string Key, AskText Title, string Module, bool MovesMoney, IReadOnlyList<string> Roles);
	public sealed record AiActPolicyRow(AiActPolicy Rule, AskText Title, string Module, bool MovesMoney);
	public sealed record AiActPolicyPerson(string Name, string? Photo, string Initials);

	public sealed class AiActPolicyForm
	{
		public int? Id { get; set; }
		public string? ActKey { get; set; }
		public string? Role { get; set; }
		public bool Enabled { get; set; } = true;
		public string? MaxAmount { get; set; }
		public Dictionary<string, AskText> Errors { get; } = new(StringComparer.Ordinal);
	}

	public sealed class AiActPoliciesVm
	{
		public string Query { get; set; } = "";
		public int Page { get; set; } = 1;
		public int Pages { get; set; } = 1;
		public int Total { get; set; }
		public bool Writer { get; set; }
		public bool Stopped { get; set; }
		public int? StopRuleId { get; set; }
		public bool AnyRule { get; set; }
		/// <summary>A live rule on every act (other than the company-wide stop), which reaches the acts no rule names.</summary>
		public bool EveryActRule { get; set; }
		/// <summary>The acts no live rule names.</summary>
		public IReadOnlyList<AskText> Unruled { get; set; } = Array.Empty<AskText>();
		public string Currency { get; set; } = "";
		public IReadOnlyList<AiActPolicyAct> Acts { get; set; } = Array.Empty<AiActPolicyAct>();
		public IReadOnlyList<AiActPolicyRow> Rows { get; set; } = Array.Empty<AiActPolicyRow>();
		public int HistoryPage { get; set; } = 1;
		public int HistoryPages { get; set; } = 1;
		public int HistoryTotal { get; set; }
		public IReadOnlyList<AiActPolicyChange> History { get; set; } = Array.Empty<AiActPolicyChange>();
		public Dictionary<int, AiActPolicyPerson> People { get; } = new();
		public AiActPolicyForm? Form { get; set; }
	}
}
