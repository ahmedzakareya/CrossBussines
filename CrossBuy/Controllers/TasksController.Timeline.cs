using CrossBuy.BL;
using CrossBuy.Models.Menu;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.4: TIMELINE (Gantt). One row per person, one bar per OPEN task from when it was created to its
	// due date. The rows are the SAME authorised read the list and the board use (TaskService.GetTasksAsync →
	// AuthorizedBaseAsync), so the timeline shows nothing the list would not. A task blocked by a predecessor is
	// drawn hatched and names what it waits for; an overdue one is drawn in danger. An arrow joins each
	// predecessor to its successor when both are shown (§10.19); a finish-bound edge whose dates clash is drawn red. Read-only: dragging is not
	// offered, because moving a due date is an edit with its own notice and belongs to the task form.
	public partial class TasksController
	{
		public const int TimelineCap = 200;

		[HttpGet]
		public async Task<IActionResult> Timeline(string scope = "mine", string? q = null, int? assignee = null, string? priority = null)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (scope != "all") scope = "mine";
			int me = CurrentEmployeeId();
			ViewBag.SidebarMenu = MainMenu.Tasks();
			ViewBag.Scope = scope; ViewBag.Q = q; ViewBag.Assignee = assignee; ViewBag.Priority = priority;
			ViewBag.Employees = await _tasks.ActiveEmployeesAsync(co);
			var rows = await _tasks.GetTasksAsync(co, scope, me, null, priority, q, 1, TimelineCap, "inprogress", assignee, "due");
			ViewBag.Capped = rows.Count >= TimelineCap;
			ViewBag.NoDue = rows.Count(r => r.DueDate == null);
			var dated = rows.Where(r => r.DueDate != null).ToList();
			ViewBag.Blocking = await _deps.BlockingStateManyAsync(co, dated.Select(r => r.Id).ToList());
			// §10.19: arrows only between two bars on this screen — never toward a task the authorised read withheld.
			ViewBag.Edges = await _deps.EdgesAmongAsync(co, dated.Select(r => r.Id).ToList());
			return View(dated);
		}
	}
}
