using CrossBuy.BL;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10 #2: TAGS ON A TASK. The vocabulary and the assignment rules already exist as a platform service
	// (BL/Platform/TagService.cs, shared with CRM, which names Task as a supported entity type); until now no task
	// screen ever called it. This partial is only the task's door to it: read on the task to see its tags, EDIT on
	// the task to change them, and the service makes the three-way company check (tag, task, caller).
	// The vocabulary itself is curated on the one shared screen (/Crm/Tags): no second tag list for tasks.
	public partial class TasksController
	{
		private ITagService TagSvc => _services.GetRequiredService<ITagService>();

		[HttpGet]
		public async Task<IActionResult> TaskTags(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok) return Forbid();
			bool canEdit = (await TaskGateAsync(TasksActions.Edit, id)).Ok;
			var mine = await TagSvc.GetEntityTagsAsync(read.CompanyId, EntityRegistry.Task, id, ct);
			// The picker offers active tags only; a tag archived since it was attached still shows on the task (history).
			var all = canEdit ? await TagSvc.GetTagsAsync(read.CompanyId, includeArchived: false, ct) : Array.Empty<CrossBuy.Models.Context.Platform.Tag>();
			return Json(new
			{
				canEdit,
				tags = mine.Select(t => new { id = t.ID, name = t.Name, active = t.IsActive }),
				all = all.Select(t => new { id = t.ID, name = t.Name }),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetTaskTags(int id, [FromForm] int[]? tagIds, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Edit, id);
			if (!gate.Ok) return Json(new { ok = false, errors = new { tagIds = T("لا تملك صلاحية تعديل هذه المهمة.", "You may not edit this task.") } });
			var ids = (tagIds ?? Array.Empty<int>()).Where(x => x > 0).Distinct().ToList();
			if (ids.Count > 10) return Json(new { ok = false, errors = new { tagIds = T("الحد الأقصى عشرة وسوم للمهمة.", "A task can carry at most ten tags.") } });
			var (ok, err) = await TagSvc.SetEntityTagsAsync(gate.CompanyId, EntityRegistry.Task, id, ids, gate.EmployeeId, ct);
			if (!ok) return Json(new { ok = false, errors = new { tagIds = IsArabicUi() ? (err ?? "تعذّر الحفظ") : "The tags could not be saved." } });
			var now = await TagSvc.GetEntityTagsAsync(gate.CompanyId, EntityRegistry.Task, id, ct);
			return Json(new { ok = true, tags = now.Select(t => new { id = t.ID, name = t.Name, active = t.IsActive }) });
		}
	}
}
