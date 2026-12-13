using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The restaurant POS's door to the on-screen assistant. The BODY of all five endpoints is the shared
	// PageAiEndpoints; what lives here is the PERMISSION the authorization analyzer can read — [PosPerm] on
	// each, the outer gate (the assistant re-derives the same authority inside the service, plan and run).
	// One controller serves every POS page-assistant; the panel passes which page it is, falling back to
	// menu engineering. Report/Actions/Plan/Chat read (GET); Run is the only write (POST, anti-forgery).
	public partial class PosController
	{
		[HttpGet]
		[PosPerm("view")]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, MenuEngineeringPage.PageKey, ct));

		[HttpGet]
		[PosPerm("view")]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, MenuEngineeringPage.PageKey, ct));

		[HttpGet]
		[PosPerm("view")]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, MenuEngineeringPage.PageKey, learning, ct));

		[HttpGet]
		[PosPerm("view")]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, MenuEngineeringPage.PageKey, ct);

		[HttpPost]
		[ValidateAntiForgeryToken]
		[PosPerm("manage")]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));

		// ---- KITCHEN DISPLAY assistant — a SECOND set of doors gated by [PosPerm("kitchen")], not "view".
		// The KDS user signs in with a kitchen role and no back-office permission, so its button must
		// authorize the same people who can open /pos/kitchen. PosAccessService maps "kitchen" straight to
		// IsKitchen(roles) (pos-kitchen or pos-manager), so this gate IS that screen's guard. Default key is
		// the KDS page; the body is the same shared PageAiEndpoints. Design mounts the panel on Kitchen.cshtml
		// pointing at these.
		[HttpGet]
		[PosPerm("kitchen")]
		public async Task<IActionResult> KdsAiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, KdsPage.PageKey, ct));

		[HttpGet]
		[PosPerm("kitchen")]
		public async Task<IActionResult> KdsAiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, KdsPage.PageKey, ct));

		[HttpGet]
		[PosPerm("kitchen")]
		public async Task<IActionResult> KdsAiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, KdsPage.PageKey, learning, ct));

		[HttpGet]
		[PosPerm("kitchen")]
		public Task KdsAiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, KdsPage.PageKey, ct);

		[HttpPost]
		[ValidateAntiForgeryToken]
		[PosPerm("kitchen")]
		public async Task<IActionResult> KdsAiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
