using System.Text;
using CrossBuy.Hubs;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL
{
    // WHAT HAPPENS AFTER A CALENDAR EVENT IS SAVED — the bell for each invited attendee, the e-mail invitation
    // with its .ics, and the "refetch" signal to every open calendar in the company.
    //
    // MOVED, NOT WRITTEN. This was private to CalendarController (Save + SendInvitesAsync + the broadcast).
    // The assistant's meeting act saves an event too, and an event saved by sentence must reach its attendees
    // exactly as one saved on the screen; a second copy of the invitation would drift from the first. So the
    // code moved here unchanged and both callers use it. CalendarService.SaveAsync stays the only writer of
    // the event; this writes nothing to the calendar tables.
    public interface ICalendarInvitations
    {
        /// Bell to each attendee except the owner, then the e-mail invitation. Returns how many e-mails went.
        /// A failure of either never fails the save that already happened — the screen's rule.
        Task<int> AnnounceAsync(int companyId, int ownerEmpId, int eventId, string title, IReadOnlyCollection<int> attendees);

        /// Tell every open calendar in the company to refetch (visibility is enforced server-side).
        Task ChangedAsync(int companyId);
    }

    public sealed class CalendarInvitations : ICalendarInvitations
    {
        private readonly ICommService _comm;
        private readonly IWebHostEnvironment _env;
        private readonly IStringLocalizer<SharedResources> _sr;
        private readonly INotificationService _notify;
        private readonly IHubContext<NotificationsHub> _hub;
        private readonly CrossDbContext _db;

        public CalendarInvitations(ICommService comm, IWebHostEnvironment env, IStringLocalizer<SharedResources> sr,
            INotificationService notify, IHubContext<NotificationsHub> hub, CrossDbContext db,
            Microsoft.Extensions.Configuration.IConfiguration? config = null)
        { _comm = comm; _env = env; _sr = sr; _notify = notify; _hub = hub; _db = db; _config = config; }
        private readonly Microsoft.Extensions.Configuration.IConfiguration? _config;

        public Task ChangedAsync(int companyId) =>
            _hub.Clients.Group(NotificationsHub.CompanyGroupFor(companyId)).SendAsync("calendarChanged");

        public async Task<int> AnnounceAsync(int companyId, int ownerEmpId, int eventId, string title, IReadOnlyCollection<int> attendees)
        {
            int invited = 0;
            if (attendees.Count == 0) return 0;
            // in-app notification (bell + real-time) to each invited attendee, except the owner
            foreach (var aid in attendees.Where(a => a != ownerEmpId).Distinct())
            {
                try
                {
                    await _notify.NotifyAsync(aid,
                        title, title,
                        _sr["You've been invited to this event"].Value, "You've been invited to this event",
                        NotificationTypes.CalendarEvent, refId: eventId,
                        companyId: companyId, actorEmployeeId: ownerEmpId);
                }
                catch { /* notification failure must not break the save */ }
            }
            try { invited = await SendInvitesAsync(companyId, ownerEmpId, eventId); }
            catch { invited = 0; }
            return invited;
        }

        // Email a calendar invite (+ .ics attachment) to each attendee that has an email. Returns count sent to.
        private async Task<int> SendInvitesAsync(int companyId, int empId, int eventId)
        {
            var ev = await _db.CalendarEvents.AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == eventId && e.CompanyID == companyId);
            if (ev == null) return 0;
            var attIds = await _db.CalendarEventAttendees.AsNoTracking()
                .Where(a => a.EventId == eventId).Select(a => a.EmployeeId).ToListAsync();
            if (attIds.Count == 0) return 0;
            var emails = await _db.Employee.AsNoTracking()
                .Where(e => attIds.Contains(e.ID) && e.Email != null && e.Email != "")
                .Select(e => e.Email!).Distinct().ToListAsync();
            if (emails.Count == 0) return 0;
            var owner = await _db.Employee.AsNoTracking()
                .Where(e => e.ID == ev.OwnerEmpId)
                .Select(e => new { e.FullName, e.FullNameEn, e.Email }).FirstOrDefaultAsync();
            // The organiser on the invitation, in the language of whoever is sending it.
            var ownerName = owner is null ? "" : CrossBuy.BL.EmployeeNames.Of(owner.FullName, owner.FullNameEn);
            var organizerEmail = string.IsNullOrWhiteSpace(owner?.Email) ? "noreply@crossbuy.local" : owner!.Email!.Trim();

            var end = ev.EndAt ?? ev.StartAt.AddHours(1);

            // .ics (VEVENT, METHOD:REQUEST) — floating local time; all-day uses VALUE=DATE (end exclusive).
            string IcsEsc(string? s) => (s ?? "").Replace("\\", "\\\\").Replace(",", "\\,")
                .Replace(";", "\\;").Replace("\r\n", "\\n").Replace("\n", "\\n");
            var ics = new StringBuilder();
            ics.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//CrossBuy//Calendar//EN\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\n");
            ics.Append("UID:").Append(Guid.NewGuid().ToString("N")).Append("@crossbuy\r\n");
            // §16 0.2: a timed StartAt IS UTC now, so it is written as stored with its "Z" (converting it again would
            // shift it by the server's offset). DTSTAMP is when the file was made.
            ics.Append("DTSTAMP:").Append(DateTime.UtcNow.ToString("yyyyMMddTHHmmss")).Append("Z\r\n");
            ics.Append("SEQUENCE:0\r\n");
            if (ev.AllDay)
            {
                ics.Append("DTSTART;VALUE=DATE:").Append(ev.StartAt.ToString("yyyyMMdd")).Append("\r\n");
                // all-day DTEND is exclusive → end date + 1 day (single-day event ends the next day)
                ics.Append("DTEND;VALUE=DATE:").Append((ev.EndAt ?? ev.StartAt).AddDays(1).ToString("yyyyMMdd")).Append("\r\n");
            }
            else
            {
                // UTC (…Z) so Gmail/Outlook resolve the time unambiguously — floating time makes Gmail fail to load the event
                ics.Append("DTSTART:").Append(ev.StartAt.ToString("yyyyMMddTHHmmss")).Append("Z\r\n");
                ics.Append("DTEND:").Append(end.ToString("yyyyMMddTHHmmss")).Append("Z\r\n");
            }
            ics.Append("SUMMARY:").Append(IcsEsc(ev.Title)).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(ev.Description)) ics.Append("DESCRIPTION:").Append(IcsEsc(ev.Description)).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(ev.Location)) ics.Append("LOCATION:").Append(IcsEsc(ev.Location)).Append("\r\n");
            ics.Append("ORGANIZER;CN=").Append(IcsEsc(ownerName)).Append(":mailto:").Append(organizerEmail).Append("\r\n");
            // METHOD:REQUEST requires at least one ATTENDEE (RFC 5546) — without it Gmail shows "couldn't load the event"
            foreach (var em in emails)
                ics.Append("ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:").Append(em.Trim()).Append("\r\n");
            ics.Append("STATUS:CONFIRMED\r\n");
            ics.Append("END:VEVENT\r\nEND:VCALENDAR\r\n");

            var dir = System.IO.Path.Combine(_env.WebRootPath, "uploads", "comm");
            if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
            var stored = Guid.NewGuid().ToString("N") + ".ics";
            var full = System.IO.Path.Combine(dir, stored);
            // no-BOM UTF-8: a BOM before BEGIN:VCALENDAR breaks strict iCalendar parsers
            await System.IO.File.WriteAllTextAsync(full, ics.ToString(), new UTF8Encoding(false));
            var attach = new List<MailFile> { new MailFile("/uploads/comm/" + stored, "invite.ics", new System.IO.FileInfo(full).Length) };

            // HTML invite body (labels from resources).
            string Enc(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            // §16 0.2: the mail says the time in the company's zone; the range is isolated left-to-right (LRI … PDI)
            // so an Arabic mail reads start — end.
            var zone = await CrossBuy.BL.TasksCalendar.CalendarZone.ForCompanyAsync(_db, _config, ev.CompanyID);
            var localStart = CrossBuy.BL.TasksCalendar.CalendarZone.ToWallClock(ev.StartAt, ev.AllDay, zone);
            var localEnd = CrossBuy.BL.TasksCalendar.CalendarZone.ToWallClock(end, ev.AllDay, zone);
            var when = ev.AllDay ? localStart.ToString("yyyy-MM-dd")
                : "\u2066" + localStart.ToString("yyyy-MM-dd HH:mm") + " — " + localEnd.ToString("HH:mm") + "\u2069";
            var body = new StringBuilder();
            body.Append("<div style=\"font-family:Inter,Arial,sans-serif;font-size:14px;color:#181c32\">");
            body.Append("<h3 style=\"margin:0 0 10px\">").Append(Enc(ev.Title)).Append("</h3>");
            body.Append("<p><strong>").Append(Enc(ownerName)).Append("</strong> ")
                .Append(Enc(_sr["invited you to an event"])).Append("</p>");
            body.Append("<p>🕒 <strong>").Append(Enc(_sr["When"])).Append(":</strong> ").Append(Enc(when)).Append("</p>");
            if (!string.IsNullOrWhiteSpace(ev.Location))
                body.Append("<p>📍 <strong>").Append(Enc(_sr["Where"])).Append(":</strong> ").Append(Enc(ev.Location)).Append("</p>");
            if (!string.IsNullOrWhiteSpace(ev.Description))
                body.Append("<p>").Append(Enc(ev.Description)).Append("</p>");
            body.Append("<p style=\"color:#7e8299;font-size:12px;margin-top:16px\">CrossBuy Calendar</p></div>");

            var subject = _sr["Invitation"].Value + ": " + ev.Title;
            var res = await _comm.SendAsync(companyId, empId, string.Join(", ", emails), null, subject, body.ToString(), attach, null, "New");
            return emails.Count;
        }
    }
}
