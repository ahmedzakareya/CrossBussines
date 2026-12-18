using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Calendar;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
    // FullCalendar event shape (+ extended props consumed by the view).
    // `title` is the DISPLAY title, already resolved for the current culture before it leaves this
    // service - the same contract TaskRowDto.Title follows, so no caller (the calendar screen, the
    // unified agenda, the workspace) has to know the rule. `titleAr`/`titleEn` are the stored values,
    // for an editor that must round-trip what is actually in the database.
    public record CalEventDto(int id, string title, string start, string? end, bool allDay,
        string className, string scope, string? description, string? location,
        string ownerName, List<string> attendees, List<int> attendeeIds, bool canEdit,
        string titleAr = "", string? titleEn = null);

    public class CalEventInput
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }      // optional English twin
        public string? Description { get; set; }
        public string? DescriptionEn { get; set; }  // optional English twin
        public string? Location { get; set; }
        public string? LocationEn { get; set; }     // optional English twin
        public bool AllDay { get; set; }
        public DateTime StartAt { get; set; }
        public DateTime? EndAt { get; set; }
        public string Scope { get; set; } = "Personal";
        public List<int> Attendees { get; set; } = new();
    }

    public interface ICalendarService
    {
        Task<List<CalEventDto>> ListAsync(int companyId, int empId, DateTime? from, DateTime? to);
        Task<CalEventDto?> GetAsync(int companyId, int empId, int id);
        Task<int> SaveAsync(int companyId, int empId, CalEventInput input);
        Task<bool> DeleteAsync(int companyId, int empId, int id);
    }

    // ==========================================================================================
    // BUSINESS EVENTS  (UAT DEFECT 6 — the publisher existed with zero call sites)
    //
    // ITaskCalendarEventPublisher has carried CalendarCreated / Updated / Rescheduled / Cancelled /
    // AttendeeAdded / AttendeeRemoved since TAB 4 Phase 3, and EntityRegistry onboarded `CalendarEvent`
    // specifically so they could be validated ("registration is what makes the already-defined Task.* /
    // CalendarEvent.* contracts publishable at all"). Nothing ever called them: a grep for the six methods
    // returned exactly one file — their own definition. So every calendar change was invisible to
    // /BusinessEventMonitor, to Platform.BusinessEventLog and to the entity timeline, while task changes
    // were fully visible. The two modules disagreed about whether calendar activity was a business fact.
    //
    // WHERE THE PUBLISH GOES, and why here rather than in the controller.
    //   TaskService publishes its own events from inside its own ScopedTx. CalendarService is the matching
    //   writer, so it publishes its own. Putting it in CalendarController would leave the seeder, and any
    //   future caller of SaveAsync, silently eventless — the exact shape of the defect being closed.
    //
    // THE TRANSACTION RULE IS THE KERNEL'S, NOT A CHOICE (ADR-001).
    //   RecordAsync must run inside the caller's ambient transaction, immediately before commit, with no
    //   swallowing catch — and it THROWS when there is no ambient transaction. SaveAsync previously called
    //   SaveChangesAsync twice with no transaction at all, so the event and the row could not have committed
    //   together. Both writes now sit in ONE ScopedTx with the events recorded before CommitAsync: the event
    //   and the fact share one fate, and a rollback leaves neither.
    //
    // WHICH EVENTS, AND ONLY THOSE THE CONTRACT DEFINES.
    //   Created · Updated (changed FIELD NAMES only) · Rescheduled (start/end moved) · Cancelled (the
    //   soft delete) · AttendeeAdded / AttendeeRemoved (the diff). Nothing is invented: there is no
    //   "resource assigned" event in the contract, so resource bookings raise none — CalendarEventResource
    //   is written by no service today, and adding an event type would be a new vocabulary, which the brief
    //   forbids and which would fail BusinessEventTypes.Validate anyway.
    //
    // IDEMPOTENT ON RETRY. Every DedupKey is derived by the publisher from (event type, company, event id,
    // occurrence) — e.g. `att+:{employeeId}` — so a retried save records ONE event per real change.
    // ==========================================================================================
    public class CalendarService : ICalendarService
    {
        private readonly CrossDbContext _db;
        private readonly CrossBuy.BL.TasksCalendar.ITaskCalendarEventPublisher? _events;
        private readonly Microsoft.Extensions.Configuration.IConfiguration? _config;
        private readonly Microsoft.Extensions.Logging.ILogger<CalendarService>? _log;

        // The publisher is OPTIONAL so a host that has not registered it (the older calendar unit tests
        // construct this service with a DbContext alone) keeps working. It is registered in Program.cs for
        // every real run, so production always publishes; a null publisher writes the row and records nothing
        // rather than throwing, and that degradation is visible in the tests that opt out of it.
        public CalendarService(CrossDbContext db,
            CrossBuy.BL.TasksCalendar.ITaskCalendarEventPublisher? events = null,
            Microsoft.Extensions.Configuration.IConfiguration? config = null,
            Microsoft.Extensions.Logging.ILogger<CalendarService>? log = null)
        { _db = db; _events = events; _config = config; _log = log; }

        // §16 0.2 — THE ONE TIME CONVENTION (see CalendarZone). A timed event is stored in UTC; an all-day event is
        // its local date. Input arrives as the wall clock a person typed, in the company's zone (a value already
        // marked Utc, from a caller that holds an instant, passes through). The feed sends UTC with a "Z", so the
        // browser draws it in its own zone; an all-day value goes out as the date it is. Audit stamps are UtcNow.
        private Task<TimeZoneInfo> ZoneAsync(int companyId)
            => CrossBuy.BL.TasksCalendar.CalendarZone.ForCompanyAsync(_db, _config, companyId, _log);

        private static DateTime Stored(DateTime input, bool allDay, TimeZoneInfo zone)
            => !allDay && input.Kind == DateTimeKind.Utc ? DateTime.SpecifyKind(input, DateTimeKind.Unspecified)
                : CrossBuy.BL.TasksCalendar.CalendarZone.ToStored(input, allDay, zone);

        // A query window is a pair of instants: a value the model binder made Local (from an offset string) is
        // converted; anything else is read as UTC.
        private static DateTime Instant(DateTime d) => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d;

        private static string Feed(DateTime stored, bool allDay) => allDay ? Iso(stored) : Iso(stored) + "Z";

        // visible to me = I own it OR it's company-wide OR I'm an attendee
        private IQueryable<CalendarEvent> Visible(int companyId, int empId)
        {
            var mine = _db.CalendarEventAttendees.AsNoTracking().Where(a => a.EmployeeId == empId).Select(a => a.EventId);
            return _db.CalendarEvents.AsNoTracking()
                .Where(e => e.CompanyID == companyId && e.DeletedAt == null
                    && (e.OwnerEmpId == empId || e.Scope == "Company" || mine.Contains(e.Id)));
        }

        public async Task<List<CalEventDto>> ListAsync(int companyId, int empId, DateTime? from, DateTime? to)
        {
            var q = Visible(companyId, empId);
            if (from.HasValue) { var f = Instant(from.Value); q = q.Where(e => (e.EndAt ?? e.StartAt) >= f); }
            if (to.HasValue) { var t = Instant(to.Value); q = q.Where(e => e.StartAt <= t); }
            var rows = await q.OrderBy(e => e.StartAt).Take(2000).ToListAsync();
            var ids = rows.Select(r => r.Id).ToList();

            // owner + attendee names in one round-trip each
            var owners = await _db.Employee.AsNoTracking()
                .Where(e => rows.Select(r => r.OwnerEmpId).Contains(e.ID))
                .Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync();
            var atts = await _db.CalendarEventAttendees.AsNoTracking().Where(a => ids.Contains(a.EventId))
                .Join(_db.Employee.AsNoTracking(), a => a.EmployeeId, e => e.ID,
                    (a, e) => new { a.EventId, a.EmployeeId, e.FullName, e.FullNameEn }).ToListAsync();

            bool isEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
            return rows.Select(r => new CalEventDto(
                r.Id, Display(r.Title, r.TitleEn, isEn), Feed(r.StartAt, r.AllDay), r.EndAt.HasValue ? Feed(r.EndAt.Value, r.AllDay) : null, r.AllDay,
                r.Scope == "Company" ? "cbev-company" : "cbev-personal", r.Scope,
                // Resolved the same way the title one line above already is - these two were the only
                // fields on the reminder popup still reading from their Arabic column alone.
                DisplayOpt(r.Description, r.DescriptionEn, isEn), DisplayOpt(r.Location, r.LocationEn, isEn),
                // The people, in the same language as the title resolved one line above.
                owners.Where(o => o.ID == r.OwnerEmpId)
                      .Select(o => EmployeeNames.Of(o.FullName, o.FullNameEn)).FirstOrDefault() ?? "",
                atts.Where(a => a.EventId == r.Id)
                    .Select(a => EmployeeNames.Of(a.FullName, a.FullNameEn)).ToList(),
                atts.Where(a => a.EventId == r.Id).Select(a => a.EmployeeId).ToList(),
                r.OwnerEmpId == empId, r.Title, r.TitleEn)).ToList();
        }

        public async Task<CalEventDto?> GetAsync(int companyId, int empId, int id)
        {
            var r = await Visible(companyId, empId).FirstOrDefaultAsync(e => e.Id == id);
            if (r == null) return null;
            var ownerName = await _db.Employee.AsNoTracking().Where(e => e.ID == r.OwnerEmpId)
                .Select(EmployeeNames.Display()).FirstOrDefaultAsync() ?? "";
            var atts = await _db.CalendarEventAttendees.AsNoTracking().Where(a => a.EventId == r.Id)
                .Join(_db.Employee.AsNoTracking(), a => a.EmployeeId, e => e.ID,
                    (a, e) => new { a.EmployeeId, e.FullName, e.FullNameEn }).ToListAsync();
            bool isEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
            return new CalEventDto(r.Id, Display(r.Title, r.TitleEn, isEn), Feed(r.StartAt, r.AllDay), r.EndAt.HasValue ? Feed(r.EndAt.Value, r.AllDay) : null, r.AllDay,
                r.Scope == "Company" ? "cbev-company" : "cbev-personal", r.Scope,
                DisplayOpt(r.Description, r.DescriptionEn, isEn), DisplayOpt(r.Location, r.LocationEn, isEn), ownerName,
                atts.Select(a => EmployeeNames.Of(a.FullName, a.FullNameEn)).ToList(),
                atts.Select(a => a.EmployeeId).ToList(), r.OwnerEmpId == empId,
                r.Title, r.TitleEn);
        }

        public async Task<int> SaveAsync(int companyId, int empId, CalEventInput input)
        {
            CalendarEvent ev;
            bool isNew;

            // Captured BEFORE mutating. A reschedule is defined by the PREVIOUS start/end, and after the
            // assignments below they are gone — the same reason TaskService captures previousAssignee first.
            DateTime? previousStart = null, previousEnd = null;
            var changed = new List<string>();

            if (input.Id > 0)
            {
                ev = await _db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == input.Id && e.CompanyID == companyId && e.DeletedAt == null)
                     ?? throw new InvalidOperationException("not found");
                if (ev.OwnerEmpId != empId) throw new UnauthorizedAccessException();  // only owner edits
                ev.updatedBy = empId; ev.UpdatedAt = DateTime.UtcNow;
                isNew = false;

                previousStart = ev.StartAt;
                previousEnd = ev.EndAt;

                // FIELD NAMES ONLY — never their values. CalendarEvent.Updated's payload carries changedFields
                // and the publisher's own comment is explicit that a value there would leak a private subject
                // or location to everyone the timeline renders for.
                string newScope = input.Scope == "Company" ? "Company" : "Personal";
                if (ev.Title != (input.Title ?? "").Trim()) changed.Add(nameof(ev.Title));
                if (ev.Description != input.Description) changed.Add(nameof(ev.Description));
                if (ev.DescriptionEn != input.DescriptionEn) changed.Add(nameof(ev.DescriptionEn));
                if (ev.Location != input.Location) changed.Add(nameof(ev.Location));
                if (ev.LocationEn != input.LocationEn) changed.Add(nameof(ev.LocationEn));
                if (ev.AllDay != input.AllDay) changed.Add(nameof(ev.AllDay));
                if (ev.Scope != newScope) changed.Add(nameof(ev.Scope));
            }
            else
            {
                ev = new CalendarEvent { CompanyID = companyId, OwnerEmpId = empId, CreatedBy = empId, CreatedAt = DateTime.UtcNow };
                _db.CalendarEvents.Add(ev);
                isNew = true;
            }
            ev.Title = (input.Title ?? "").Trim();
            ev.TitleEn = string.IsNullOrWhiteSpace(input.TitleEn) ? null : input.TitleEn.Trim();
            ev.Description = input.Description;
            ev.DescriptionEn = string.IsNullOrWhiteSpace(input.DescriptionEn) ? null : input.DescriptionEn.Trim();
            ev.Location = input.Location;
            ev.LocationEn = string.IsNullOrWhiteSpace(input.LocationEn) ? null : input.LocationEn.Trim();
            ev.AllDay = input.AllDay;
            var zone = await ZoneAsync(companyId);
            ev.StartAt = Stored(input.StartAt, input.AllDay, zone);
            ev.EndAt = input.EndAt.HasValue ? Stored(input.EndAt.Value, input.AllDay, zone) : null;
            ev.Scope = input.Scope == "Company" ? "Company" : "Personal";

            var wanted = (input.Attendees ?? new()).Distinct().Where(x => x > 0).ToList();
            var correlation = Guid.NewGuid();

            // ONE transaction for the row, its attendees and the events. Two bare SaveChangesAsync calls used
            // to sit here with nothing joining them, so a failure between them left an event with no attendees.
            await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
            {
                await _db.SaveChangesAsync();   // saved first so a new event has a real Id for the event row

                // The attendee DIFF, computed against what is stored rather than assumed: the previous code
                // deleted every row and re-inserted, which would make every save look like "everyone removed
                // and everyone re-added" to the event log even when the list never changed.
                var current = await _db.CalendarEventAttendees
                    .Where(a => a.EventId == ev.Id).ToListAsync();
                var currentIds = current.Select(a => a.EmployeeId).ToHashSet();

                var added = wanted.Where(id => !currentIds.Contains(id)).ToList();
                var removed = current.Where(a => !wanted.Contains(a.EmployeeId)).ToList();

                if (removed.Count > 0) _db.CalendarEventAttendees.RemoveRange(removed);
                foreach (var aid in added)
                    _db.CalendarEventAttendees.Add(new CalendarEventAttendee { EventId = ev.Id, EmployeeId = aid });

                if (added.Count > 0 || removed.Count > 0) await _db.SaveChangesAsync();

                if (_events != null)
                {
                    if (isNew)
                    {
                        await _events.CalendarCreatedAsync(companyId, ev.Id, ev.OwnerEmpId, ev.Title,
                            startUtc: ev.AllDay ? null : ev.StartAt,
                            endUtc: ev.AllDay ? null : ev.EndAt,
                            startLocalDate: ev.AllDay ? DateOnly.FromDateTime(ev.StartAt) : null,
                            endLocalDate: ev.AllDay && ev.EndAt.HasValue ? DateOnly.FromDateTime(ev.EndAt.Value) : null,
                            isAllDay: ev.AllDay, timeZoneId: ev.AllDay ? null : zone.Id, scope: ev.Scope,
                            attendeeCount: wanted.Count, actorId: empId, correlationId: correlation);
                    }
                    else
                    {
                        // Rescheduled and Updated are SEPARATE facts and both are recorded when both happened:
                        // "it moved" is what an attendee acts on, "the location changed" is not, and collapsing
                        // them would make a consumer parse a field list to find a move.
                        bool moved = previousStart != ev.StartAt || previousEnd != ev.EndAt;
                        if (moved)
                            await _events.CalendarRescheduledAsync(companyId, ev.Id, ev.OwnerEmpId,
                                previousStartUtc: previousStart, startUtc: ev.StartAt,
                                previousEndUtc: previousEnd, endUtc: ev.EndAt,
                                isAllDay: ev.AllDay, timeZoneId: ev.AllDay ? null : zone.Id, actorId: empId, correlationId: correlation);

                        if (changed.Count > 0)
                            await _events.CalendarUpdatedAsync(companyId, ev.Id, ev.OwnerEmpId, changed,
                                actorId: empId, correlationId: correlation);
                    }

                    foreach (var aid in added)
                        await _events.CalendarAttendeeAddedAsync(companyId, ev.Id, ev.OwnerEmpId, aid, empId, correlation);
                    foreach (var a in removed)
                        await _events.CalendarAttendeeRemovedAsync(companyId, ev.Id, ev.OwnerEmpId, a.EmployeeId, empId, correlation);
                }

                await tx.CommitAsync();
            }

            return ev.Id;
        }

        public async Task<bool> DeleteAsync(int companyId, int empId, int id)
        {
            var ev = await _db.CalendarEvents.FirstOrDefaultAsync(e => e.Id == id && e.CompanyID == companyId && e.DeletedAt == null);
            if (ev == null) return false;
            if (ev.OwnerEmpId != empId) return false;   // only owner deletes

            ev.DeletedAt = DateTime.UtcNow; ev.updatedBy = empId; ev.UpdatedAt = DateTime.UtcNow;

            // CANCELLED, not deleted: the contract has CalendarEvent.Cancelled and the row is soft-deleted, so
            // the event name matches what actually happened to the record.
            await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
            {
                await _db.SaveChangesAsync();
                if (_events != null)
                    await _events.CalendarCancelledAsync(companyId, ev.Id, ev.OwnerEmpId,
                        reason: null, actorId: empId, correlationId: Guid.NewGuid());
                await tx.CommitAsync();
            }
            return true;
        }

        // §16 0.2: see Feed — a timed value goes out as UTC with "Z", an all-day value as its bare date.
        // One rule, one place: the twin when the UI is not Arabic and a twin exists, the stored title
        // otherwise.
        // The NULLABLE twin of Display, for Description and Location. A separate name because
        // nullability is not part of a C# signature, so an overload differing only by string? would be
        // a duplicate member. Null stays null on purpose: the reminder popup hides a row that has no
        // value, and an empty string would leave an icon sitting beside nothing.
        private static string? DisplayOpt(string? text, string? textEn, bool isEn) =>
            isEn && !string.IsNullOrWhiteSpace(textEn) ? textEn : text;

        private static string Display(string title, string? titleEn, bool isEn)
            => (isEn && !string.IsNullOrWhiteSpace(titleEn)) ? titleEn! : title;

        private static string Iso(DateTime dt) => dt.ToString("yyyy-MM-ddTHH:mm:ss");
    }
}
