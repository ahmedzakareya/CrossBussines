using CrossBuy.BL.Hr;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// WORKING TIME FOR TASKS (docs/CrossBuy_Tasks_Hub_Design.md §10.14, slice 008; owner 2026-12-13 «موافق», item 3).
	// Jira / ServiceNow / Zendesk "business calendars": a deadline counted in working days does not fall on a Friday,
	// and an escalation counted in working hours does not fire over a weekend or an Eid holiday.
	//
	// THREE SOURCES, NONE COPIED:
	//   · the working DAY's hours and the zone they are read in — TaskWorkCalendarSettings (this feature's only table);
	//   · the weekly rest days — the company's HR rule pack (HrRules.Weekend, the same list leave and payroll read);
	//   · the holidays — OfficialHolidays (the HR holiday screen), one-off or recurring each year.
	// DISABLED (no row, or IsEnabled = false) IS PLAIN CALENDAR TIME: every method below answers exactly what the code
	// did before this slice, so switching it on is a decision and switching it off restores the old behaviour.
	//
	// WHERE IT APPLIES: (1) a generated task's deadline from the policy offset is counted in working days; (2) a
	// recurring task's «due after N days» likewise; (3) the escalation grace and (4) the queue's wait before hand-out
	// are counted in working hours — by moving each sweep's threshold instant, so their SQL filters are unchanged.
	// A source's OWN date (a VAT return's legal deadline, a supplier's expected date) is never moved.
	// ==========================================================================================
	public sealed class TaskWorkCalendar
	{
		/// The longest stretch any calculation walks; a calendar with no working day at all cannot loop forever.
		public const int MaxDaysWalked = 400;

		public bool Enabled { get; }
		public TimeSpan DayStart { get; }
		public TimeSpan DayEnd { get; }
		public TimeZoneInfo Zone { get; }
		public IReadOnlySet<DayOfWeek> Weekend { get; }
		private readonly HashSet<DateTime> _oneOff;
		private readonly HashSet<(int Month, int Day)> _yearly;

		public TaskWorkCalendar(bool enabled, TimeSpan dayStart, TimeSpan dayEnd, TimeZoneInfo zone,
			IEnumerable<DayOfWeek> weekend, IEnumerable<(DateTime Date, bool Recurring)> holidays)
		{
			Enabled = enabled && dayEnd > dayStart;
			DayStart = dayStart; DayEnd = dayEnd; Zone = zone;
			Weekend = new HashSet<DayOfWeek>(weekend);
			_oneOff = new(); _yearly = new();
			foreach (var (d, rec) in holidays)
				if (rec) _yearly.Add((d.Month, d.Day)); else _oneOff.Add(d.Date);
		}

		/// Plain calendar time: what every caller did before slice 008.
		public static TaskWorkCalendar Off { get; } = new(false, TimeSpan.Zero, TimeSpan.FromHours(24), TimeZoneInfo.Utc,
			Array.Empty<DayOfWeek>(), Array.Empty<(DateTime, bool)>());

		public double HoursPerDay => (DayEnd - DayStart).TotalHours;

		public bool IsHoliday(DateTime localDate) => _oneOff.Contains(localDate.Date) || _yearly.Contains((localDate.Month, localDate.Day));
		public bool IsWeekend(DateTime localDate) => Weekend.Contains(localDate.DayOfWeek);
		public bool IsWorkingDay(DateTime localDate) => !Enabled || (!IsWeekend(localDate) && !IsHoliday(localDate));

		/// The same day if it is a working day, else the next one (disabled: the same day).
		public DateTime NextWorkingDay(DateTime date)
		{
			var d = date.Date;
			for (int i = 0; i < MaxDaysWalked && !IsWorkingDay(d); i++) d = d.AddDays(1);
			return d.Add(date.TimeOfDay);
		}

		/// `days` working days after `date` (a date, its time kept). 0 = the date itself, moved to a working day.
		/// Disabled: date.AddDays(days), exactly as before.
		public DateTime AddWorkingDays(DateTime date, int days)
		{
			if (!Enabled) return date.AddDays(days);
			var d = date.Date; int left = Math.Max(0, days);
			for (int i = 0; i < MaxDaysWalked && left > 0; i++)
			{
				d = d.AddDays(1);
				if (IsWorkingDay(d)) left--;
			}
			return NextWorkingDay(d).Add(date.TimeOfDay);
		}

		/// GAPS §20 0.4: the UTC instant a limit of `days` WORKING days runs out, counted from `fromUtc`. A clock started on
		/// a rest day or a holiday starts at the next working day's opening. Disabled: fromUtc + days, exactly as before.
		public DateTime DueAfterWorkingDays(DateTime fromUtc, int days)
		{
			if (!Enabled) return fromUtc.AddDays(days);
			var local = ToLocal(fromUtc);
			if (!IsWorkingDay(local.Date)) local = NextWorkingDay(local.Date) + DayStart;
			return ToUtc(AddWorkingDays(local, days));
		}

		private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
		private DateTime ToUtc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);

		/// Working hours between two UTC instants (0 when `toUtc` is not after `fromUtc`). Disabled: plain hours.
		public double WorkingHoursBetween(DateTime fromUtc, DateTime toUtc)
		{
			if (toUtc <= fromUtc) return 0;
			if (!Enabled) return (toUtc - fromUtc).TotalHours;
			DateTime a = ToLocal(fromUtc), b = ToLocal(toUtc);
			double total = 0;
			var day = a.Date;
			for (int i = 0; i < MaxDaysWalked * 3 && day <= b.Date; i++, day = day.AddDays(1))
			{
				if (!IsWorkingDay(day)) continue;
				var s = day + DayStart; var e = day + DayEnd;
				if (a > s) s = a;
				if (b < e) e = b;
				if (e > s) total += (e - s).TotalHours;
			}
			return total;
		}

		/// The UTC instant that lies `hours` WORKING hours before `nowUtc` — a sweep's threshold. Disabled: now − hours.
		/// A task due before this instant has been late for at least `hours` working hours.
		public DateTime WorkingHoursBefore(DateTime nowUtc, double hours)
		{
			if (!Enabled) return nowUtc.AddHours(-hours);
			if (hours <= 0) return nowUtc;
			var local = ToLocal(nowUtc);
			double left = hours;
			var day = local.Date;
			for (int i = 0; i < MaxDaysWalked; i++, day = day.AddDays(-1))
			{
				if (!IsWorkingDay(day)) continue;
				var s = day + DayStart; var e = day + DayEnd;
				if (e > local) e = local;
				if (e <= s) continue;
				double avail = (e - s).TotalHours;
				if (avail >= left) return ToUtc(e.AddHours(-left));
				left -= avail;
			}
			return nowUtc.AddHours(-hours);   // no working time within reach: fall back to plain hours, never "never"
		}

		/// Why a date is not a working day, in both languages; null when it is one (or the calendar is off).
		public (string Ar, string En)? NonWorkingReason(DateTime localDate)
		{
			if (!Enabled) return null;
			if (IsHoliday(localDate)) return ("عطلة رسمية", "an official holiday");
			if (IsWeekend(localDate)) return ($"عطلة أسبوعية ({DayAr(localDate.DayOfWeek)})", $"a weekly rest day ({localDate.DayOfWeek})");
			return null;
		}

		public static string DayAr(DayOfWeek d) => d switch
		{
			DayOfWeek.Saturday => "السبت", DayOfWeek.Sunday => "الأحد", DayOfWeek.Monday => "الإثنين", DayOfWeek.Tuesday => "الثلاثاء",
			DayOfWeek.Wednesday => "الأربعاء", DayOfWeek.Thursday => "الخميس", _ => "الجمعة",
		};

		// ------------------------------------------------------------------------------------------
		/// The company's calendar. Static so orchestration, the sweeps and the screens read ONE rule without a new
		/// constructor dependency. A zone that does not resolve on this server makes the calendar OFF (plain time),
		/// never a crash in a background sweep.
		public static async Task<TaskWorkCalendar> LoadAsync(CrossDbContext db, int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return Off;
			var row = await db.TaskWorkCalendarSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == companyId, ct);
			if (row == null || !row.IsEnabled) return Off;
			TimeZoneInfo zone;
			try { zone = TimeZoneInfo.FindSystemTimeZoneById(row.TimeZoneId); }
			catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return Off; }
			var weekend = await WeekendAsync(db, companyId, ct);
			var holidays = await db.OfficialHolidays.AsNoTracking().Where(h => h.CompanyID == companyId)
				.Select(h => new { h.HolidayDate, h.IsRecurring }).ToListAsync(ct);
			return new TaskWorkCalendar(true, row.DayStart, row.DayEnd, zone, weekend, holidays.Select(h => (h.HolidayDate, h.IsRecurring)));
		}

		/// The weekly rest days from the company's HR rule pack (default Friday + Saturday when it has none).
		public static async Task<List<DayOfWeek>> WeekendAsync(CrossDbContext db, int companyId, CancellationToken ct = default)
		{
			var eff = await new HrRulePackService(db).EffectiveAsync(companyId, ct);
			var names = eff?.Rules.Weekend ?? new HrRules().Weekend;
			return names.Select(n => Enum.TryParse<DayOfWeek>(n, true, out var d) ? (DayOfWeek?)d : null)
				.Where(d => d != null).Select(d => d!.Value).Distinct().ToList();
		}
	}
}

namespace CrossBuy.BL.TasksHub
{
	public sealed class TaskWorkCalendarInput
	{
		public bool IsEnabled { get; set; }
		public string? DayStart { get; set; }   // HH:mm
		public string? DayEnd { get; set; }     // HH:mm
		public string? TimeZoneId { get; set; }
	}

	/// The settings screen's read and save (/Tasks/WorkCalendar, Tasks.Manage).
	public static class TaskWorkCalendarSettings
	{
		/// The zones offered on the screen: where the product's customers are. A zone already saved stays selectable.
		public static readonly (string Id, string Ar, string En)[] Zones =
		{
			("Arab Standard Time", "الكويت والرياض (UTC+3)", "Kuwait, Riyadh (UTC+3)"),
			("Arabian Standard Time", "أبوظبي ومسقط (UTC+4)", "Abu Dhabi, Muscat (UTC+4)"),
			("Egypt Standard Time", "القاهرة", "Cairo"),
			("Jordan Standard Time", "عمّان", "Amman"),
			("UTC", "التوقيت العالمي (UTC)", "Coordinated Universal Time (UTC)"),
		};

		public static async Task<TaskWorkCalendarSetting> ReadAsync(CrossDbContext db, int companyId, CancellationToken ct = default) =>
			await db.TaskWorkCalendarSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == companyId, ct)
				?? new TaskWorkCalendarSetting { CompanyId = companyId };

		private static bool TryTime(string? s, out TimeSpan t)
		{
			t = default;
			return !string.IsNullOrWhiteSpace(s)
				&& TimeSpan.TryParseExact(s.Trim(), new[] { @"hh\:mm", @"h\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out t)
				&& t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
		}

		public static async Task<TaskSkillWriteResult> SaveAsync(CrossDbContext db, int companyId, TaskWorkCalendarInput input, int actorEmployeeId, CancellationToken ct = default)
		{
			var r = new TaskSkillWriteResult();
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			if (!TryTime(input.DayStart, out var start)) r.Errors["dayStart"] = ("اختر وقت بداية الدوام.", "Choose when the working day starts.");
			if (!TryTime(input.DayEnd, out var end)) r.Errors["dayEnd"] = ("اختر وقت نهاية الدوام.", "Choose when the working day ends.");
			else if (r.Errors.Count == 0 && end <= start) r.Errors["dayEnd"] = ("نهاية الدوام بعد بدايته في اليوم نفسه.", "The working day ends after it starts, on the same day.");
			string zone = (input.TimeZoneId ?? "").Trim();
			var row = await db.TaskWorkCalendarSettings.FirstOrDefaultAsync(s => s.CompanyId == companyId, ct);
			bool offered = Zones.Any(z => z.Id == zone) || (row != null && row.TimeZoneId == zone);
			bool resolves = false;
			if (offered) { try { TimeZoneInfo.FindSystemTimeZoneById(zone); resolves = true; } catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { } }
			if (!offered || !resolves) r.Errors["timeZoneId"] = ("اختر المنطقة الزمنية.", "Choose the time zone.");
			if (!r.Ok) return r;

			if (row == null) { row = new TaskWorkCalendarSetting { CompanyId = companyId, CreatedAt = DateTime.UtcNow }; db.TaskWorkCalendarSettings.Add(row); }
			row.IsEnabled = input.IsEnabled; row.DayStart = start; row.DayEnd = end; row.TimeZoneId = zone;
			row.UpdatedByEmployeeId = actorEmployeeId > 0 ? actorEmployeeId : null; row.UpdatedAt = DateTime.UtcNow;
			await db.SaveChangesAsync(ct);
			return r;
		}
	}
}
