using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.10: SKILLS (/Tasks/Skills). Who can do each task type, read from their finished work, their completed
	// courses and the manager's word; and the manager's tools: mark a person qualified or excluded, link a course to a type.
	// Company-wide setup like teams and recurring tasks: Tasks.Manage for the screen and every save, so the page never
	// offers a Save its POST would refuse.
	public partial class TasksController
	{
		private ITaskSkillService SkillSvc => _services.GetRequiredService<ITaskSkillService>();

		[HttpGet]
		public async Task<IActionResult> Skills(string? type = null, string? q = null, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var types = await SkillSvc.TypesAsync(gate.CompanyId, ct);
			// The chosen type, else the first one a team handles, else the first one.
			var current = types.FirstOrDefault(t => t.Code == type) ?? types.FirstOrDefault(t => t.TeamId != null) ?? types.FirstOrDefault();
			var (rows, total) = current == null ? (new List<SkillPersonRow>(), 0)
				: await SkillSvc.PeopleAsync(gate.CompanyId, current.Code, q, page, pageSize, IsArabicUi(), CrossBuy.Hubs.ChatHub.IsOnline, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Types = types;
			ViewBag.Current = current;
			ViewBag.Courses = current == null ? new List<SkillCourseRow>() : await SkillSvc.CoursesAsync(gate.CompanyId, current.Code, ct);
			ViewBag.People = await TeamAdmin.PeopleAsync(gate.CompanyId, ct);
			ViewBag.TypeOptions = await TeamAdmin.TypeOptionsAsync(gate.CompanyId, ct);
			ViewBag.Q = q; ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages; ViewBag.Total = total;
			return View(rows);
		}

		/// stance: Qualified | Excluded | empty = clear the manager's word.
		[HttpPost][ValidateAntiForgeryToken]
		/// level: 1..3 or empty (derived from the record); validUntil: yyyy-MM-dd or empty (no expiry). §10.12.
		public async Task<IActionResult> SetTaskSkill(string type, int employeeId, string? stance, string? note, string? level, string? validUntil, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			bool ar = IsArabicUi();
			int? lvl = null; DateTime? until = null;
			if (!string.IsNullOrWhiteSpace(level))
			{
				if (!int.TryParse(level, out var l)) return Json(new { ok = false, errors = new Dictionary<string, string> { ["level"] = ar ? "اختر المستوى: مبتدئ أو متمكّن أو خبير." : "Choose the level: beginner, proficient or expert." } });
				lvl = l;
			}
			if (!string.IsNullOrWhiteSpace(validUntil))
			{
				if (!DateTime.TryParseExact(validUntil.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
					return Json(new { ok = false, errors = new Dictionary<string, string> { ["validUntil"] = ar ? "اكتب التاريخ بالصيغة سنة-شهر-يوم." : "Enter the date as year-month-day." } });
				until = d;
			}
			var r = await SkillSvc.SetStanceAsync(gate.CompanyId, type, employeeId, string.IsNullOrWhiteSpace(stance) ? null : stance, note, gate.EmployeeId ?? 0, lvl, until, ct);
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		/// validMonths: 1..120 or empty (for good). §10.12.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetTaskTypeCourse(string type, int courseId, bool linked, string? validMonths, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			int? months = null;
			if (!string.IsNullOrWhiteSpace(validMonths))
			{
				if (!int.TryParse(validMonths.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m)) m = -1;
				months = m;
			}
			var r = await SkillSvc.SetCourseAsync(gate.CompanyId, type, courseId, linked, gate.EmployeeId ?? 0, months, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		/// minLevel: 1..3 or empty (any level). §10.12.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetTaskTypeMinLevel(string type, string? minLevel, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			int? lvl = null;
			if (!string.IsNullOrWhiteSpace(minLevel)) lvl = int.TryParse(minLevel, out var l) ? l : -1;
			var r = await SkillSvc.SetMinLevelAsync(gate.CompanyId, type, lvl, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}
	}
}
