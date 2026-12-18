using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context.Calendar;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests;

// SYSTEM-GAPS-MASTER §16 0.2 — ONE time convention for the calendar.
//   · a timed event is stored in UTC, an all-day event as its local date;
//   · conversion happens only at the edges, in the COMPANY's zone (deployment setting, then the company's own
//     zone, then the product default), never in the server's (the live host runs UTC+1, the company UTC+3);
//   · every time range printed on an Arabic page is isolated left-to-right, so it reads start – end.
// Rows written before this change keep what they hold: all data is test data and is not corrected backwards.
public class Calendar16ZoneTests
{
    private const int A = DefectClosureFixture.CompanyA;
    private static readonly DateTime Day = new(2027, 3, 10);   // a Wednesday; Kuwait has no DST

    private static async Task CompanyZone(DefectClosureFixture f, string zoneId)
    {
        f.Db.TaskWorkCalendarSettings.Add(new TaskWorkCalendarSetting { CompanyId = A, TimeZoneId = zoneId, CreatedAt = DateTime.UtcNow });
        await f.Db.SaveChangesAsync();
    }

    private static IConfiguration Config(string? zone) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Calendar:DefaultTimeZoneId"] = zone }).Build();

    // ---- the zone, in order ------------------------------------------------------------------------------

    [Fact]
    public async Task The_deployment_setting_wins_then_the_company_zone_then_the_product_default()
    {
        using var f = new DefectClosureFixture();
        Assert.Equal(CalendarZone.ProductDefault, (await CalendarZone.ForCompanyAsync(f.Db, Config(null), A)).Id);

        await CompanyZone(f, "Egypt Standard Time");
        Assert.Equal("Egypt Standard Time", (await CalendarZone.ForCompanyAsync(f.Db, Config(null), A)).Id);
        Assert.Equal("Jordan Standard Time", (await CalendarZone.ForCompanyAsync(f.Db, Config("Jordan Standard Time"), A)).Id);
    }

    [Fact]
    public async Task With_nothing_configured_it_is_never_the_server_clock()
    {
        using var f = new DefectClosureFixture();
        var zone = await CalendarZone.ForCompanyAsync(f.Db, null, A);
        Assert.Equal(CalendarZone.ProductDefault, zone.Id);
        Assert.Equal(TimeSpan.FromHours(3), zone.BaseUtcOffset);
    }

    // ---- the save --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_meeting_typed_as_nine_in_Kuwait_is_stored_as_six_UTC_and_fed_back_with_a_Z()
    {
        using var f = new DefectClosureFixture();
        await f.SeedEmployeeAsync(10, A);
        await CompanyZone(f, "Arab Standard Time");

        int id = await f.Calendar.SaveAsync(A, 10, new CalEventInput
        {
            Title = "Review", StartAt = Day.AddHours(9), EndAt = Day.AddHours(10), Scope = "Company",
        });

        var row = await f.Db.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == id);
        Assert.Equal(Day.AddHours(6), row.StartAt);
        Assert.Equal(Day.AddHours(7), row.EndAt);

        var feed = (await f.Calendar.ListAsync(A, 10, null, null)).Single(e => e.id == id);
        Assert.Equal("2027-03-10T06:00:00Z", feed.start);
        Assert.Equal("2027-03-10T07:00:00Z", feed.end);
    }

    [Fact]
    public async Task An_all_day_event_keeps_its_date_and_is_fed_without_a_zone()
    {
        using var f = new DefectClosureFixture();
        await f.SeedEmployeeAsync(10, A);
        await CompanyZone(f, "Arab Standard Time");

        int id = await f.Calendar.SaveAsync(A, 10, new CalEventInput
        {
            Title = "Holiday", AllDay = true, StartAt = Day, EndAt = Day, Scope = "Company",
        });

        var row = await f.Db.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == id);
        Assert.Equal(Day, row.StartAt);
        Assert.Equal("2027-03-10T00:00:00", (await f.Calendar.ListAsync(A, 10, null, null)).Single(e => e.id == id).start);
    }

    [Fact]
    public async Task A_weekly_meeting_at_nine_in_Kuwait_repeats_at_nine_in_Kuwait()
    {
        using var f = new DefectClosureFixture(defaultZone: null);
        await f.SeedEmployeeAsync(10, A);
        await CompanyZone(f, "Arab Standard Time");

        int id = await f.Calendar.SaveAsync(A, 10, new CalEventInput
        {
            Title = "Weekly", StartAt = Day.AddHours(9), EndAt = Day.AddHours(10), Scope = "Company",
        });
        f.Db.CalendarEventSchedules.Add(new CalendarEventSchedule
        {
            CompanyId = A, EventId = id, TimeZoneId = null, RecurrenceKind = RecurrenceKinds.Weekly,
            Interval = 1, OccurrenceCount = 3, CreatedAt = DateTime.UtcNow,
        });
        await f.Db.SaveChangesAsync();

        var occ = await f.Scheduling.ExpandWindowAsync(A, Day.AddDays(-1), Day.AddDays(30));
        Assert.Equal(new[] { Day.AddHours(6), Day.AddDays(7).AddHours(6), Day.AddDays(14).AddHours(6) },
            occ.Where(o => o.EventId == id).Select(o => o.StartUtc).ToArray());
        Assert.All(occ.Where(o => o.EventId == id), o => Assert.Equal(DayOfWeek.Wednesday, o.LocalDate.DayOfWeek));
    }

    [Fact]
    public async Task An_untouched_resave_is_still_no_change()
    {
        using var f = new DefectClosureFixture();
        await f.SeedEmployeeAsync(10, A);
        await CompanyZone(f, "Arab Standard Time");
        var input = new CalEventInput { Title = "Steady", StartAt = Day.AddHours(9), EndAt = Day.AddHours(10), Scope = "Company" };
        int id = await f.Calendar.SaveAsync(A, 10, input);
        input.Id = id;
        await f.Calendar.SaveAsync(A, 10, input);

        using var fresh = f.NewContext();
        var types = await fresh.BusinessEvents.AsNoTracking()
            .Where(e => e.EntityId == id && e.EntityType == "CalendarEvent").Select(e => e.EventType).ToListAsync();
        Assert.Equal(new[] { "CalendarEvent.Created" }, types);
    }

    // ---- the day grids -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_timeline_day_is_the_company_day_and_the_page_carries_its_zone()
    {
        using var f = new DefectClosureFixture(defaultZone: null);
        await f.SeedEmployeeAsync(10, A);
        await CompanyZone(f, "Arab Standard Time");

        // 22:30 UTC on the 9th is 01:30 on the 10th in Kuwait: it belongs on the 10th's grid, not the 9th's.
        int id = await f.Calendar.SaveAsync(A, 10, new CalEventInput
        {
            Title = "Early", StartAt = Day.AddHours(1.5), EndAt = Day.AddHours(2.5), Scope = "Company", Attendees = new() { 10 },
        });
        Assert.Equal(Day.AddHours(-1.5), (await f.Db.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == id)).StartAt);

        var today = await f.Scheduling.BuildTimelinePageAsync(A, Day);
        var yesterday = await f.Scheduling.BuildTimelinePageAsync(A, Day.AddDays(-1));
        Assert.Equal("Arab Standard Time", today.ZoneId);
        Assert.Contains(today.People.SelectMany(p => p.Occurrences), o => o.EventId == id);
        Assert.DoesNotContain(yesterday.People.SelectMany(p => p.Occurrences), o => o.EventId == id);
        Assert.Equal(DateOnly.FromDateTime(Day), today.People.SelectMany(p => p.Occurrences).Single(o => o.EventId == id).LocalDate);

        Assert.Equal("Arab Standard Time", (await f.Scheduling.BuildResourcePageAsync(A, Day)).ZoneId);
    }

    [Fact]
    public void Masking_a_page_keeps_its_zone()
    {
        var t = new CalendarTimelinePage { Day = Day, ZoneId = "Egypt Standard Time", People = new List<CalendarTimelineRow>(), OccurrenceCount = 0 };
        var r = new CalendarResourcePage { Day = Day, ZoneId = "Egypt Standard Time", Resources = new List<CalendarResourceRow>() };
        Assert.Equal("Egypt Standard Time", CalendarPrivacy.Mask(t, new HashSet<int>()).ZoneId);
        Assert.Equal("Egypt Standard Time", CalendarPrivacy.Mask(r, new HashSet<int>()).ZoneId);
    }

    // ---- the server clock cannot come back -----------------------------------------------------------------

    private static string Code(string rel)
    {
        var s = Security21PhaseZeroTests.Source.Read(rel);
        s = Regex.Replace(s, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        s = Regex.Replace(s, @"@\*.*?\*@", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(s, @"//[^\n]*", string.Empty);
    }

    /// Every file on a calendar write or read path. A server-clock read in any of them would put the host's
    /// UTC+1 back into a calendar that works in the company's zone.
    [Theory]
    [InlineData("CrossBuy/BL/CalendarService.cs")]
    [InlineData("CrossBuy/BL/CalendarInvitations.cs")]
    [InlineData("CrossBuy/BL/MailInviteResponse.cs")]
    [InlineData("CrossBuy/BL/TasksCalendar/CalendarZone.cs")]
    [InlineData("CrossBuy/BL/TasksCalendar/CalendarSchedulingService.cs")]
    [InlineData("CrossBuy/BL/Platform/Ai/Pages/CalendarMeetingAct.cs")]
    [InlineData("CrossBuy/Controllers/CalendarController.cs")]
    [InlineData("CrossBuy/Views/Calendar/Timeline.cshtml")]
    [InlineData("CrossBuy/Views/Calendar/ResourceView.cshtml")]
    public void No_calendar_path_reads_the_server_clock(string rel)
    {
        var code = Code(rel);
        foreach (var form in new[] { "DateTime.Now", "DateTime.Today", "TimeZoneInfo.Local", ".ToLocalTime()" })
            Assert.False(code.Contains(form, StringComparison.Ordinal), $"{rel} uses {form}: the calendar converts only with the company zone (§16 0.2).");
    }

    [Fact]
    public void The_meeting_made_from_a_conversation_goes_in_as_UTC()
    {
        var src = Code("CrossBuy/Controllers/ChatController.Plus.cs");
        int at = src.IndexOf("public async Task<IActionResult> ScheduleMeeting(", StringComparison.Ordinal);
        Assert.True(at > 0);
        var body = src.Substring(at, src.IndexOf("return Json(new { ok = id > 0, id });", at, StringComparison.Ordinal) - at);
        Assert.DoesNotContain(".ToLocalTime()", body, StringComparison.Ordinal);
        Assert.Contains("StartAt = startUtc", body, StringComparison.Ordinal);
        Assert.Contains("CalendarZone.ForCompanyAsync", body, StringComparison.Ordinal);
    }

    // ---- the page says whose clock it shows ---------------------------------------------------------------

    [Fact]
    public void The_timeline_says_its_hours_are_the_companys_not_the_servers()
    {
        var page = Security21PhaseZeroTests.Source.Read("CrossBuy/Views/Calendar/Timeline.cshtml");
        Assert.DoesNotContain("server's local time", page, StringComparison.Ordinal);
        Assert.DoesNotContain("المحلي للخادم", page, StringComparison.Ordinal);
        Assert.Contains("company's time zone", page, StringComparison.Ordinal);
        Assert.Contains("(@zone.Id)", page, StringComparison.Ordinal);
        // the legend uses the grid's own Latin digits, never Arabic-Indic ones
        Assert.DoesNotContain("٠٧–١٩", page, StringComparison.Ordinal);
        Assert.Contains("الساعات \u200e07–19\u200e بتوقيت الشركة", page, StringComparison.Ordinal);
    }

    // ---- ranges read start – end in Arabic ---------------------------------------------------------------

    [Theory]
    [InlineData("CrossBuy/Views/Calendar/Timeline.cshtml", @"\u2066{st:HH:mm} – {en:HH:mm}\u2069")]
    [InlineData("CrossBuy/Views/Shared/_CalendarReminders.cshtml", @"'\u2066' + fmt(ev.start)")]
    [InlineData("CrossBuy/Views/Workspace/Agenda.cshtml", @"<bdi dir=""ltr"">@item.LocalAt.ToString(""HH:mm"")")]
    [InlineData("CrossBuy/BL/CalendarInvitations.cs", @"""\u2066"" + localStart.ToString(""yyyy-MM-dd HH:mm"")")]
    [InlineData("CrossBuy/BL/Platform/Ai/Pages/CalendarMeetingAct.cs", @"var whenText = ""\u2066"" +")]
    public void Every_printed_range_is_isolated_left_to_right(string rel, string marker)
        => Assert.Contains(marker, Security21PhaseZeroTests.Source.Read(rel), StringComparison.Ordinal);
}
