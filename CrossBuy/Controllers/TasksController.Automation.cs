using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.17 — no-code automation rules («when → if → then»). Company-wide setup, so every action is
	// Tasks.Manage, like teams, stages, fields and working hours. The rules run later in the outbox worker with no
	// signed-in person; what they may do was decided HERE, by a manager, and is re-checked against the company
	// when they run (TaskAutomationService).
	public partial class TasksController
	{
		private ITaskAutomationService AutomationSvc => _services.GetRequiredService<ITaskAutomationService>();

		[HttpGet]
		public async Task<IActionResult> Automations(string? q, int page = 1, string? tab = null, int? rule = null, int runPage = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 15;
			var (rows, total) = await AutomationSvc.ListAsync(gate.CompanyId, q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			var (runs, runTotal) = await AutomationSvc.RunsAsync(gate.CompanyId, rule, runPage, pageSize, ct);
			int runPages = Math.Max(1, (int)Math.Ceiling(runTotal / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Rows = rows; ViewBag.Total = total; ViewBag.Q = q;
			ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages;
			ViewBag.Runs = runs; ViewBag.RunTotal = runTotal; ViewBag.RunPage = Math.Min(Math.Max(1, runPage), runPages); ViewBag.RunPages = runPages;
			ViewBag.Tab = tab == "runs" ? "runs" : "rules"; ViewBag.Rule = rule;
			ViewBag.Options = await AutomationSvc.OptionsAsync(gate.CompanyId, ct);
			// Run times are stored in UTC and shown in the company's working-time zone, as «My daily log» does.
			var cal = await TaskWorkCalendarSettings.ReadAsync(CalDb, gate.CompanyId, ct);
			TimeZoneInfo zone;
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(cal.TimeZoneId); } catch { zone = TimeZoneInfo.Utc; }
			ViewBag.Zone = zone;
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveAutomation(TaskAutomationInput input, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await AutomationSvc.SaveAsync(gate.CompanyId, input ?? new TaskAutomationInput(), gate.EmployeeId ?? 0, ct);
			return Json(new { ok = r.Ok, id = r.Id, errors = Localize(r.Errors, IsArabicUi()) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteAutomation(int id, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			bool ok = await AutomationSvc.DeleteAsync(gate.CompanyId, id, gate.EmployeeId ?? 0, ct);
			return Json(new { ok, errors = ok ? new Dictionary<string, string>() : new Dictionary<string, string> { ["form"] = T("القاعدة غير موجودة.", "The rule does not exist.") } });
		}
	}
}
