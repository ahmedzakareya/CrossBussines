using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The calendar's door to its on-screen assistant. Bodies are the shared PageAiEndpoints.
	//
	// ITS OWN CONTROLLER, NOT A PARTIAL OF CalendarController — the People door's pattern: the assistant needs
	// nothing of that controller, and the calendar has no [XxxPerm] attribute to copy. Its permission policy
	// is ICalendarAccessService, asked in the body exactly as CalendarController.Save asks it of a new event:
	// `read` to look, `create` to run. The assistant then asks the page's and the act's own authority again in
	// report, plan and run — this is the outer door, not the only one.
	public class CalendarAiController : Controller
	{
		private readonly ICalendarAccessService _access;
		private readonly CrossBuy.BL.Platform.IBusinessContextAccessor _contexts;

		public CalendarAiController(ICalendarAccessService access, CrossBuy.BL.Platform.IBusinessContextAccessor contexts)
		{ _access = access; _contexts = contexts; }

		private async Task<bool> MayAsync(string action, CancellationToken ct)
		{
			var ctx = await _contexts.TryGetCurrentAsync(ct);
			return ctx != null && await _access.CanAsync(ctx, action, null, ct);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> !await MayAsync(CalendarActions.Read, ct) ? StatusCode(403, new { ok = false })
				: Json(await PageAiEndpoints.ReportAsync(assistant, page, CalendarPage.PageKey, ct));

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> !await MayAsync(CalendarActions.Read, ct) ? StatusCode(403, new { ok = false })
				: Json(await PageAiEndpoints.ActionsAsync(assistant, page, CalendarPage.PageKey, ct));

		[SessionValidation][HttpGet]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning, CancellationToken ct = default)
			=> !await MayAsync(CalendarActions.Read, ct) ? StatusCode(403, new { ok = false })
				: Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, CalendarPage.PageKey, learning, ct));

		[SessionValidation][HttpGet]
		public async Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
		{
			if (!await MayAsync(CalendarActions.Read, ct)) { Response.StatusCode = 403; return; }
			await PageAiEndpoints.ChatAsync(Response, chat, q, c, page, CalendarPage.PageKey, ct);
		}

		/// RUN asks `create` — what CalendarController.Save asks of a new event, and the only thing an act here does.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> !await MayAsync(CalendarActions.Create, ct) ? StatusCode(403, new { ok = false })
				: Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
