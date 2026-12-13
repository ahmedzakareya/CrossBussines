using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// The tasks screen's door to its on-screen assistant. The bodies are the shared PageAiEndpoints; the
	// [TaskPerm] here is the outer gate the authorization analyzer reads.
	//
	// RUN IS GATED ON `read`, NOT ON A WRITE ACTION, AND THAT IS DELIBERATE. The two acts behind it need
	// different authority — `create` for a new task, `complete` asked of the TASK ITSELF for finishing
	// one — and an ordinary employee holds `complete` only on their own rows, never at module level. A
	// module-level write gate here would refuse the very people the screen lets finish their work. The
	// real question is asked inside, by the gate (the act's declared action) and by the act (the row),
	// on the plan and again on the run.
	public partial class TasksController
	{
		[HttpGet]
		[TaskPerm(TasksActions.Read)]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, TasksPage.PageKey, ct));

		[HttpGet]
		[TaskPerm(TasksActions.Read)]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, TasksPage.PageKey, ct));

		[HttpGet]
		[TaskPerm(TasksActions.Read)]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, TasksPage.PageKey, learning, ct));

		[HttpGet]
		[TaskPerm(TasksActions.Read)]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, TasksPage.PageKey, ct);

		[HttpPost]
		[ValidateAntiForgeryToken]
		[TaskPerm(TasksActions.Read)]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}
}
