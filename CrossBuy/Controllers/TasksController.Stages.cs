using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.12: STAGES PER TASK TYPE. /Tasks/Stages defines a type's own stages — company-wide setup, so
	// Tasks.Manage for the screen and its save, like teams, skills and fields. A task's stage is read with READ on that
	// task and moved with EDIT on it (the same right the status dropdown and the board drag need).
	public partial class TasksController
	{
		private ITaskStageService StageSvc => _services.GetRequiredService<ITaskStageService>();

		[HttpGet]
		public async Task<IActionResult> Stages(string? type = null, string? q = null, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var typeOptions = await TeamAdmin.TypeOptionsAsync(gate.CompanyId, ct);
			var counts = await StageSvc.CountsAsync(gate.CompanyId, ct);
			// The chosen type, else the first one that has stages, else the first one.
			string? current = typeOptions.Any(o => o.Code == type) ? type
				: typeOptions.Select(o => o.Code).FirstOrDefault(c => counts.ContainsKey(c)) ?? typeOptions.FirstOrDefault()?.Code;
			var all = current == null ? new List<TaskStageDef>() : await StageSvc.StagesAsync(gate.CompanyId, current, ct);
			var shown = all;
			if (!string.IsNullOrWhiteSpace(q))
			{
				string s = q.Trim();
				shown = all.Where(x => x.NameAr.Contains(s, StringComparison.OrdinalIgnoreCase) || (x.NameEn ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
					|| x.Code.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
			}
			int pages = Math.Max(1, (int)Math.Ceiling(shown.Count / (double)pageSize));
			page = Math.Min(Math.Max(1, page), pages);
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.TypeOptions = typeOptions;
			ViewBag.Counts = counts;
			ViewBag.AllStages = all;
			ViewBag.Type = current ?? ""; ViewBag.Q = q; ViewBag.Page = page; ViewBag.Pages = pages; ViewBag.Total = shown.Count;
			return View(shown.Skip((page - 1) * pageSize).Take(pageSize).ToList());
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTaskStage(TaskStageInput input, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await StageSvc.SaveStageAsync(gate.CompanyId, input, gate.EmployeeId ?? 0, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		[HttpGet]
		public async Task<IActionResult> TaskStage(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok) return Forbid();
			var state = await StageSvc.ForTaskAsync(read.CompanyId, id, ct);
			if (state == null) return Json(new { has = false });
			bool canEdit = (await TaskGateAsync(TasksActions.Edit, id)).Ok;
			bool ar = IsArabicUi();
			object Row(TaskStageDef s) => new { code = s.Code, name = ar ? s.NameAr : (s.NameEn ?? s.NameAr), category = s.Category };
			return Json(new
			{
				has = true, canEdit,
				current = state.Current == null ? null : Row(state.Current),
				next = state.Next.Select(Row),
				all = state.All.Select(Row),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> MoveTaskStage(int id, string? stage, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Edit, id);
			if (!gate.Ok) return Json(new { ok = false, errors = new Dictionary<string, string> { ["stage"] = T("لا تملك صلاحية تعديل هذه المهمة.", "You may not edit this task.") } });
			var r = await StageSvc.MoveAsync(gate.CompanyId, id, stage ?? "", CurrentEmployeeId(), ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}
	}
}
