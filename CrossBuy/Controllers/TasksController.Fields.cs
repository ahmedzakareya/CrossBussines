using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.11: CUSTOM FIELDS ON TASKS. /Tasks/Fields defines them (per task type, or for every task) — company-wide
	// setup, so Tasks.Manage for the screen and its save, like teams and skills. A task's own values are read with READ on
	// that task and saved with EDIT on it (the same two gates as its tags), from the card on the task's page.
	public partial class TasksController
	{
		private ITaskFieldService FieldSvc => _services.GetRequiredService<ITaskFieldService>();

		/// type: a task type code, "*" = the fields for every task, empty = all.
		[HttpGet]
		public async Task<IActionResult> Fields(string? type = null, string? q = null, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			string? scope = string.IsNullOrWhiteSpace(type) ? null : type == "*" ? "" : type;
			var all = await FieldSvc.FieldsAsync(gate.CompanyId, scope, ct);
			if (!string.IsNullOrWhiteSpace(q))
			{
				string s = q.Trim();
				all = all.Where(f => f.Label.Contains(s, StringComparison.OrdinalIgnoreCase) || (f.LabelEn ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
			}
			int pages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)pageSize));
			page = Math.Min(Math.Max(1, page), pages);
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.TypeOptions = await TeamAdmin.TypeOptionsAsync(gate.CompanyId, ct);
			ViewBag.Type = type ?? ""; ViewBag.Q = q; ViewBag.Page = page; ViewBag.Pages = pages; ViewBag.Total = all.Count;
			return View(all.Skip((page - 1) * pageSize).Take(pageSize).ToList());
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTaskField(int id, string? label, string? labelEn, string? fieldType, string? options, string? optionsEn,
			bool required, int sortOrder, bool isActive, string? scope, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await FieldSvc.SaveFieldAsync(gate.CompanyId,
				new TaskFieldDef(id, label ?? "", labelEn, fieldType ?? "", options, optionsEn, required, sortOrder, isActive, scope), ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		[HttpGet]
		public async Task<IActionResult> TaskFields(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok) return Forbid();
			bool canEdit = (await TaskGateAsync(TasksActions.Edit, id)).Ok;
			var rows = await FieldSvc.ForTaskAsync(read.CompanyId, id, ct);
			bool ar = IsArabicUi();
			return Json(new
			{
				canEdit,
				fields = rows.Select(r => new
				{
					id = r.Field.Id, label = ar ? r.Field.Label : (string.IsNullOrWhiteSpace(r.Field.LabelEn) ? r.Field.Label : r.Field.LabelEn),
					type = r.Field.FieldType, required = r.Field.Required, value = r.Value,
					// Select: the value stored is the Arabic option; English screens show its twin.
					options = TaskFieldService.OptionsOf(r.Field.Options),
					optionsEn = TaskFieldService.OptionsOf(r.Field.OptionsEn),
				}),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetTaskFields(int id, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Edit, id);
			if (!gate.Ok) return Json(new { ok = false, errors = new Dictionary<string, string> { ["form"] = T("لا تملك صلاحية تعديل هذه المهمة.", "You may not edit this task.") } });
			var values = new Dictionary<int, string?>();
			foreach (var key in Request.Form.Keys)
				if (key.StartsWith("f", StringComparison.Ordinal) && int.TryParse(key[1..], out int fid) && fid > 0)
					values[fid] = Request.Form[key].LastOrDefault();
			var r = await FieldSvc.SetValuesAsync(gate.CompanyId, id, values, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}
	}
}
