using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.18 — the workload grid. Other people's load is not public (the handover dialog keeps it to the
	// holder and supervisors), so the grid is Tasks.Manage. Moving tasks from a cell goes through /Tasks/BulkUpdate,
	// which authorises every task on its own row — the grid adds no write path of its own.
	public partial class TasksController
	{
		private ITaskWorkloadService WorkloadSvc => _services.GetRequiredService<ITaskWorkloadService>();

		[HttpGet]
		public async Task<IActionResult> Workload(int? team, string? q, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var grid = await WorkloadSvc.GridAsync(gate.CompanyId, team, q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(grid.Total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Grid = grid; ViewBag.Q = q; ViewBag.Team = team;
			ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages;
			ViewBag.Teams = (await TeamAdmin.ListAsync(gate.CompanyId, null, 1, 200, ct)).Rows.Where(t => t.IsActive).ToList();
			ViewBag.People = await TeamAdmin.PeopleAsync(gate.CompanyId, ct);
			return View();
		}

		[HttpGet]
		public async Task<IActionResult> WorkloadCell(int employeeId, string? kind, string? day, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			DateTime? d = DateTime.TryParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
				System.Globalization.DateTimeStyles.None, out var parsed) ? parsed : null;
			var rows = await WorkloadSvc.CellAsync(gate.CompanyId, employeeId, kind ?? "", d, ct);
			bool ar = IsArabicUi();
			return Json(rows.Select(t => new
			{
				id = t.Id, title = ar ? t.Title : (t.TitleEn ?? t.Title), priority = t.Priority, status = t.Status,
				due = t.DueDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), remaining = t.RemainingMinutes,
			}));
		}
	}
}
