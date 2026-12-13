using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The CRM screens' door to their on-screen assistant (Opportunities today). Bodies are the shared
	// PageAiEndpoints; the [CrmPerm] here is the outer gate. Reading is CRM `read`, as the screens are. RUN is
	// `edit` — the [CrmPerm("edit")] on MoveOpportunity, DealMove and SaveActivity, the authority every act
	// behind this door needs; the assistant's gate and the act re-check it, and the acts also ask the row's
	// visibility (and a move the stage gate) in plan and run.
	public partial class CrmController
	{
		[HttpGet][CrmPerm("read")]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, CrmDealsPage.PageKey, ct));

		[HttpGet][CrmPerm("read")]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, CrmDealsPage.PageKey, ct));

		[HttpGet][CrmPerm("read")]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, CrmDealsPage.PageKey, learning, ct));

		[HttpGet][CrmPerm("read")]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, CrmDealsPage.PageKey, ct);

		[HttpPost][ValidateAntiForgeryToken][CrmPerm("edit")]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
