using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.2: RECURRING TASKS (/Tasks/Recurring). Company-wide setup like teams: Tasks.Manage for the screen and
	// every save, so the page never offers a Save its POST would refuse. The generator raises the occurrences.
	public partial class TasksController
	{
		private ITaskRecurrenceService Recurrences => _services.GetRequiredService<ITaskRecurrenceService>();

		[HttpGet]
		public async Task<IActionResult> Recurring(string? q = null, int page = 1, int? id = null, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var (rows, total) = await Recurrences.ListAsync(gate.CompanyId, q, page, pageSize, DateTime.Now, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Q = q; ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages; ViewBag.Total = total; ViewBag.OpenId = id;
			ViewBag.People = await TeamAdmin.PeopleAsync(gate.CompanyId, ct);
			ViewBag.TypeOptions = await TeamAdmin.TypeOptionsAsync(gate.CompanyId, ct);
			return View(rows);
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveRecurring(TaskRecurrenceInput input, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await Recurrences.SaveAsync(gate.CompanyId, input, gate.EmployeeId, DateTime.Now, ct);
			bool ar = IsArabicUi();
			// A definition due TODAY raises today's task now, not at the generator's next tick (up to 15 minutes away).
			// The same reconcile the generator runs: one task per definition per day, so a later tick adds nothing.
			int raised = 0;
			if (r.Ok)
				raised = (await CrossBuy.BL.Platform.Orchestration.TaskRecurrenceReconcile.RunAsync(
					_services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>(),
					_services.GetRequiredService<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationService>(),
					gate.CompanyId, null, ct)).Raised;
			return Json(new { ok = r.Ok, id = r.Id, raised, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetRecurringActive(int id, bool active, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			return Json(new { ok = await Recurrences.SetActiveAsync(gate.CompanyId, id, active, gate.EmployeeId, ct) });
		}
	}
}
