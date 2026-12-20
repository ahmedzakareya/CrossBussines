using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.16: MY DAILY LOG — one person's day: work recorded automatically, timer and manual time. Hours are
	// personal data, read on the HoursReport rule: anyone who uses Tasks sees their OWN day; a task administrator
	// (Tasks.Manage) may pick any employee of the company. An employeeId in the query string from anyone else is ignored.
	public partial class TasksController
	{
		[HttpGet]
		public async Task<IActionResult> DayLog(string? date, int? employeeId, string? q, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok || gate.EmployeeId is not > 0) return PermissionRefusedView();
			bool seesAll = (await TaskManageGateAsync()).Ok;
			int who = seesAll && employeeId is > 0 ? employeeId.Value : gate.EmployeeId.Value;
			var db = _services.GetRequiredService<CrossDbContext>();
			var person = await db.Employee.AsNoTracking().Where(e => e.ID == who && e.EmpCompanyID == gate.CompanyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).FirstOrDefaultAsync(ct);
			if (person == null) { who = gate.EmployeeId.Value; person = await db.Employee.AsNoTracking().Where(e => e.ID == who && e.EmpCompanyID == gate.CompanyId).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).FirstOrDefaultAsync(ct); }

			var setting = await TaskWorkCalendarSettings.ReadAsync(db, gate.CompanyId, ct);
			TimeZoneInfo zone;
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(setting.TimeZoneId); } catch { zone = TimeZoneInfo.Utc; }
			var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
			var day = DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.Date : today;
			if (day > today) day = today;   // the future has no log

			var log = await _services.GetRequiredService<ITaskDayLogService>().ForDayAsync(gate.CompanyId, who, day, ct);
			bool ar = IsArabicUi();
			var shown = log.Items.AsEnumerable();
			if (!string.IsNullOrWhiteSpace(q))
			{
				string term = q.Trim();
				shown = shown.Where(i => i.TitleAr.Contains(term, StringComparison.OrdinalIgnoreCase) || i.TitleEn.Contains(term, StringComparison.OrdinalIgnoreCase)
					|| (i.Note ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) || ("#" + i.TaskId) == term || i.TaskId.ToString() == term);
			}
			var list = shown.ToList();
			const int pageSize = 25;
			int pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)pageSize));
			page = Math.Clamp(page, 1, pages);

			// The source module of each linked record, named in the reader's language (one registry read per distinct code).
			var reg = _services.GetService<CrossBuy.BL.Platform.IEntityRegistry>();
			var sources = list.Where(i => i.EntityType != null).Select(i => i.EntityType!).Distinct()
				.ToDictionary(c => c, c => reg != null && reg.TryGetDefinition(c, out var def) && def != null ? (ar ? def.DisplayNameAr : def.DisplayNameEn) : null);

			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Log = log; ViewBag.Items = list.Skip((page - 1) * pageSize).Take(pageSize).ToList(); ViewBag.Shown = list.Count;
			ViewBag.Sources = sources;
			ViewBag.Day = day; ViewBag.Today = today; ViewBag.Q = q; ViewBag.Page = page; ViewBag.Pages = pages;
			ViewBag.SeesAll = seesAll;
			ViewBag.Person = (person?.ID ?? who, EmployeeNames.Of(person?.FullName, person?.FullNameEn), CrossBuy.BL.Hr.PersonTile.Photo(person?.ProfileImage), CrossBuy.BL.Hr.PersonTile.Initials(person?.FullName, person?.FullNameEn));
			// The picker shows each person with their photo (or initials) and presence, online people first: the same list the workload page uses.
			ViewBag.Employees = seesAll ? await TeamAdmin.PeopleAsync(gate.CompanyId, ct) : Array.Empty<TaskTeamPerson>();
			return View();
		}
	}
}
