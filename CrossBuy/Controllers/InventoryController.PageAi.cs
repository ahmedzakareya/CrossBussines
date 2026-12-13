using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// THE STORE'S DOOR TO THE ASSISTANT.
	//
	// The BODY of all five endpoints is PageAiEndpoints, shared with the hospital and with every
	// module that follows. What lives HERE, and what must live here, is the PERMISSION: each
	// action carries [InvPerm] naming the inventory action the assistant will ask for — "read" to
	// look, "doc" to move stock, the same two the module's own screens use.
	//
	// WHY NOT A BASE CONTROLLER OR A FILTER. Either would have been one gate for every module, and
	// "the inventory assistant is gated by the hospital's permission" is not a sentence anybody
	// should be able to write. Static helpers cannot carry an attribute and cannot be mistaken for
	// carrying one, so the authority stays visible at the door where the analyzer and a reader
	// both see it. IPageAssistant re-derives the real authority twice behind it — once to plan,
	// once to run — which is what actually protects the data; this is what makes it READABLE.
	//
	// READING PLANS, WRITING RUNS. Report, Actions, Plan and Chat are GETs because none of them
	// writes: a plan is a description of a write, not the write. Run is the only POST and carries
	// the anti-forgery token.
	//
	// THIS FILE IS A PARTIAL so InventoryController.cs itself is untouched but for the word
	// `partial` — that file carries another engineer's uncommitted work.
	// ==========================================================================================
	public partial class InventoryController
	{
		// ---- the report: where the store stands ---------------------------------------------------
		[HttpGet, InvPerm("read")]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, InventoryPage.PageKey, ct));

		// ---- the catalogue: what it can be asked to DO here ------------------------------------------
		[HttpGet, InvPerm("read")]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, InventoryPage.PageKey, ct));

		// ---- the plan: what it WOULD do, nothing written -----------------------------------------------
		//
		// "doc", not "read". A plan is read-only, but it is the first half of a write and the person
		// who may not move stock has no business being shown a filled-in transfer to confirm. The act
		// itself re-checks the same authority before it runs.
		[HttpGet, InvPerm("doc")]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, InventoryPage.PageKey, learning, ct));

		// ---- the conversation: the local model writes, streamed, grounded ---------------------------------
		[HttpGet, InvPerm("read")]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat,
			CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, InventoryPage.PageKey, ct);

		// ---- the run: the only one of the five that writes -------------------------------------------------
		[HttpPost, ValidateAntiForgeryToken, InvPerm("doc")]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input,
			[FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));

		// ==========================================================================================
		// BUYING HAS ITS OWN DOOR, BECAUSE IT HAS ITS OWN PERMISSION.
		//
		// The four endpoints above are gated by "doc" — the authority that moves stock. Purchasing
		// is gated by "purchase", and the two are SEPARATE grants in this module: InvPermAttribute
		// documents them as "read | doc | purchase | manage" and InventoryAccessService checks each
		// one on its own.
		//
		// Routing purchasing through the "doc" door would have been a false refusal, not a safe
		// one: a buyer who holds "purchase" and not "doc" — exactly the person this act exists for
		// — would be turned away at a door that names an authority their act never needed. And
		// widening that door to "read" instead would have made every write-side endpoint in the
		// module look read-only to anybody reading the source, which is the thing CORRECTION-004
		// is about.
		//
		// So the door matches the act. The body is still the shared one; only the attribute differs.
		// ==========================================================================================
		[HttpGet, InvPerm("purchase")]
		public async Task<IActionResult> AiPurchasingPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, PurchasingPage.PageKey, learning, ct));

		[HttpPost, ValidateAntiForgeryToken, InvPerm("purchase")]
		public async Task<IActionResult> AiPurchasingRun([FromBody] PageAiEndpoints.RunInput? input,
			[FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
