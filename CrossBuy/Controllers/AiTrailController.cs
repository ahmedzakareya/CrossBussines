using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// USEFUL OR NOT — one click under a reply (AI development plan, phase 0, 2026-12-29).
	//
	// The question was recorded by the door that answered it (AskTrail); this only appends a mark
	// against its id. Who clicked is not recorded, as who asked is not.
	//
	// THE AUTHORITY, written here where it can be read:
	//   · the trail line must belong to the caller's company and be at most two days old;
	//   · when the question has a screen — the one it was typed on, else the one that answered,
	//     else the one the engine chose — the caller must hold that screen's own read permission,
	//     through its module's access service, exactly as the assistant's gate asks it;
	//   · a question with no screen at all (asked in the general box and answered by nothing)
	//     may be marked by anybody who may read at least one module. Those are the replies most
	//     worth marking, and there is no narrower screen to ask about.
	// The summary is read on the assistant-gaps screen, under that screen's own permission.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Trail")]
	public sealed class AiTrailController : Controller
	{
		private readonly IAskTrail _trail;
		private readonly IBusinessContextAccessor _context;
		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IModuleAccessService> _modules;

		public AiTrailController(IAskTrail trail, IBusinessContextAccessor context,
			IEnumerable<IPageAi> pages, IEnumerable<IModuleAccessService> modules)
		{
			_trail = trail;
			_context = context;
			_pages = pages;
			_modules = modules;
		}

		[HttpPost("Rate")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> Rate(string? id, int vote, CancellationToken ct = default)
		{
			var business = await _context.TryGetCurrentAsync(ct);
			if (business is not { CompanyId: > 0 }) return Forbid();
			var line = _trail.Find(id ?? "", business.CompanyId);
			if (line == null) return Json(new { ok = false });

			IPageAi? Screen(string? key) => string.IsNullOrWhiteSpace(key) ? null
				: _pages.FirstOrDefault(p => string.Equals(p.Page, key, StringComparison.OrdinalIgnoreCase));
			var screen = Screen(line.Page) ?? Screen(line.AnsweredBy) ?? Screen(line.Chosen);

			bool may;
			if (screen != null)
			{
				var module = _modules.FirstOrDefault(m => string.Equals(m.Scope, screen.Module, StringComparison.OrdinalIgnoreCase));
				var action = screen.Action;
				PermissionTarget? target = null;
				if (PageAuthority.IsSelf(action, out var bare))
				{
					if (business.EmployeeId is not int me || me <= 0) return Forbid();
					target = PermissionTarget.ForSubjectEmployee(me, business.CompanyId);
					action = bare;
				}
				may = module != null && await module.CanAsync(business, action, target: target, cancellationToken: ct);
			}
			else
			{
				may = false;
				foreach (var module in _modules)
					if (await module.CanAsync(business, "read", cancellationToken: ct)) { may = true; break; }
			}
			if (!may) return Forbid();

			return Json(new { ok = _trail.Rate(line.Id, business.CompanyId, vote) });
		}
	}
}
