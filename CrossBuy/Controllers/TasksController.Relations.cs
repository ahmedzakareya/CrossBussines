using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.3: SUB-TASKS and FOLLOWERS on the task page (partials _TaskSubTasks and _TaskFollowers).
	//   read the relations        → Read on the task
	//   add a sub-task            → Edit on the parent AND Create in the module (it is a new task)
	//   follow / unfollow MYSELF  → Read on the task (anyone who may see it may ask to hear about it)
	//   add / remove SOMEONE ELSE → Edit on the task
	// Sub-tasks the caller may not read are still COUNTED on the parent but shown without a link to open them.
	public partial class TasksController
	{
		private ITaskRelationsService Relations => _services.GetRequiredService<ITaskRelationsService>();

		[HttpGet]
		public async Task<IActionResult> TaskRelations(int id, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok) return Forbid();
			bool canEdit = (await TaskGateAsync(TasksActions.Edit, id)).Ok;
			bool canCreate = canEdit && (await TaskModuleGateAsync(TasksActions.Create)).Ok;
			var parent = await Relations.ParentOfAsync(read.CompanyId, id, ct);
			var subs = parent == null ? await Relations.SubTasksAsync(read.CompanyId, id, ct) : Array.Empty<SubTaskRow>();
			var followers = await Relations.FollowersAsync(read.CompanyId, id, ct);
			var readable = new List<object>();
			foreach (var s in subs)
			{
				bool open = (await TaskGateAsync(TasksActions.Read, s.Id)).Ok;
				readable.Add(new
				{
					id = s.Id, title = IsAr ? s.Title : (s.TitleEn ?? s.Title), status = s.Status, priority = s.Priority, open,
					due = s.DueDate?.ToString("yyyy-MM-dd"), overdue = s.DueDate is DateTime d && d < DateTime.Now && s.Status is not ("Done" or "Cancelled"),
					assignee = s.Assignee == null ? null : new { id = s.Assignee.Id, name = s.Assignee.Name, photo = s.Assignee.Photo, initials = s.Assignee.Initials },
				});
			}
			int me = read.EmployeeId ?? 0;
			return Json(new
			{
				canEdit, canCreate, me,
				parent = parent == null ? null : new { id = parent.Id, title = IsAr ? parent.Title : (parent.TitleEn ?? parent.Title), status = parent.Status },
				subtasks = readable,
				done = subs.Count(s => s.Status == "Done"),
				following = followers.Any(f => f.Id == me),
				followers = followers.Select(f => new { id = f.Id, name = f.Name, photo = f.Photo, initials = f.Initials }),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AddSubTask(int id, SubTaskInput input, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Edit, id);
			if (!gate.Ok || !(await TaskModuleGateAsync(TasksActions.Create)).Ok)
				return Json(new { ok = false, errors = new Dictionary<string, string> { ["title"] = T("لا تملك صلاحية إضافة مهمة فرعية هنا.", "You may not add a sub-task here.") } });
			var r = await Relations.AddSubTaskAsync(gate.CompanyId, id, input, gate.EmployeeId ?? 0, ct);
			return Json(new { ok = r.Ok, id = r.Id, errors = r.Errors.ToDictionary(kv => kv.Key, kv => IsAr ? kv.Value.Ar : kv.Value.En) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetTaskFollower(int id, int? employeeId, bool follow, CancellationToken ct = default)
		{
			var read = await TaskGateAsync(TasksActions.Read, id);
			if (!read.Ok) return Json(new { ok = false, error = T("لا تملك صلاحية على هذه المهمة.", "You have no access to this task.") });
			int me = read.EmployeeId ?? 0;
			int who = employeeId is > 0 ? employeeId.Value : me;
			if (who != me && !(await TaskGateAsync(TasksActions.Edit, id)).Ok)
				return Json(new { ok = false, error = T("إضافة غيرك متابعًا تحتاج صلاحية تعديل المهمة.", "Adding someone else needs permission to edit the task.") });
			bool ok = follow ? await Relations.FollowAsync(read.CompanyId, id, who, me, ct) : await Relations.UnfollowAsync(read.CompanyId, id, who, ct);
			return Json(new { ok, error = ok ? null : T("تعذّرت الإضافة: الموظف غير نشط في هذه الشركة أو اكتمل عدد المتابعين (30).", "Could not add: the employee is not active in this company, or the task already has 30 followers.") });
		}

		// The person picker for both partials: active employees of the caller's company, searched by name, 20 at a time.
		[HttpGet]
		public async Task<IActionResult> SearchTaskPeople(string? q, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Json(new { results = Array.Empty<object>() });
			var db = _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var query = db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == gate.CompanyId && e.IsActive);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(e => e.FullName.Contains(t) || (e.FullNameEn != null && e.FullNameEn.Contains(t)));
			}
			var rows = await query.OrderBy(e => e.FullName).Take(20).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			return Json(new
			{
				results = rows.Select(e => new { id = e.ID, text = EmployeeNames.Of(e.FullName, e.FullNameEn), photo = PersonTile.Photo(e.ProfileImage), initials = PersonTile.Initials(e.FullName, e.FullNameEn) })
			});
		}
	}
}
