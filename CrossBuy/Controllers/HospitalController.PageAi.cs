using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// THE HOSPITAL'S DOOR TO THE ASSISTANT THAT SITS ON THE SCREEN ITSELF.
	//
	// The BODY of all five endpoints is PageAiEndpoints, shared with every other module. What is
	// here, and what must stay here, is the PERMISSION: each action carries [HospitalPerm] naming
	// the hospital action the assistant will ask for. IPageAssistant re-derives the authority for
	// itself — twice, once to plan and once to run — but that check happens inside a service where
	// the authorization analyzer cannot see it, and an endpoint whose only protection is invisible
	// is exactly the shape CORRECTION-004 was written about. Two gates, and the outer one can be
	// read from the source.
	//
	// READING PLANS, WRITING RUNS. Report, Actions, Plan and Chat are GETs because none of them
	// writes: a plan is a description of a write, not the write. Run is the only POST, carries the
	// anti-forgery token, and is gated by "book" — the same authority the desk's own buttons need.
	// ==========================================================================================
	public partial class HospitalController
	{
		// ---- the report: where this screen stands -------------------------------------------------
		[HospitalReceptionAllowed]
		[HttpGet("Ai/Report")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> FrontDeskAiReport(string? page, [FromServices] IPageAssistant assistant,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, HospitalPage.PageKey, ct));

		// ---- the catalogue: what the assistant can be asked to DO here ------------------------------
		[HospitalReceptionAllowed]
		[HttpGet("Ai/Actions")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> FrontDeskAiActions(string? page, [FromServices] IPageAssistant assistant,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, HospitalPage.PageKey, ct));

		// ---- the plan: what it WOULD do, nothing written ---------------------------------------------
		[HospitalReceptionAllowed]
		[HttpGet("Ai/Plan")]
		[HospitalPerm(HospitalActions.Book)]
		public async Task<IActionResult> FrontDeskAiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, HospitalPage.PageKey, learning, ct));

		// ---- the conversation: the model writes, streamed, grounded ------------------------------------
		[HospitalReceptionAllowed]
		[HttpGet("Ai/Chat")]
		[HospitalPerm(HospitalActions.Read)]
		public Task FrontDeskAiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat,
			CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, HospitalPage.PageKey, ct);

		// ---- the run: the only thing here that writes --------------------------------------------------
		[HospitalReceptionAllowed]
		[HttpPost("Ai/Run"), ValidateAntiForgeryToken]
		[HospitalPerm(HospitalActions.Book)]
		[HospitalIdempotent]   // H166: sent twice, done once — and the plan store takes the plan as it hands it over
		public async Task<IActionResult> FrontDeskAiRun([FromBody] PageAiEndpoints.RunInput? input,
			[FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
