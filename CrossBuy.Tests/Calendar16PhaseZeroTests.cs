using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.BL.TasksCalendar;
using Xunit;

namespace CrossBuy.Tests;

// §16 CALENDAR, PHASE 0 item 0.1: the people timeline, the resource view, the conflict check and the recurrence
// read expanded every company event and showed its title and place to anyone. A slot the reader may not read is
// now shown as taken ("Busy"), with no title, no place, no link and (for conflicts) no id.
public class Calendar16PhaseZeroTests
{
    private static CalendarOccurrence Occ(int id, string title, string? place = "Room 3", int owner = 7) => new()
    {
        EventId = id, Title = title, StartUtc = new DateTime(2026, 12, 17, 7, 0, 0, DateTimeKind.Utc),
        EndUtc = new DateTime(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc), AllDay = false,
        LocalDate = new DateOnly(2026, 12, 17), IsRepeat = id % 2 == 0, OwnerEmpId = owner, Location = place,
    };

    private static void InCulture(string c, Action a)
    {
        var old = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = new CultureInfo(c); a(); } finally { CultureInfo.CurrentUICulture = old; }
    }

    [Fact]
    public void A_slot_the_reader_may_not_read_keeps_its_time_and_loses_title_place_and_link()
    {
        InCulture("en", () =>
        {
            var o = Occ(5, "Doctor — private");
            var m = CalendarPrivacy.Mask(new[] { o }, new HashSet<int>()).Single();
            Assert.True(m.Masked);
            Assert.Equal("Busy", m.Title);
            Assert.Null(m.Location);
            Assert.Equal(o.StartUtc, m.StartUtc); Assert.Equal(o.EndUtc, m.EndUtc);
            Assert.Equal(o.OwnerEmpId, m.OwnerEmpId); Assert.Equal(o.IsRepeat, m.IsRepeat);
        });
    }

    [Fact]
    public void A_readable_slot_is_left_exactly_as_it_was()
    {
        var o = Occ(5, "Board meeting");
        var m = CalendarPrivacy.Mask(new[] { o }, new HashSet<int> { 5 }).Single();
        Assert.Same(o, m);
        Assert.False(m.Masked);
    }

    [Fact]
    public void Busy_is_said_in_the_readers_language()
    {
        InCulture("ar", () => Assert.Equal("مشغول", CalendarPrivacy.BusyTitle()));
        InCulture("fr", () => Assert.Equal("Occupé", CalendarPrivacy.BusyTitle()));
        InCulture("en", () => Assert.Equal("Busy", CalendarPrivacy.BusyTitle()));
    }

    [Fact]
    public void The_timeline_masks_every_list_it_carries()
    {
        var hidden = Occ(1, "Hidden title", "Clinic"); var shown = Occ(2, "Team stand-up");
        var page = new CalendarTimelinePage
        {
            Day = new DateTime(2026, 12, 17), OccurrenceCount = 3, CompanyName = "C",
            Occurrences = new[] { hidden, shown }, Unassigned = new[] { Occ(1, "Hidden title") },
            People = new[] { new CalendarTimelineRow { EmployeeId = 7, EmployeeName = "Sara", Occurrences = new[] { hidden, shown } } },
        };
        Assert.Equal(new[] { 1, 2 }, CalendarPrivacy.EventIds(page).OrderBy(x => x));

        var m = CalendarPrivacy.Mask(page, new HashSet<int> { 2 });
        var all = m.Occurrences.Concat(m.Unassigned).Concat(m.People.SelectMany(r => r.Occurrences)).ToList();
        Assert.DoesNotContain(all, o => o.Title == "Hidden title" || o.Location == "Clinic");
        Assert.Equal(3, all.Count(o => o.Masked));
        Assert.Contains(all, o => o.Title == "Team stand-up" && !o.Masked);
        Assert.Equal(3, m.OccurrenceCount); Assert.Equal("Sara", m.People[0].EmployeeName);
    }

    [Fact]
    public void The_resource_view_masks_its_bookings()
    {
        var page = new CalendarResourcePage
        {
            Day = new DateTime(2026, 12, 17),
            Resources = new[] { new CalendarResourceRow { ResourceId = 3, Name = "Room 3", Kind = "Room", Capacity = 8, Occurrences = new[] { Occ(9, "Salary talk"), Occ(10, "Training") } } },
        };
        var m = CalendarPrivacy.Mask(page, new HashSet<int> { 10 });
        Assert.DoesNotContain(m.Resources[0].Occurrences, o => o.Title == "Salary talk");
        Assert.Single(m.Resources[0].Occurrences, o => o.Masked);
        Assert.Equal(new[] { 9, 10 }, CalendarPrivacy.EventIds(page).OrderBy(x => x));
    }

    [Fact]
    public void A_conflict_with_an_unreadable_event_says_busy_and_hides_its_id()
    {
        var c = new CalendarConflict { EventId = 44, Title = "Private", StartUtc = DateTime.UtcNow, EndUtc = null, EmployeeId = 7, ResourceId = null, SubjectName = "Sara" };
        var m = CalendarPrivacy.Mask(new[] { c }, new HashSet<int>()).Single();
        Assert.Equal(0, m.EventId);
        Assert.NotEqual("Private", m.Title);
        Assert.Equal("Sara", m.SubjectName); // WHO is busy is the point of the check
        Assert.Same(c, CalendarPrivacy.Mask(new[] { c }, new HashSet<int> { 44 }).Single());
    }

    // ---- every door that shows another person's event asks the calendar policy first ----
    private static string Method(string src, string name)
    {
        var i = src.IndexOf("public async Task<IActionResult> " + name + "(", StringComparison.Ordinal);
        Assert.True(i >= 0, name + " not found");
        var next = src.IndexOf("public async Task<IActionResult> ", i + 10, StringComparison.Ordinal);
        return src[i..(next < 0 ? src.Length : next)];
    }

    [Theory]
    [InlineData("Timeline")]
    [InlineData("ResourceView")]
    [InlineData("Conflicts")]
    [InlineData("Schedule")]
    public void Every_calendar_door_that_shows_others_events_asks_the_policy(string action)
    {
        var body = Method(Security21PhaseZeroTests.Source.Read("CrossBuy/Controllers/CalendarController.cs"), action);
        Assert.Contains("ReadableAsync(", body);
        if (action != "Schedule") Assert.Contains("CalendarPrivacy.Mask(", body);
        else Assert.True(body.IndexOf("ReadableAsync(", StringComparison.Ordinal) < body.IndexOf("GetScheduleAsync(", StringComparison.Ordinal),
            "Schedule must refuse before it reads the recurrence");
    }

    [Fact]
    public void The_readable_set_comes_from_the_calendar_read_policy()
    {
        var src = Security21PhaseZeroTests.Source.Read("CrossBuy/Controllers/CalendarController.cs");
        var i = src.IndexOf("private async Task<HashSet<int>> ReadableAsync(", StringComparison.Ordinal);
        Assert.True(i >= 0);
        var body = src[i..src.IndexOf("private static List<int> Ids(", i, StringComparison.Ordinal)];
        Assert.Contains("_calendarAccess.CanEventAsync(ctx, CalendarActions.Read, id, ct)", body);
    }

    [Theory]
    [InlineData("CrossBuy/Views/Calendar/Timeline.cshtml")]
    [InlineData("CrossBuy/Views/Calendar/ResourceView.cshtml")]
    public void A_masked_slot_has_no_link(string view)
    {
        var src = Security21PhaseZeroTests.Source.Read(view);
        Assert.Matches(new Regex(@"eventHref\s*=\s*o\s*=>\s*o\.Masked\s*\?\s*null"), src);
        Assert.DoesNotContain("eventHref(hits[0].EventId)", src);
    }
}
