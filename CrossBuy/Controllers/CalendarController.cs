using System.Globalization;
using System.Security.Claims;
using System.Text;
using CrossBuy.BL;
using CrossBuy.Hubs;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.Controllers
{
    // Company Calendar (Metronic demo39 calendar — FullCalendar). Events: personal or company-wide + invited attendees.
    [SessionValidation]
    public class CalendarController : Controller
    {
        private readonly ICalendarService _cal;
        private readonly IEmployeeService _employees;
        private readonly IStringLocalizer<SharedResources> _sr;
        // After-save announcements (bell, e-mail invitation, refetch signal) — moved out of this controller
        // so the assistant's meeting act uses the same code. See BL/CalendarInvitations.cs.
        private readonly ICalendarInvitations _invitations;
        private readonly CrossDbContext _db;
        // Recurrence, time zone, resources, conflicts and availability. Read-only over CalendarEvents;
        // it writes only its own satellite tables, so the existing calendar path is untouched.
        private readonly CrossBuy.BL.TasksCalendar.ICalendarSchedulingService _scheduling;
        // The calendar's own permission policy. Declared as ICalendarAccessService, which INHERITS
        // IModuleAccessService — a real authority, not an exemption.
        private readonly ICalendarAccessService _calendarAccess;
        private readonly CrossBuy.BL.Platform.IBusinessContextAccessor _businessContexts;

        public CalendarController(ICalendarService cal, IEmployeeService employees, ICalendarInvitations invitations,
            IStringLocalizer<SharedResources> sr, CrossDbContext db,
            CrossBuy.BL.TasksCalendar.ICalendarSchedulingService scheduling,
            ICalendarAccessService calendarAccess, CrossBuy.BL.Platform.IBusinessContextAccessor businessContexts)
        { _cal = cal; _employees = employees; _invitations = invitations; _sr = sr; _db = db; _scheduling = scheduling; _calendarAccess = calendarAccess; _businessContexts = businessContexts; }

        // Real-time signal: tell every open calendar in the company to refetch (visibility is enforced server-side).
        private Task BroadcastCalendarChangedAsync(int companyId) => _invitations.ChangedAsync(companyId);

        private async Task<(int empId, int companyId)?> MeAsync()
        {
            var uid = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(uid)) return null;
            var emp = await _employees.GetEmployeeByUserIdAsync(uid);
            if (emp == null) return null;
            var companyId = await _db.Employee.AsNoTracking().Where(e => e.ID == emp.ID).Select(e => e.EmpCompanyID).FirstOrDefaultAsync();
            return (emp.ID, companyId);
        }

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var me = await MeAsync(); if (me == null) return RedirectToAction("Login", "Account");
            // Without this the Inventory layout falls back to MainMenu.Inventory() — the wrong menu on a
            // Calendar screen.
            ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Calendar();
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> Events(DateTime? from, DateTime? to)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            return Json(await _cal.ListAsync(me.Value.companyId, me.Value.empId, from, to));
        }

        // today's timed events for the app-wide reminder/alarm (approaching toast + forced modal at start time)
        [HttpGet]
        public async Task<IActionResult> Upcoming()
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var now = DateTime.Now;
            var endOfDay = now.Date.AddDays(1).AddSeconds(-1);
            var list = await _cal.ListAsync(me.Value.companyId, me.Value.empId, now.AddHours(-1), endOfDay);
            return Json(list.Where(e => !e.allDay)
                .Select(e => new { e.id, e.title, e.start, e.end, e.location, e.description, e.ownerName }));
        }

        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var ev = await _cal.GetAsync(me.Value.companyId, me.Value.empId, id);
            return ev == null ? NotFound() : Json(ev);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string title, string? titleEn, string? description, string? location,
            bool allDay, DateTime start, DateTime? end, string? scope, string? attendees,
            string? descriptionEn = null, string? locationEn = null)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();

            // AUTHORIZATION, ASKED BEFORE ANYTHING ELSE. CalendarService.SaveAsync already refuses a
            // non-owner by throwing, so this WIDENS NOTHING — it is a second, earlier refusal, and every
            // caller this admits is still owner-checked below. What it adds is an authority the analyzer
            // can see: an ownership comparison buried in a service is invisible to it, which is why this
            // endpoint sat in the authorization baseline as debt while behaving correctly.
            //
            // Edit for an existing event, Create for a new one: CanEventAsync names a row, and there is no
            // row to name when id is 0. There is deliberately no `delete` action — CalendarActions says the
            // calendar's delete rule IS its edit rule.
            var ctx = await _businessContexts.TryGetCurrentAsync();
            var mayWrite = ctx != null && (id > 0
                ? await _calendarAccess.CanEventAsync(ctx, CalendarActions.Edit, id)
                : await _calendarAccess.CanAsync(ctx, CalendarActions.Create, null));
            if (!mayWrite) return Json(new { ok = false, error = _sr["not_authorized"].Value });

            if (string.IsNullOrWhiteSpace(title)) return Json(new { ok = false, error = "title_required" });
            var att = (attendees ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out var n) ? n : 0).Where(n => n > 0).ToList();
            try
            {
                var newId = await _cal.SaveAsync(me.Value.companyId, me.Value.empId, new CalEventInput
                {
                    Id = id, Title = title, TitleEn = titleEn,
                    Description = description, DescriptionEn = descriptionEn,
                    Location = location, LocationEn = locationEn,
                    AllDay = allDay, StartAt = start, EndAt = end,
                    Scope = scope == "Company" ? "Company" : "Personal", Attendees = att
                });
                // Bell + e-mail invitation per attendee: ICalendarInvitations, shared with the assistant's
                // meeting act so an event saved by sentence reaches its attendees the same way.
                int invited = await _invitations.AnnounceAsync(me.Value.companyId, me.Value.empId, newId, title, att);
                // real-time: refetch on every open calendar in the company
                try { await BroadcastCalendarChangedAsync(me.Value.companyId); } catch { }
                return Json(new { ok = true, id = newId, invited });
            }
            catch (UnauthorizedAccessException) { return Json(new { ok = false, error = "not_owner" }); }
            catch (InvalidOperationException) { return Json(new { ok = false, error = "not_found" }); }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();

            // Same gate as Save, same reason, and the same non-widening: DeleteAsync already returns false
            // for a non-owner. The refusal is `{ ok = false }` with NO error string ON PURPOSE — that is
            // byte-for-byte what a caller already gets for a deleted, absent or other-company id, and the
            // service returns false for all of those identically so an id cannot be probed. Adding
            // "not_authorized" here would separate "exists but not yours" from "does not exist".
            var ctx = await _businessContexts.TryGetCurrentAsync();
            if (ctx == null || !await _calendarAccess.CanEventAsync(ctx, CalendarActions.Edit, id))
                return Json(new { ok = false });

            var ok = await _cal.DeleteAsync(me.Value.companyId, me.Value.empId, id);
            if (ok) { try { await BroadcastCalendarChangedAsync(me.Value.companyId); } catch { } }
            return Json(new { ok });
        }

        // attendees people-picker: company employees (id + name + photo) matching a query
        [HttpGet]
        public async Task<IActionResult> Attendees(string? q)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
            var query = _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == me.Value.companyId && e.IsActive);
            var t = (q ?? "").Trim();
            if (t.Length > 0) query = query.Where(e => e.FullName.Contains(t) || (e.FullNameEn != null && e.FullNameEn.Contains(t)));
            var rows = await query.OrderBy(e => e.FullName).Take(8)
                .Select(e => new { e.ID, e.FullName, e.FullNameEn, e.Email, e.ProfileImage }).ToListAsync();
            return Json(rows.Select(e => new { id = e.ID, name = isAr ? e.FullName : (e.FullNameEn ?? e.FullName), email = e.Email, photo = e.ProfileImage }));
        }


        // ==========================================================================================
        // SCHEDULING — recurrence, time zone, resources, conflicts, availability.
        //
        // Every read here returns OCCURRENCES, not rows. A weekly meeting is one row and many
        // occurrences; a screen that drew rows would show it once and be wrong for every other week.
        // ==========================================================================================

        // Both day grids take a TYPED page model, not a bag of anonymous projections. An anonymous type
        // is internal to CrossBuy.dll, and in Development the views are compiled at runtime into their
        // own assembly — so `emp.ID` bound dynamically threw RuntimeBinderException ("'object' does not
        // contain a definition for 'ID'") and Timeline was a hard 500. ResourceView had the same bug on
        // `b.ResourceId` and only looked healthy because the company had no CalendarResources rows yet.
        // The join now happens in the service, which is testable without rendering HTML.
        [HttpGet]
        public async Task<IActionResult> Timeline(DateTime? day, CancellationToken ct = default)
        {
            var me = await MeAsync(); if (me == null) return RedirectToAction("Login", "Account");
            ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Calendar();
            return View("Timeline", await _scheduling.BuildTimelinePageAsync(me.Value.companyId, (day ?? DateTime.Today).Date, ct));
        }

        [HttpGet]
        public async Task<IActionResult> ResourceView(DateTime? day, CancellationToken ct = default)
        {
            var me = await MeAsync(); if (me == null) return RedirectToAction("Login", "Account");
            ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Calendar();
            return View("ResourceView", await _scheduling.BuildResourcePageAsync(me.Value.companyId, (day ?? DateTime.Today).Date, ct));
        }

        [HttpGet]
        public async Task<IActionResult> Schedule(int eventId)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var s = await _scheduling.GetScheduleAsync(me.Value.companyId, eventId);
            if (s == null) return Json(new { exists = false });
            return Json(new
            {
                exists = true, timeZoneId = s.TimeZoneId, kind = s.RecurrenceKind, interval = s.Interval,
                byWeekdays = s.ByWeekdays, until = s.UntilLocalDate, count = s.OccurrenceCount,
                exceptions = s.ExceptionDates
            });
        }

        // Editing a recurrence is editing the event, so it asks the calendar's own policy: the owner,
        // or a manager above the owner, or a calendar administrator. An attendee deliberately may NOT —
        // being invited to a meeting is not permission to move it for everyone else.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSchedule(int eventId, string? timeZoneId, string kind, int interval,
            string? byWeekdays, DateTime? until, int? count, string? exceptions, CancellationToken ct = default)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();

            var ctx = await _businessContexts.TryGetCurrentAsync(ct);
            if (ctx == null || !await _calendarAccess.CanEventAsync(ctx, CalendarActions.Edit, eventId, ct))
                return Json(new { ok = false, error = _sr["not_authorized"].Value });

            var (ok, err) = await _scheduling.SaveScheduleAsync(me.Value.companyId,
                new CrossBuy.Models.Context.Calendar.CalendarEventSchedule
                {
                    EventId = eventId, TimeZoneId = timeZoneId, RecurrenceKind = kind, Interval = interval,
                    ByWeekdays = byWeekdays, UntilLocalDate = until, OccurrenceCount = count, ExceptionDates = exceptions
                }, me.Value.empId, ct);

            if (ok) await BroadcastCalendarChangedAsync(me.Value.companyId);
            return Json(new { ok, error = err });
        }

        [HttpGet]
        public async Task<IActionResult> Conflicts(DateTime startUtc, DateTime endUtc, string? employeeIds,
            string? resourceIds, int? excludeEventId)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var conflicts = await _scheduling.DetectConflictsAsync(me.Value.companyId, startUtc, endUtc,
                Ids(employeeIds), Ids(resourceIds), excludeEventId);
            return Json(conflicts.Select(c => new
            {
                eventId = c.EventId, title = c.Title, startUtc = c.StartUtc, endUtc = c.EndUtc,
                subject = c.SubjectName, isResource = c.ResourceId != null
            }));
        }

        [HttpGet]
        public async Task<IActionResult> FreeSlots(DateTime windowStartUtc, DateTime windowEndUtc,
            string? employeeIds, string? resourceIds, int minimumMinutes = 30)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var slots = await _scheduling.FindFreeSlotsAsync(me.Value.companyId, windowStartUtc, windowEndUtc,
                Ids(employeeIds), Ids(resourceIds), minimumMinutes);
            return Json(slots.Select(s => new { startUtc = s.StartUtc, endUtc = s.EndUtc }));
        }

        private static List<int> Ids(string? csv) => string.IsNullOrWhiteSpace(csv)
            ? new List<int>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Select(x => int.TryParse(x, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
    }
}
