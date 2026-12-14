using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.14: WORKING TIME for deadlines and escalation. /Tasks/WorkCalendar is company-wide setup (Tasks.Manage,
	// like teams, skills, fields and stages). It edits only the hours, the zone and the switch; the weekend and the holidays
	// are SHOWN from their HR homes (rule pack, official holidays) with a link there — never a second copy to keep in step.
	// /Tasks/WorkDay answers the task form's «is this a working day?» hint (Tasks module Read).
	public partial class TasksController
	{
		private CrossDbContext CalDb => _services.GetRequiredService<CrossDbContext>();

		[HttpGet]
		public async Task<IActionResult> WorkCalendar(CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			var db = CalDb;
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Setting = await TaskWorkCalendarSettings.ReadAsync(db, gate.CompanyId, ct);
			ViewBag.Weekend = await TaskWorkCalendar.WeekendAsync(db, gate.CompanyId, ct);
			var today = DateTime.Today;
			var dates = await new HolidayService(db).HolidayDatesAsync(gate.CompanyId, today, today.AddYears(1));
			var rows = (await new HolidayService(db).GetAllAsync(gate.CompanyId));
			ViewBag.Holidays = dates.OrderBy(d => d).Select(d =>
			{
				var h = rows.FirstOrDefault(x => x.IsRecurring ? (x.HolidayDate.Month == d.Month && x.HolidayDate.Day == d.Day) : x.HolidayDate.Date == d);
				return (Date: d, NameAr: h?.NameAr ?? "", NameEn: h?.NameEn);
			}).ToList();
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveWorkCalendar(TaskWorkCalendarInput input, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			var r = await TaskWorkCalendarSettings.SaveAsync(CalDb, gate.CompanyId, input, gate.EmployeeId ?? 0, ct);
			bool ar = IsArabicUi();
			return Json(new { ok = r.Ok, errors = r.Errors.ToDictionary(kv => kv.Key, kv => ar ? kv.Value.Ar : kv.Value.En) });
		}

		[HttpGet]
		public async Task<IActionResult> WorkDay(string? date, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
				return Json(new { known = false });
			var cal = await TaskWorkCalendar.LoadAsync(CalDb, gate.CompanyId, ct);
			var why = cal.NonWorkingReason(d);
			bool ar = IsArabicUi();
			return Json(new
			{
				known = true, enabled = cal.Enabled, working = why == null,
				reason = why == null ? null : (ar ? why.Value.Ar : why.Value.En),
				next = why == null ? null : cal.NextWorkingDay(d).ToString("yyyy-MM-dd"),
			});
		}
	}
}
