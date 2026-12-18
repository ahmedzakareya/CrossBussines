using CrossBuy.BL;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Comm;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

/// SYSTEM-GAPS-MASTER §17 PHASE 0 (employee workspace), items 0.2-0.4: who may read the announcement list, the
/// company's clock for the window, and the fan-out out of the publishing request.
public class Announcements17Tests
{
    private const int A = DefectClosureFixture.CompanyA, B = DefectClosureFixture.CompanyB;
    private static readonly DateTime Now = new(2027, 3, 10, 9, 0, 0, DateTimeKind.Unspecified);

    /// Writes the bell row the way NotificationService does (type + ref id), so "already reached" is real.
    private sealed class RowNotifier : INotificationService
    {
        private readonly CrossDbContext _db; public int Calls;
        public RowNotifier(CrossDbContext db) => _db = db;
        public async Task NotifyAsync(int recipientEmployeeId, string? titleAr, string? titleEn, string? bodyAr, string? bodyEn,
            string type, int? refId = null, string? url = null, int? companyId = null, int? actorEmployeeId = null,
            string? priority = null, string? category = null, string? dedupKey = null, DateTime? expiresAt = null,
            string? icon = null, string? entityType = null, int? entityId = null)
        {
            Calls++;
            _db.Notifications.Add(new Notification
            {
                RecipientEmployeeID = recipientEmployeeId, TitleAr = titleAr, TitleEn = titleEn, Type = type, RefId = refId,
                CompanyID = companyId, Priority = priority, DedupKey = dedupKey, CreatedAt = DateTime.UtcNow,
            });
            await _db.SaveChangesAsync();
        }
        public Task<int> NotifyRoleAsync(int companyId, string scope, string[] roles, string? titleAr, string? titleEn,
            string? bodyAr, string? bodyEn, string type, int? refId = null, int? exceptEmployeeId = null) => Task.FromResult(0);
    }

    private static async Task SeedPeopleAsync(CrossDbContext db)
    {
        void P(int id, int company, int? branch, bool active = true) => db.Employee.Add(new Employee
        {
            ID = id, EmpCompanyID = company, BranchID = branch, IsActive = active,
            FirstName = $"Emp{id}", LastName = "T", FullName = $"Emp {id}",
            Address = "-", PhoneNumber = "-", Email = $"e{id}@t.local",
            ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
        });
        P(201, A, 1); P(202, A, 1); P(203, A, 2); P(204, A, 1, active: false); P(205, B, 1);
        await db.SaveChangesAsync();
    }

    private static Announcement Item(int id, string scope = "Company", int? branch = null, bool active = true,
        DateTime? starts = null, DateTime? expires = null, DateTime? created = null) => new()
    {
        Id = id, CompanyID = A, Title = "T" + id, Body = "B", Priority = "Normal", Scope = scope, BranchID = branch,
        IsActive = active, StartsAt = starts, ExpiresAt = expires, CreatedAt = created ?? Now.AddHours(-1), CreatedBy = 201,
    };

    // ---- 0.4: the fan-out is the worker's, once per person ----------------------------------------------

    [Fact]
    public async Task Publishing_rings_no_bell_and_refuses_a_free_text_priority()
    {
        using var f = new DefectClosureFixture();
        await SeedPeopleAsync(f.Db);
        var bell = new RowNotifier(f.Db);
        var svc = new AnnouncementService(f.Db, bell);

        var id = await svc.CreateAsync(A, 201, "Hello", "Body", "High", "Company", null, null, null);
        Assert.True(id > 0);
        Assert.Equal(0, bell.Calls);
        await Assert.ThrowsAsync<ArgumentException>(() => svc.CreateAsync(A, 201, "x", "y", "urgent!!", "Company", null, null, null));
    }

    [Fact]
    public async Task The_worker_reaches_each_active_member_of_the_audience_once()
    {
        using var f = new DefectClosureFixture();
        await SeedPeopleAsync(f.Db);
        f.Db.Announcements.AddRange(Item(1), Item(2, "Branch", 1));
        await f.Db.SaveChangesAsync();
        var bell = new RowNotifier(f.Db);
        var svc = new AnnouncementService(f.Db, bell);

        var first = await svc.DeliverDueAsync(A, Now);
        // item 1 (company): 201, 202, 203 - not the inactive 204, not company B's 205. item 2 (branch 1): 201, 202.
        Assert.Equal(5, first);
        var rows = await f.Db.Notifications.AsNoTracking().Where(n => n.Type == NotificationTypes.Announcement)
            .Select(n => new { n.RefId, n.RecipientEmployeeID }).ToListAsync();
        Assert.Equal(new[] { 201, 202, 203 }, rows.Where(r => r.RefId == 1).Select(r => r.RecipientEmployeeID).OrderBy(x => x));
        Assert.Equal(new[] { 201, 202 }, rows.Where(r => r.RefId == 2).Select(r => r.RecipientEmployeeID).OrderBy(x => x));

        Assert.Equal(0, await svc.DeliverDueAsync(A, Now.AddMinutes(1)));   // a second pass sends nothing again

        var list = await svc.ListAsync(A);
        Assert.Equal(3, list.Single(a => a.Id == 1).Delivered);
        Assert.Equal(2, list.Single(a => a.Id == 2).Delivered);
    }

    [Fact]
    public async Task A_scheduled_item_is_delivered_when_it_starts_not_when_it_is_written()
    {
        using var f = new DefectClosureFixture();
        await SeedPeopleAsync(f.Db);
        f.Db.Announcements.Add(Item(3, starts: Now.AddHours(2)));
        await f.Db.SaveChangesAsync();
        var svc = new AnnouncementService(f.Db, new RowNotifier(f.Db));

        Assert.Equal(0, await svc.DeliverDueAsync(A, Now));
        Assert.Equal(3, await svc.DeliverDueAsync(A, Now.AddHours(2).AddMinutes(1)));
    }

    // ---- 0.2: what an employee may read --------------------------------------------------------------

    [Fact]
    public async Task An_employee_reads_only_what_is_live_for_their_own_audience()
    {
        using var f = new DefectClosureFixture();
        await SeedPeopleAsync(f.Db);
        var now = DateTime.UtcNow;
        f.Db.Announcements.AddRange(
            Item(10),                                         // company, live
            Item(11, "Branch", 1),                            // my branch, live
            Item(12, "Branch", 2),                            // another branch
            Item(13, active: false),                          // deactivated
            Item(14, starts: now.AddDays(2)),                 // not started
            Item(15, expires: now.AddDays(-1)));              // expired
        await f.Db.SaveChangesAsync();
        var svc = new AnnouncementService(f.Db, new RowNotifier(f.Db));

        var mine = await svc.AudienceListAsync(A, 1);
        Assert.Equal(new[] { 11, 10 }, mine.Select(a => a.Id));
        Assert.All(mine, a => Assert.False(a.CanManage));

        var managedBranch = await svc.ListAsync(A, 2);
        Assert.Equal(new[] { 12 }, managedBranch.Select(a => a.Id));
        Assert.All(managedBranch, a => Assert.True(a.CanManage));
        Assert.Equal(6, (await svc.ListAsync(A)).Count);
    }

    [Fact]
    public void The_management_list_is_reached_only_through_the_publisher_check()
    {
        var index = Security21PhaseZeroTests.Source.Body("CrossBuy/Controllers/AnnouncementsController.cs", "public async Task<IActionResult> Index()");
        Assert.Contains("var companyPublisher = await MayPublishAsync(companyId, null);", index, StringComparison.Ordinal);
        Assert.Contains("if (companyPublisher) list = await _ann.ListAsync(companyId);", index, StringComparison.Ordinal);
        Assert.Contains("list = await _ann.AudienceListAsync(companyId, branchId);", index, StringComparison.Ordinal);
        Assert.Contains("var managed = await _ann.ListAsync(companyId, branchId);", index, StringComparison.Ordinal);
        Assert.Equal(1, Security21PhaseZeroTests.Source.Count(index, "_ann.ListAsync(companyId);"));
    }

    // ---- 0.3: the company's clock ------------------------------------------------------------------------

    [Fact]
    public void A_nine_oclock_start_in_Kuwait_opens_at_six_UTC_and_a_bare_expiry_date_lasts_the_whole_day()
    {
        Assert.True(CalendarZone.TryFind("Arab Standard Time", out var kw));
        var (start, end) = AnnouncementService.ToUtcWindow(
            new DateTime(2027, 3, 10, 9, 0, 0), new DateTime(2027, 3, 12), kw!);
        Assert.Equal(new DateTime(2027, 3, 10, 6, 0, 0), start);
        Assert.Equal(new DateTime(2027, 3, 12, 20, 59, 59), end);

        var (_, timedEnd) = AnnouncementService.ToUtcWindow(null, new DateTime(2027, 3, 12, 17, 30, 0), kw!);
        Assert.Equal(new DateTime(2027, 3, 12, 14, 30, 0), timedEnd);
    }

    [Fact]
    public void The_publishing_door_converts_through_the_company_zone_and_answers_under_each_field()
    {
        var create = Security21PhaseZeroTests.Source.Body("CrossBuy/Controllers/AnnouncementsController.cs", "public async Task<IActionResult> Create(");
        Assert.Contains("CalendarZone.ForCompanyAsync(_db, _config, me.Value.companyId)", create, StringComparison.Ordinal);
        Assert.Contains("AnnouncementService.ToUtcWindow(startsAt, expiresAt, zone)", create, StringComparison.Ordinal);
        Assert.Contains("startUtc, endUtc)", create, StringComparison.Ordinal);
        Assert.Contains("return BadRequest(new { errors });", create, StringComparison.Ordinal);
        Assert.Contains("errors[\"priority\"]", create, StringComparison.Ordinal);
        Assert.Contains("errors[\"expiresAt\"]", create, StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_shows_the_window_on_the_company_clock_confirms_before_saving_and_stays_on_the_brand_palette()
    {
        var page = Security21PhaseZeroTests.Source.Read("CrossBuy/Views/Announcements/Index.cshtml");
        Assert.DoesNotContain("ToLocalTime()", page, StringComparison.Ordinal);
        Assert.Contains("TimeZoneInfo.ConvertTimeFromUtc(", page, StringComparison.Ordinal);
        Assert.Contains("window.cbConfirm('@Localizer[\"Publish this announcement to its audience?\"]'", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Swal.fire(", page, StringComparison.Ordinal);
        foreach (var field in new[] { "title", "body", "priority", "expiresAt" })
            Assert.Contains($"data-err=\"{field}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("badge-light-success", page, StringComparison.Ordinal);
        Assert.DoesNotContain("#b54708", page, StringComparison.Ordinal);
        Assert.Contains("@if (mayPublish)", page, StringComparison.Ordinal);

        var banner = Security21PhaseZeroTests.Source.Read("CrossBuy/Views/Shared/_AnnouncementsBanner.cshtml");
        Assert.DoesNotContain("alert-warning", banner, StringComparison.Ordinal);
    }

    [Fact]
    public void The_communication_worker_runs_the_delivery_and_the_publishing_request_does_not()
    {
        var worker = Security21PhaseZeroTests.Source.Read("CrossBuy/BL/Communication/CommWorkerHostedService.cs");
        Assert.Contains("announcements.DeliverDueAsync(companyId, now, ct)", worker, StringComparison.Ordinal);
        // ahead of the chat step, whose missing-slice catch returns from the company pass
        Assert.True(worker.IndexOf("DeliverDueAsync", StringComparison.Ordinal) < worker.IndexOf("plus.SendDueAsync", StringComparison.Ordinal));

        var create = Security21PhaseZeroTests.Source.Body("CrossBuy/BL/AnnouncementService.cs", "public async Task<int> CreateAsync(");
        Assert.DoesNotContain("NotifyAsync", create, StringComparison.Ordinal);
        Assert.DoesNotContain("catch { }", create, StringComparison.Ordinal);
    }
}
