using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The accounting screens' door to their on-screen assistant (receipts, payments, journal entries).
	// Bodies are the shared PageAiEndpoints; the [AccPerm] here is the outer gate. Reading is accounting
	// `read`, as the screens are. RUN is `pay` — the [AccPerm("pay")] on CreateReceipt and CreatePayment.
	// The acts that need `post` instead (a customer or supplier card, a journal entry) re-derive `post`
	// themselves in plan and run, so running one of those through this door needs BOTH. The voucher acts
	// also ask the materiality rule (AccountingApproval) in plan and run.
	public partial class AccountingController
	{
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, AccReceiptsPage.PageKey, ct));

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, AccReceiptsPage.PageKey, ct));

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, AccReceiptsPage.PageKey, learning, ct));

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, AccReceiptsPage.PageKey, ct);

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
