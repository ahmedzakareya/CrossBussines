using System;
using System.Collections.Generic;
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
	// AI-2 — «سجل أعمال المساعد»: every act the assistant was asked to run, and how each one ended.
	//
	// READ-ONLY. Nothing here writes, so there is no save to confirm.
	//
	// WHO SEES A ROW (AiActRunAccess.Decide, stated once and tested):
	//   · its own employee — everybody can see what the assistant did in their name;
	//   · a company administrator (company administration or platform security roles);
	//   · anybody who holds the act's OWN authority — whoever may dispense may see the dispensing it did.
	// WHO SEES WHAT WAS CONFIRMED (names, diagnoses, amounts in PlanJson): only a viewer who may also read the act's
	// own screen, whatever else they hold. Everyone else sees the act, the person, the time and the outcome.
	//
	// COMPANY: the AiActRuns company filter holds every read to the resolved company, and the query below names the
	// company as well, so either guard alone still holds.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Runs")]
	public sealed class AiActRunsController : Controller
	{
		private readonly CrossDbContext _db;
		private readonly IPageAssistant _assistant;
		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IPageAction> _acts;
		private readonly IBusinessContextAccessor _context;
		private readonly IPlatformAdminIdentity _identity;

		public AiActRunsController(CrossDbContext db, IPageAssistant assistant, IEnumerable<IPageAi> pages,
			IEnumerable<IPageAction> acts, IBusinessContextAccessor context, IPlatformAdminIdentity identity)
		{
			_db = db;
			_assistant = assistant;
			_pages = pages;
			_acts = acts;
			_context = context;
			_identity = identity;
		}

		public const int PageSize = 20;

		/// <summary>The state filter's values.</summary>
		public static readonly IReadOnlyList<string> States = new[] { "done", "refused", "unconfirmed", "running" };

		[HttpGet("")]
		public async Task<IActionResult> Index(string? q, string? state, int p = 1, CancellationToken ct = default)
		{
			var who = await _context.TryGetCurrentAsync(ct);
			if (who is not { CompanyId: > 0 } || who.IsExternalPortal) return Forbid();
			var company = who.CompanyId;
			var me = who.EmployeeId ?? 0;

			var vm = new AiActRunsVm
			{
				Query = (q ?? "").Trim(),
				State = States.Contains(state ?? "", StringComparer.Ordinal) ? state! : "",
				Page = p < 1 ? 1 : p,
			};

			// ---- the viewer's reach -------------------------------------------------------------------------
			var held = string.IsNullOrWhiteSpace(who.UserId)
				? Array.Empty<string>()
				: (await _identity.RolesAsync(who.UserId, ct)).ToArray();
			vm.CompanyAdmin = held.Any(r => GrantAdminIdentityRoles.CompanyAdministration.Contains(r, StringComparer.Ordinal)
				|| GrantAdminIdentityRoles.PlatformSecurity.Contains(r, StringComparer.Ordinal));

			// The acts this viewer could run themselves, asked of the same gate the assistant uses — once per screen.
			var runnable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var page in _acts.Select(a => a.Page).Distinct(StringComparer.OrdinalIgnoreCase))
				foreach (var a in await _assistant.ActionsAsync(page, ct))
					runnable.Add(a.Key);

			var rows = _db.Set<AiActRun>().AsNoTracking().Where(r => r.CompanyId == company);
			if (!vm.CompanyAdmin)
			{
				var keys = runnable.ToList();
				rows = rows.Where(r => r.EmployeeId == me || keys.Contains(r.ActKey));
			}

			// ---- search: an act by its name, a person by theirs, or a code -----------------------------------
			if (vm.Query.Length > 0)
			{
				var needle = vm.Query;
				var actKeys = _acts.Where(a => a.Title.Ar.Contains(needle, StringComparison.OrdinalIgnoreCase)
						|| a.Title.En.Contains(needle, StringComparison.OrdinalIgnoreCase)
						|| a.Key.Contains(needle, StringComparison.OrdinalIgnoreCase))
					.Select(a => a.Key).Distinct().ToList();
				var people = await _db.Employee.AsNoTracking()
					.Where(e => e.EmpCompanyID == company && (e.FullName.Contains(needle) || (e.FullNameEn != null && e.FullNameEn.Contains(needle))))
					.Select(e => (int?)e.ID).Take(200).ToListAsync(ct);
				rows = rows.Where(r => actKeys.Contains(r.ActKey) || people.Contains(r.EmployeeId)
					|| (r.Code != null && r.Code.Contains(needle)) || r.Page.Contains(needle));
			}

			var cutoff = DateTime.UtcNow - AiActRunState.Unconfirmed;
			rows = vm.State switch
			{
				"done" => rows.Where(r => r.Outcome == AiActRunOutcome.Ran),
				"refused" => rows.Where(r => r.Outcome == AiActRunOutcome.Refused),
				"unconfirmed" => rows.Where(r => r.Outcome == AiActRunOutcome.Error
					|| (r.Outcome == AiActRunOutcome.Running && r.StartedUtc < cutoff)),
				"running" => rows.Where(r => r.Outcome == AiActRunOutcome.Running && r.StartedUtc >= cutoff),
				_ => rows,
			};

			vm.Total = await rows.CountAsync(ct);
			vm.Pages = Math.Max(1, (int)Math.Ceiling(vm.Total / (double)PageSize));
			if (vm.Page > vm.Pages) vm.Page = vm.Pages;
			var list = await rows.OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id)
				.Skip((vm.Page - 1) * PageSize).Take(PageSize).ToListAsync(ct);

			var ids = list.Where(r => r.EmployeeId.HasValue).Select(r => r.EmployeeId!.Value).Distinct().ToList();
			var people2 = new Dictionary<int, (string? Name, string? NameEn, string? Photo)>();
			if (ids.Count > 0)
				foreach (var e in await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == company && ids.Contains(e.ID))
					.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct))
					people2[e.ID] = (e.FullName, e.FullNameEn, e.ProfileImage);

			var mayRead = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			var now = DateTime.UtcNow;
			var shown = new List<AiActRunRow>();
			foreach (var r in list)
			{
				var act = _acts.FirstOrDefault(a => string.Equals(a.Key, r.ActKey, StringComparison.OrdinalIgnoreCase));
				var screen = _pages.FirstOrDefault(x => string.Equals(x.Page, act?.Page ?? r.Page, StringComparison.OrdinalIgnoreCase));
				var readKey = act?.Page ?? r.Page;
				if (!mayRead.TryGetValue(readKey, out var read))
				{
					read = !string.IsNullOrWhiteSpace(readKey) && await _assistant.MayReadAsync(readKey, ct);
					mayRead[readKey] = read;
				}
				var (see, details) = AiActRunAccess.Decide(r.EmployeeId == me && me > 0, vm.CompanyAdmin,
					runnable.Contains(r.ActKey), read);
				if (!see) continue;   // the query already held this back; asked again so the rule lives in one place

				people2.TryGetValue(r.EmployeeId ?? 0, out var person);
				var confirmed = details ? AiActRunPlan.Read(r.PlanJson) : default;
				var summary = confirmed.Summary;
				var fields = confirmed.Fields ?? Array.Empty<(AskText, string?)>();
				shown.Add(new AiActRunRow
				{
					Run = r,
					Title = act?.Title ?? AskText.Of(r.ActKey.Length > 0 ? r.ActKey : "—", r.ActKey.Length > 0 ? r.ActKey : "—"),
					Where = screen?.Where,
					ScreenUrl = screen?.Url,
					Shown = AiActRunState.Of(r.Outcome, r.StartedUtc, now),
					PersonName = person.Name == null ? null : DisplayName.Of(person.Name, person.NameEn),
					PersonPhoto = person.Name == null ? null : CrossBuy.BL.Hr.PersonTile.Photo(person.Photo),
					PersonInitials = person.Name == null ? "" : CrossBuy.BL.Hr.PersonTile.Initials(person.Name, person.NameEn),
					Details = details,
					Summary = summary,
					Fields = fields,
				});
			}
			vm.Rows = shown;
			return View(vm);
		}
	}

	public sealed class AiActRunsVm
	{
		public string Query { get; set; } = "";
		public string State { get; set; } = "";
		public int Page { get; set; } = 1;
		public int Pages { get; set; } = 1;
		public int Total { get; set; }
		public bool CompanyAdmin { get; set; }
		public IReadOnlyList<AiActRunRow> Rows { get; set; } = Array.Empty<AiActRunRow>();
	}

	public sealed class AiActRunRow
	{
		public AiActRun Run { get; set; } = new();
		public AskText Title { get; set; } = AskText.Of("", "");
		public AskText? Where { get; set; }
		public string? ScreenUrl { get; set; }
		public AiActRunShown Shown { get; set; }
		public string? PersonName { get; set; }
		public string? PersonPhoto { get; set; }
		public string PersonInitials { get; set; } = "";
		/// <summary>False when the viewer may not read the act's screen: then nothing that was confirmed is shown.</summary>
		public bool Details { get; set; }
		public AskText? Summary { get; set; }
		public IReadOnlyList<(AskText Label, string? Value)> Fields { get; set; } = Array.Empty<(AskText, string?)>();
	}
}
