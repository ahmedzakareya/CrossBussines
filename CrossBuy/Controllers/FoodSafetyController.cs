using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using CrossBuy.Models.Context.Pos;
using CrossBuy.Models.Menu;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CrossBuy.Controllers
{
	// ============================================================================================
	// FOOD SAFETY (HACCP) — /foodsafety. The restaurant/kitchen daily-checks board.
	//
	// Reads and writes ONLY its own FoodSafetyLogs table (via IFoodSafetyService) — no stock, no GL.
	// The board GET is session-gated like the other POS back-office screens; the one write (logging a
	// reading) carries [PosPerm("manage")], the authority CBA001 requires on a mutating POST. The five
	// Ai/* endpoints are the on-screen assistant's door: their body is the shared PageAiEndpoints, and
	// the visible [PosPerm] on each is the outer gate the analyzer can read (the assistant re-derives
	// the same authority inside the service, twice — plan and run).
	// ============================================================================================
	[Route("foodsafety")]
	public class FoodSafetyController : Controller
	{
		private readonly IFoodSafetyService _food;
		private readonly int _companyId;

		public FoodSafetyController(IFoodSafetyService food, IOptions<CrossBuy.Models.Platform.PosCompanyOptions> posCompany)
		{
			_food = food;
			_companyId = posCompany.Value.CatalogCompanyId;
		}

		[HttpGet("")]
		public async Task<IActionResult> Index(CancellationToken ct = default)
		{
			ViewBag.SidebarMenu = MainMenu.Restaurant();
			ViewData["PageAiKey"] = FoodSafetyPage.PageKey;
			var board = await _food.TodayAsync(_companyId, null, DateTime.Now, ct);
			var recent = await _food.RecentAsync(_companyId, null, 25, ct);
			return View("~/Views/FoodSafety/Index.cshtml", new FoodSafetyPageVm { Board = board, Recent = recent });
		}

		[HttpPost("log")]
		[ValidateAntiForgeryToken]
		[PosPerm("manage")]
		public async Task<IActionResult> Log(string checkpoint, string? area, decimal? reading, string? notes, CancellationToken ct = default)
		{
			var (ok, err) = await _food.LogAsync(_companyId, null, checkpoint ?? "", area, reading, notes,
				User?.Identity?.Name, ct);
			TempData[ok ? "FsMsg" : "FsErr"] = ok ? "logged" : (err ?? "error");
			return RedirectToAction(nameof(Index));
		}

		// ---- the on-screen assistant's five doors — body shared, permission local -------------------
		[HttpGet("ai/report")]
		[PosPerm("view")]
		public async Task<IActionResult> AiReport(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ReportAsync(assistant, page, FoodSafetyPage.PageKey, ct));

		[HttpGet("ai/actions")]
		[PosPerm("view")]
		public async Task<IActionResult> AiActions(string? page, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.ActionsAsync(assistant, page, FoodSafetyPage.PageKey, ct));

		[HttpGet("ai/plan")]
		[PosPerm("view")]
		public async Task<IActionResult> AiPlan(string? q, string? page, [FromServices] IPageAssistant assistant,
			[FromServices] IAskService ask, [FromServices] IAskLearning learning,
			CancellationToken ct = default)
			=> Json(await PageAiEndpoints.PlanAsync(assistant, ask, q, page, FoodSafetyPage.PageKey, learning, ct));

		[HttpGet("ai/chat")]
		[PosPerm("view")]
		public Task AiChat(string? q, string? c, string? page, [FromServices] IAssistantChat chat, CancellationToken ct = default)
			=> PageAiEndpoints.ChatAsync(Response, chat, q, c, page, FoodSafetyPage.PageKey, ct);

		[HttpPost("ai/run")]
		[ValidateAntiForgeryToken]
		[PosPerm("manage")]
		public async Task<IActionResult> AiRun([FromBody] PageAiEndpoints.RunInput? input, [FromServices] IPageAssistant assistant, CancellationToken ct = default)
			=> Json(await PageAiEndpoints.RunAsync(assistant, input?.PlanId, ct));
	}

	public sealed class FoodSafetyPageVm
	{
		public FoodSafetyBoard Board { get; set; } = new();
		public IReadOnlyList<FoodSafetyLog> Recent { get; set; } = System.Array.Empty<FoodSafetyLog>();
	}
}
