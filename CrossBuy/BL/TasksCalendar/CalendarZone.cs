using System.Collections.Concurrent;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.TasksCalendar
{
	// SYSTEM-GAPS-MASTER §16 0.2: ONE time convention for the calendar.
	//   · a timed event is STORED in UTC;
	//   · an all-day event is stored as its local DATE (midnight, never converted);
	//   · conversion happens only at the edges (a save from a screen, a feed to a screen, an .ics file), in the
	//     company's zone.
	// The zone is never the server's clock: the live host runs UTC+1 while the company works in UTC+3. In order:
	// the deployment's Calendar:DefaultTimeZoneId, then the company's own zone (TaskWorkCalendarSettings, the
	// working-time zone the Tasks settings screen keeps), then the product default with a warning logged once.
	public static class CalendarZone
	{
		public const string ProductDefault = "Arab Standard Time";
		private static readonly ConcurrentDictionary<int, bool> Warned = new();

		public static async Task<TimeZoneInfo> ForCompanyAsync(CrossDbContext db, IConfiguration? config, int companyId,
			ILogger? log = null, CancellationToken ct = default)
		{
			var configured = config?["Calendar:DefaultTimeZoneId"];
			if (!string.IsNullOrWhiteSpace(configured) && TryFind(configured, out var z1)) return z1!;

			if (companyId > 0)
			{
				var own = await db.TaskWorkCalendarSettings.AsNoTracking().Where(s => s.CompanyId == companyId)
					.Select(s => s.TimeZoneId).FirstOrDefaultAsync(ct);
				if (!string.IsNullOrWhiteSpace(own) && TryFind(own, out var z2)) return z2!;
			}

			if (Warned.TryAdd(companyId, true))
				log?.LogWarning("Calendar: company {CompanyId} has no time zone (Calendar:DefaultTimeZoneId unset, no TaskWorkCalendarSettings row); using {Zone}, not the server clock.", companyId, ProductDefault);
			return TryFind(ProductDefault, out var z3) ? z3! : TimeZoneInfo.Utc;
		}

		public static bool TryFind(string id, out TimeZoneInfo? zone)
		{
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
			catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { zone = null; return false; }
		}

		/// A wall-clock value typed on a screen, in the company's zone, as the UTC instant it means.
		/// An all-day value is a date and is returned unchanged.
		public static DateTime ToStored(DateTime wallClock, bool allDay, TimeZoneInfo zone)
		{
			if (allDay) return DateTime.SpecifyKind(wallClock.Date, DateTimeKind.Unspecified);
			var local = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
			// A wall-clock time skipped by a DST jump does not exist; move it forward by the gap rather than throw.
			if (zone.IsInvalidTime(local)) local = local.AddHours(1);
			return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(local, zone), DateTimeKind.Unspecified);
		}

		/// A stored value as the company's wall clock, for a screen or a file that shows local time.
		public static DateTime ToWallClock(DateTime stored, bool allDay, TimeZoneInfo zone)
			=> allDay ? DateTime.SpecifyKind(stored.Date, DateTimeKind.Unspecified)
				: DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(stored, DateTimeKind.Utc), zone), DateTimeKind.Unspecified);
	}
}
