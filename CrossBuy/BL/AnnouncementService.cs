using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Comm;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
    public class AnnouncementDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public string Priority { get; set; } = "Normal";
        public string Scope { get; set; } = "Company";
        public int? BranchID { get; set; }
        public DateTime? StartsAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public bool IsActive { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? AuthorName { get; set; }
        // §17 0.2/0.4: whether the reader may activate/deactivate this row, and how many people it reached.
        public bool CanManage { get; set; }
        public int Delivered { get; set; }
    }

    public interface IAnnouncementService
    {
        Task<int> CreateAsync(int companyId, int createdBy, string title, string body, string priority, string scope, int? branchId, DateTime? startsAt, DateTime? expiresAt);
        Task<List<AnnouncementDto>> ActiveForAsync(int companyId, int? branchId, int empId);
        // §17 0.2: the management list. onlyBranchId set = a branch publisher, who manages that branch's items only.
        Task<List<AnnouncementDto>> ListAsync(int companyId, int? onlyBranchId = null);
        // §17 0.2: what an employee may read: the items live now for their own audience, dismissed or not.
        Task<List<AnnouncementDto>> AudienceListAsync(int companyId, int? branchId);
        Task DismissAsync(int empId, int announcementId);
        Task SetActiveAsync(int companyId, int announcementId, bool active);
        // §17 0.4: the fan-out, run by the communication worker, never inside the publishing request.
        Task<int> DeliverDueAsync(int companyId, DateTime nowUtc, CancellationToken ct = default);
    }

    public class AnnouncementService : IAnnouncementService
    {
        public static readonly string[] Priorities = { "Normal", "High", "Critical" };

        // A pass delivers at most this many notifications, so one very large audience cannot hold the worker;
        // the rest go on the next pass (a minute later). An item older than the window is not chased.
        internal const int MaxPerPass = 500;
        internal static readonly TimeSpan DeliveryWindow = TimeSpan.FromDays(14);

        private readonly CrossDbContext _db;
        private readonly INotificationService _notify;
        public AnnouncementService(CrossDbContext db, INotificationService notify) { _db = db; _notify = notify; }

        public static bool IsPriority(string? p) => p != null && Priorities.Contains(p, StringComparer.Ordinal);

        /// §17 0.3: the form's start / expiry are the company's wall clock. Each becomes the UTC instant of that
        /// wall clock in <paramref name="zone"/>. An expiry with no time of day means the end of that day.
        public static (DateTime? StartUtc, DateTime? EndUtc) ToUtcWindow(DateTime? startsAt, DateTime? expiresAt, TimeZoneInfo zone)
        {
            DateTime? start = startsAt.HasValue ? TasksCalendar.CalendarZone.ToStored(startsAt.Value, false, zone) : null;
            DateTime? end = null;
            if (expiresAt.HasValue)
            {
                var wall = expiresAt.Value.TimeOfDay == TimeSpan.Zero ? expiresAt.Value.Date.AddDays(1).AddSeconds(-1) : expiresAt.Value;
                end = TasksCalendar.CalendarZone.ToStored(wall, false, zone);
            }
            return (start, end);
        }

        public async Task<int> CreateAsync(int companyId, int createdBy, string title, string body, string priority, string scope, int? branchId, DateTime? startsAt, DateTime? expiresAt)
        {
            if (!IsPriority(priority)) throw new ArgumentException("priority must be Normal, High or Critical", nameof(priority));
            var a = new Announcement
            {
                CompanyID = companyId, CreatedBy = createdBy, CreatedAt = DateTime.UtcNow,
                Title = (title ?? "").Trim(), Body = body ?? "",
                Priority = priority,
                Scope = scope == "Branch" && branchId.HasValue ? "Branch" : "Company",
                BranchID = scope == "Branch" ? branchId : null,
                // §17 0.3: both are UTC instants; the controller converted them from the company's wall clock.
                StartsAt = startsAt, ExpiresAt = expiresAt, IsActive = true,
            };
            _db.Announcements.Add(a);
            await _db.SaveChangesAsync();
            // §17 0.4: no notification here. The communication worker delivers it within a minute, and only once
            // the item has started, so a scheduled announcement no longer rings the bell on the day it is written.
            return a.Id;
        }

        private static IQueryable<Announcement> ActiveQuery(IQueryable<Announcement> q, DateTime now)
            => q.Where(a => a.IsActive && (a.StartsAt == null || a.StartsAt <= now) && (a.ExpiresAt == null || a.ExpiresAt >= now));

        private static IQueryable<Announcement> ForAudience(IQueryable<Announcement> q, int? branchId)
            => q.Where(a => a.Scope == "Company" || (a.Scope == "Branch" && a.BranchID == branchId));

        public async Task<List<AnnouncementDto>> ActiveForAsync(int companyId, int? branchId, int empId)
        {
            var now = DateTime.UtcNow;
            var q = ForAudience(ActiveQuery(_db.Announcements.AsNoTracking().Where(a => a.CompanyID == companyId), now), branchId);
            var dismissed = await _db.AnnouncementReads.AsNoTracking().Where(r => r.EmployeeId == empId).Select(r => r.AnnouncementId).ToListAsync();
            var list = await q.Where(a => !dismissed.Contains(a.Id)).OrderByDescending(a => a.Id).Take(20).ToListAsync();
            return list.Select(Map).ToList();
        }

        public async Task<List<AnnouncementDto>> AudienceListAsync(int companyId, int? branchId)
        {
            var now = DateTime.UtcNow;
            var list = await ForAudience(ActiveQuery(_db.Announcements.AsNoTracking().Where(a => a.CompanyID == companyId), now), branchId)
                .OrderByDescending(a => a.Id).Take(200).ToListAsync();
            return await WithAuthorsAsync(list, manage: false);
        }

        public async Task<List<AnnouncementDto>> ListAsync(int companyId, int? onlyBranchId = null)
        {
            var q = _db.Announcements.AsNoTracking().Where(a => a.CompanyID == companyId);
            if (onlyBranchId.HasValue) q = q.Where(a => a.Scope == "Branch" && a.BranchID == onlyBranchId.Value);
            var list = await q.OrderByDescending(a => a.Id).Take(200).ToListAsync();
            var rows = await WithAuthorsAsync(list, manage: true);

            // §17 0.4: the delivery count is the bell rows that exist for the item: no counter to drift.
            var ids = list.Select(a => a.Id).ToList();
            var counts = await _db.Notifications.AsNoTracking()
                .Where(n => n.CompanyID == companyId && n.Type == NotificationTypes.Announcement && n.RefId != null && ids.Contains(n.RefId.Value))
                .GroupBy(n => n.RefId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
            foreach (var r in rows) r.Delivered = counts.TryGetValue(r.Id, out var n) ? n : 0;
            return rows;
        }

        private async Task<List<AnnouncementDto>> WithAuthorsAsync(List<Announcement> list, bool manage)
        {
            var authorIds = list.Where(a => a.CreatedBy.HasValue).Select(a => a.CreatedBy!.Value).Distinct().ToList();
            var names = await _db.Employee.AsNoTracking().Where(e => authorIds.Contains(e.ID))
                .Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(x => x.ID, x => x.FullName ?? x.FullNameEn ?? "-");
            return list.Select(a =>
            {
                var d = Map(a); d.CanManage = manage;
                if (a.CreatedBy.HasValue && names.TryGetValue(a.CreatedBy.Value, out var n)) d.AuthorName = n;
                return d;
            }).ToList();
        }

        public async Task<int> DeliverDueAsync(int companyId, DateTime nowUtc, CancellationToken ct = default)
        {
            var since = nowUtc - DeliveryWindow;
            var due = await ActiveQuery(_db.Announcements.AsNoTracking().Where(a => a.CompanyID == companyId), nowUtc)
                .Where(a => a.CreatedAt >= since).OrderBy(a => a.Id).Take(20).ToListAsync(ct);

            int sent = 0;
            foreach (var a in due)
            {
                if (sent >= MaxPerPass) break;
                var audience = _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive);
                if (a.Scope == "Branch" && a.BranchID.HasValue) audience = audience.Where(e => e.BranchID == a.BranchID.Value);
                var reached = _db.Notifications.AsNoTracking()
                    .Where(n => n.Type == NotificationTypes.Announcement && n.RefId == a.Id).Select(n => n.RecipientEmployeeID);
                var targets = await audience.Where(e => !reached.Contains(e.ID)).OrderBy(e => e.ID)
                    .Select(e => e.ID).Take(MaxPerPass - sent).ToListAsync(ct);

                foreach (var empId in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    await _notify.NotifyAsync(empId, a.Title, a.Title, a.Body, a.Body,
                        NotificationTypes.Announcement, a.Id, url: "/Announcements",
                        companyId: companyId, actorEmployeeId: a.CreatedBy, priority: a.Priority,
                        dedupKey: "announcement:" + a.Id);
                    sent++;
                }
            }
            return sent;
        }

        public async Task DismissAsync(int empId, int announcementId)
        {
            if (await _db.AnnouncementReads.AnyAsync(r => r.EmployeeId == empId && r.AnnouncementId == announcementId)) return;
            _db.AnnouncementReads.Add(new AnnouncementRead { EmployeeId = empId, AnnouncementId = announcementId, ReadAt = DateTime.UtcNow });
            await _db.SaveChangesAsync();
        }

        public async Task SetActiveAsync(int companyId, int announcementId, bool active)
        {
            var a = await _db.Announcements.FirstOrDefaultAsync(x => x.Id == announcementId && x.CompanyID == companyId);
            if (a == null) return;
            a.IsActive = active; a.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        private static AnnouncementDto Map(Announcement a) => new()
        {
            Id = a.Id, Title = a.Title, Body = a.Body, Priority = a.Priority, Scope = a.Scope, BranchID = a.BranchID,
            StartsAt = a.StartsAt, ExpiresAt = a.ExpiresAt, IsActive = a.IsActive, CreatedAt = a.CreatedAt,
        };
    }
}
