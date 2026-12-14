using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.13: BULK ACTIONS and SAVED VIEWS on the task list.
	//   · BulkUpdate authorises EVERY selected task on its own row with the right the change needs
	//     (TaskBulkService.RequiredAction) — the same questions the row menu and the edit form ask — and answers
	//     with one line per refused task, shown in red under the bulk bar.
	//   · Saved views are personal: pinned to the signed-in employee in the signed-in company. Listing the task
	//     list already needs nothing more than being signed in to the company, so saving one's own filters needs
	//     the same and nothing else; the list's own read authorisation still decides which rows a view shows.
	public partial class TasksController
	{
		private ITaskBulkService BulkSvc => _services.GetRequiredService<ITaskBulkService>();
		private ITaskSavedViewService SavedViewSvc => _services.GetRequiredService<ITaskSavedViewService>();

		private static Dictionary<string, string> Localize(Dictionary<string, (string Ar, string En)> errors, bool ar) =>
			errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En);

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> BulkUpdate(TaskBulkInput input, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			bool ar = IsArabicUi();
			if (co == 0) return Json(new { ok = false, errors = new Dictionary<string, string> { ["form"] = T("لم تُحدَّد الشركة.", "The company is not resolved.") } });
			var r = await BulkSvc.ApplyAsync(co, input, CurrentEmployeeId(),
				async (taskId, action) => (await TaskGateAsync(action, taskId)).Ok, ct);
			return Json(new
			{
				ok = r.Ok,
				errors = Localize(r.Errors, ar),
				changed = r.Changed, unchanged = r.Unchanged, refused = r.Refused,
				items = r.Items.Where(i => !i.Ok).Select(i => new { id = i.TaskId, title = i.Title, error = ar ? i.ErrorAr : i.ErrorEn }),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTaskView(TaskSavedViewInput input, CancellationToken ct = default)
		{
			// Reading the task list is the right a saved view rests on; the view itself is pinned to the employee.
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			var r = await SavedViewSvc.SaveAsync(gate.CompanyId, CurrentEmployeeId(), input, ct);
			return Json(new { ok = r.Ok, errors = Localize(r.Errors, IsArabicUi()) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteTaskView(int id, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			var r = await SavedViewSvc.DeleteAsync(gate.CompanyId, CurrentEmployeeId(), id, ct);
			return Json(new { ok = r.Ok, errors = Localize(r.Errors, IsArabicUi()) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DefaultTaskView(int id, bool isDefault, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			var r = await SavedViewSvc.SetDefaultAsync(gate.CompanyId, CurrentEmployeeId(), id, isDefault, ct);
			return Json(new { ok = r.Ok, errors = Localize(r.Errors, IsArabicUi()) });
		}
	}
}
