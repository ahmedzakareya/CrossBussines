using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// "CHECK NOW" — the background agents, run once, for the caller alone.
	//
	// The schedule runs them every morning; this is the same run narrowed to ONE recipient, the person asking.
	// It can only ever notify the caller, about work the caller's own authority already covers: the runner asks
	// each agent's act of the module, with the caller's context, before a suggestion is sent — and this action
	// first refuses anybody who holds none of those acts at all.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Agents")]
	public sealed class AiAgentsController : Controller
	{
		private readonly IBusinessContextAccessor _context;
		private readonly IAssistantAgentRunner _runner;
		private readonly IEnumerable<IAssistantAgent> _agents;
		private readonly IEnumerable<IPageAction> _actions;
		private readonly IEnumerable<IModuleAccessService> _modules;

		public AiAgentsController(IBusinessContextAccessor context, IAssistantAgentRunner runner,
			IEnumerable<IAssistantAgent> agents, IEnumerable<IPageAction> actions, IEnumerable<IModuleAccessService> modules)
		{ _context = context; _runner = runner; _agents = agents; _actions = actions; _modules = modules; }

		[HttpPost("Check")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> Check(CancellationToken ct = default)
		{
			var me = await _context.TryGetCurrentAsync(ct);
			if (me is not { CompanyId: > 0 } || me.EmployeeId is not int id || id <= 0) return Forbid();

			// The caller must hold at least one agent's act — asked of its module, here where it can be read.
			bool any = false;
			foreach (var agent in _agents)
			{
				var act = _actions.FirstOrDefault(a => a.Key == agent.Act);
				var module = act == null ? null : _modules.FirstOrDefault(m => string.Equals(m.Scope, act.Module, StringComparison.OrdinalIgnoreCase));
				if (module != null && await module.CanAsync(me, act!.Action, cancellationToken: ct)) { any = true; break; }
			}
			if (!any) return Json(new { ok = false, code = "forbidden" });

			var r = await _runner.RunAsync(me.CompanyId, id, ct);
			return Json(new { ok = true, found = r.Findings, sent = r.Sent });
		}
	}
}
