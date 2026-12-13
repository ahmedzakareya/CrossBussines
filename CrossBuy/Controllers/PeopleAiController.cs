using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The People (employee self-service) screens' door to their on-screen assistant — My leaves today.
	//
	// ITS OWN CONTROLLER, NOT A PARTIAL OF PeopleController: that file belongs to the HR programme, and the
	// assistant needs nothing of it. Bodies are the shared PageAiEndpoints.
	//
	// THE OUTER GATE IS THE SESSION; THE AUTHORITY IS THE ASSISTANT'S. People screens have no module
	// permission attribute — every employee owns their own — so there is no [XxxPerm] to copy. Every page
	// and act here declares PageAuthority.Self(employee-request), which the assistant's gate asks of HR
	// about the CALLER in report, plan and run; the decide act also asks the request row's own gate.
	public class PeopleAiController : Controller
	{
		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, HrLeavesPage.PageKey, ct));

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, HrLeavesPage.PageKey, ct));

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, HrLeavesPage.PageKey, learning, ct));

		[SessionValidation][HttpGet]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, HrLeavesPage.PageKey, ct);

		/// RUN asks HR, in the body, the question PeopleController.SelfServiceSubjectAsync asks before every
		/// self-service write: may the caller raise requests ABOUT THEMSELVES. The assistant then asks the act's
		/// own authority again (and the decide act the request row's gate) — this is the outer door, not the only one.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant,
			[FromServices] CrossBuy.BL.IHrAccessService hr, [FromServices] CrossBuy.BL.Platform.IBusinessContextAccessor contexts,
			CancellationToken ct = default)
		{
			var ctx = await contexts.TryGetCurrentAsync(ct);
			bool self = ctx is { CompanyId: > 0 } && ctx.EmployeeId is int me && me > 0
				&& await hr.CanAsync(ctx, CrossBuy.BL.HrActions.EmployeeRequest,
					CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(me, ctx.CompanyId), ct);
			if (!self) return StatusCode(403, new { ok = false });
			return Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
		}
	}
}
