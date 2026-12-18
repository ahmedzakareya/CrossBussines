using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
    // Communication Hub P5 — company/branch announcements.
    [SessionValidation]
    public class AnnouncementsController : Controller
    {
        private readonly IAnnouncementService _ann;
        private readonly IEmployeeService _employees;
        private readonly CrossDbContext _db;
        private readonly ICommunicationAccessService _access;
        private readonly IBusinessContextAccessor _contexts;
        private readonly IConfiguration? _config;
        public AnnouncementsController(IAnnouncementService ann, IEmployeeService employees, CrossDbContext db,
            ICommunicationAccessService access, IBusinessContextAccessor contexts, IConfiguration? config = null)
        { _ann = ann; _employees = employees; _db = db; _access = access; _contexts = contexts; _config = config; }

        private async Task<bool> MayPublishAsync(int companyId, int? branchId)
        {
            var context = await _contexts.TryGetCurrentAsync();
            if (context?.EmployeeId is not > 0 || context.CompanyId != companyId) return false;
            return await _access.CanAsync(context, CommunicationActions.AnnouncementSend,
                new PermissionTarget { BranchId = branchId });
        }

        private async Task<(int empId, int companyId, int? branchId)?> MeAsync()
        {
            var uid = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(uid)) return null;
            var emp = await _employees.GetEmployeeByUserIdAsync(uid);
            if (emp == null) return null;
            var e = await _db.Employee.AsNoTracking().Where(x => x.ID == emp.ID).Select(x => new { x.EmpCompanyID, x.BranchID }).FirstOrDefaultAsync();
            return (emp.ID, e?.EmpCompanyID ?? 0, e?.BranchID);
        }

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var me = await MeAsync(); if (me == null) return RedirectToAction("Login", "Account");
            var (_, companyId, branchId) = me.Value;

            // §17 0.2: the management list belongs to publishers. A company publisher manages every item; a
            // branch publisher manages that branch's items; everyone sees what is live for their own audience,
            // never another branch's item, a deactivated one or one that has not started.
            var companyPublisher = await MayPublishAsync(companyId, null);
            var branchPublisher = !companyPublisher && branchId is > 0 && await MayPublishAsync(companyId, branchId);

            List<AnnouncementDto> list;
            if (companyPublisher) list = await _ann.ListAsync(companyId);
            else
            {
                list = await _ann.AudienceListAsync(companyId, branchId);
                if (branchPublisher)
                {
                    var managed = await _ann.ListAsync(companyId, branchId);
                    var ids = managed.Select(m => m.Id).ToHashSet();
                    list = managed.Concat(list.Where(a => !ids.Contains(a.Id))).OrderByDescending(a => a.Id).ToList();
                }
            }

            var branches = _db.Branches.AsNoTracking().Where(b => b.CompanyID == companyId);
            if (!companyPublisher) branches = branches.Where(b => b.ID == branchId);
            // Dictionary (public type) — NOT an anonymous type, which a runtime-compiled Razor view can't bind via dynamic.
            ViewBag.Branches = await branches.ToDictionaryAsync(b => b.ID, b => b.Name);
            ViewBag.MayPublish = companyPublisher || branchPublisher;
            ViewBag.CompanyPublisher = companyPublisher;
            ViewBag.ZoneId = (await CalendarZone.ForCompanyAsync(_db, _config, companyId)).Id;
            return View(list);
        }

        // SEC-02 — a company-wide publication that changed state with no CSRF protection. The caller
        // (Views/Announcements/Index.cshtml) now sends the token with its FormData.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(string title, string body, string priority, string scope, int? branchId, DateTime? startsAt, DateTime? expiresAt)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var normalizedScope = scope?.Trim();
            if (!string.Equals(normalizedScope, "Company", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(normalizedScope, "Branch", StringComparison.OrdinalIgnoreCase)) return BadRequest();
            normalizedScope = string.Equals(normalizedScope, "Branch", StringComparison.OrdinalIgnoreCase) ? "Branch" : "Company";

            if (normalizedScope == "Branch")
            {
                if (branchId is not > 0 || !await _db.Branches.AsNoTracking()
                        .AnyAsync(b => b.ID == branchId.Value && b.CompanyID == me.Value.companyId)) return BadRequest();
            }
            else branchId = null;

            if (!await MayPublishAsync(me.Value.companyId, branchId)) return Forbid();

            // §17 0.3: the form sends the company's wall clock (a date, or a date and time). It is stored as the
            // UTC instant of that wall clock in the company zone, so a 09:00 item opens at 09:00 there, not three
            // hours late. A bare expiry date means the whole of that day.
            var zone = await CalendarZone.ForCompanyAsync(_db, _config, me.Value.companyId);
            var (startUtc, endUtc) = AnnouncementService.ToUtcWindow(startsAt, expiresAt, zone);

            // §17 0.4: every rule answers under its own field (the page shows it in red there).
            var errors = new Dictionary<string, string>();
            string T(string ar, string en) => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? ar : en;
            if (string.IsNullOrWhiteSpace(title)) errors["title"] = T("العنوان مطلوب", "A title is required");
            if (string.IsNullOrWhiteSpace(body)) errors["body"] = T("نص الإعلان مطلوب", "A message is required");
            if (!AnnouncementService.IsPriority(priority)) errors["priority"] = T("اختر أولوية من القائمة", "Choose a priority from the list");
            if (startUtc.HasValue && endUtc.HasValue && endUtc < startUtc) errors["expiresAt"] = T("تاريخ الانتهاء قبل تاريخ البدء", "The expiry is before the start");
            if (errors.Count > 0) return BadRequest(new { errors });

            var id = await _ann.CreateAsync(me.Value.companyId, me.Value.empId, title, body, priority,
                normalizedScope, branchId, startUtc, endUtc);
            return Json(new { id });
        }

        [HttpGet]
        public async Task<IActionResult> Active()
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            return Json(await _ann.ActiveForAsync(me.Value.companyId, me.Value.branchId, me.Value.empId));
        }

        // SEC-02 — token now sent by _AnnouncementsBanner, which renders its own.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Dismiss(int id)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            await _ann.DismissAsync(me.Value.empId, id);
            return Json(new { ok = true });
        }

        // SEC-02 — activate/deactivate is a state change; token now sent by the admin view.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Toggle(int id, bool active)
        {
            var me = await MeAsync(); if (me == null) return Unauthorized();
            var target = await _db.Announcements.AsNoTracking()
                .Where(a => a.Id == id && a.CompanyID == me.Value.companyId)
                .Select(a => new { a.Scope, a.BranchID }).FirstOrDefaultAsync();
            if (target == null) return NotFound();
            var branchId = string.Equals(target.Scope, "Branch", StringComparison.OrdinalIgnoreCase)
                ? target.BranchID : null;
            if (string.Equals(target.Scope, "Branch", StringComparison.OrdinalIgnoreCase) && branchId is not > 0)
                return Forbid();
            if (!await MayPublishAsync(me.Value.companyId, branchId)) return Forbid();
            await _ann.SetActiveAsync(me.Value.companyId, id, active);
            return Json(new { ok = true });
        }
    }
}
