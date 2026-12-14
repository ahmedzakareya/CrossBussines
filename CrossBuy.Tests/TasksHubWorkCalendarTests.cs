using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.14 (owner 2026-12-13 «موافق», item 3): working hours, weekends and holidays in task deadlines and
	// escalation. Weekend from the HR rule pack, holidays from OfficialHolidays, hours + zone from the one new table.
	// OFF = plain calendar time, exactly the behaviour before.
	public class TasksHubWorkCalendarTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly TimeZoneInfo Kuwait = TimeZoneInfo.FindSystemTimeZoneById("Arab Standard Time");   // UTC+3, no DST

		// Fri + Sat weekend, 08:00–16:00 Kuwait, 2026-12-16 (Wednesday) a one-off holiday, 1 January every year.
		private static TaskWorkCalendar Cal(bool on = true) => new(on, new TimeSpan(8, 0, 0), new TimeSpan(16, 0, 0), Kuwait,
			new[] { DayOfWeek.Friday, DayOfWeek.Saturday },
			new[] { (new DateTime(2026, 12, 16), false), (new DateTime(2000, 1, 1), true) });

		private static DateTime KwToUtc(int y, int m, int d, int h, int min = 0) => new DateTime(y, m, d, h, min, 0, DateTimeKind.Utc).AddHours(-3);

		[Fact]
		public void Working_days_skip_the_weekend_and_both_kinds_of_holiday()
		{
			var c = Cal();
			Assert.False(c.IsWorkingDay(new DateTime(2026, 12, 18)));          // Friday
			Assert.False(c.IsWorkingDay(new DateTime(2026, 12, 16)));          // one-off holiday
			Assert.False(c.IsWorkingDay(new DateTime(2027, 1, 1)));            // recurring holiday, another year
			Assert.True(c.IsWorkingDay(new DateTime(2026, 12, 17)));           // Thursday

			// Thursday + 1 working day = Sunday (Fri, Sat skipped); Tuesday + 1 = Thursday (the Wednesday holiday skipped).
			Assert.Equal(new DateTime(2026, 12, 20), c.AddWorkingDays(new DateTime(2026, 12, 17), 1));
			Assert.Equal(new DateTime(2026, 12, 17), c.AddWorkingDays(new DateTime(2026, 12, 15), 1));
			// 0 days on a Friday = the next working day; the time of day is kept.
			Assert.Equal(new DateTime(2026, 12, 20, 23, 59, 0), c.AddWorkingDays(new DateTime(2026, 12, 18, 23, 59, 0), 0));
			Assert.Equal(("عطلة رسمية", "an official holiday"), c.NonWorkingReason(new DateTime(2026, 12, 16))!.Value);
			Assert.Null(c.NonWorkingReason(new DateTime(2026, 12, 17)));
		}

		[Fact]
		public void Off_is_plain_calendar_time_exactly_as_before()
		{
			var c = Cal(on: false);
			var thu = new DateTime(2026, 12, 17, 10, 0, 0);
			Assert.Equal(thu.AddDays(3), c.AddWorkingDays(thu, 3));
			Assert.True(c.IsWorkingDay(new DateTime(2026, 12, 18)));
			var now = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
			Assert.Equal(now.AddHours(-24), c.WorkingHoursBefore(now, 24));
			Assert.Equal(24, c.WorkingHoursBetween(now.AddHours(-24), now));
			Assert.Equal(now.AddHours(-24), TaskWorkCalendar.Off.WorkingHoursBefore(now, 24));
		}

		[Fact]
		public void Working_hours_count_only_the_working_day_in_the_company_zone()
		{
			var c = Cal();
			// Thursday 14:00 → Sunday 10:00 (Kuwait): 2 h on Thursday + 2 h on Sunday; the weekend counts nothing.
			Assert.Equal(4, c.WorkingHoursBetween(KwToUtc(2026, 12, 17, 14), KwToUtc(2026, 12, 20, 10)), 3);
			// 24 working hours back from Sunday 10:00 = 3 days of 8 h: Sun 2 h, Thu 8 h, Tue 8 h (Wed is a holiday),
			// leaving 6 h on Monday → Monday 10:00.
			Assert.Equal(KwToUtc(2026, 12, 14, 10), c.WorkingHoursBefore(KwToUtc(2026, 12, 20, 10), 24));
			// Inverse: exactly 24 working hours between them.
			Assert.Equal(24, c.WorkingHoursBetween(KwToUtc(2026, 12, 14, 10), KwToUtc(2026, 12, 20, 10)), 3);
		}

		[Fact]
		public async Task Loading_reads_the_HR_weekend_and_official_holidays_and_an_absent_row_is_off()
		{
			using var f = new OrchestrationFixture();
			Assert.False((await TaskWorkCalendar.LoadAsync(f.Db, Co)).Enabled);          // no row = off

			f.Db.OfficialHolidays.Add(new OfficialHoliday { CompanyID = Co, NameAr = "عطلة", HolidayDate = new DateTime(2026, 12, 16), CreatedAt = DateTime.UtcNow });
			f.Db.OfficialHolidays.Add(new OfficialHoliday { CompanyID = OrchestrationFixture.CompanyB, NameAr = "غيرها", HolidayDate = new DateTime(2026, 12, 15), CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();
			var r = await TaskWorkCalendarSettings.SaveAsync(f.Db, Co, new TaskWorkCalendarInput { IsEnabled = true, DayStart = "08:00", DayEnd = "16:00", TimeZoneId = "Arab Standard Time" }, 1);
			Assert.True(r.Ok);

			var c = await TaskWorkCalendar.LoadAsync(f.Db, Co);
			Assert.True(c.Enabled);
			Assert.Equal(new[] { DayOfWeek.Friday, DayOfWeek.Saturday }, c.Weekend.OrderBy(d => d));   // the HR default when no pack
			Assert.False(c.IsWorkingDay(new DateTime(2026, 12, 16)));
			Assert.True(c.IsWorkingDay(new DateTime(2026, 12, 15)));                     // another company's holiday
			Assert.False((await TaskWorkCalendar.LoadAsync(f.Db, OrchestrationFixture.CompanyB)).Enabled);
		}

		[Fact]
		public async Task The_settings_screen_refuses_bad_values_under_their_fields()
		{
			using var f = new OrchestrationFixture();
			async Task<string[]> Keys(string? s, string? e, string? z) =>
				(await TaskWorkCalendarSettings.SaveAsync(f.Db, Co, new TaskWorkCalendarInput { IsEnabled = true, DayStart = s, DayEnd = e, TimeZoneId = z }, 1)).Errors.Keys.OrderBy(k => k).ToArray();
			Assert.Equal(new[] { "dayStart" }, await Keys("", "16:00", "UTC"));
			Assert.Equal(new[] { "dayEnd" }, await Keys("08:00", "25:00", "UTC"));
			Assert.Equal(new[] { "dayEnd" }, await Keys("16:00", "08:00", "UTC"));       // overnight days are not offered
			Assert.Equal(new[] { "timeZoneId" }, await Keys("08:00", "16:00", "Mars/Olympus"));
			Assert.Empty(f.Db.TaskWorkCalendarSettings);
		}

		[Fact]
		public async Task A_recurring_tasks_due_after_N_days_counts_working_days_when_on()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new TaskRecurrenceRule() });
			Assert.True((await TaskWorkCalendarSettings.SaveAsync(f.Db, Co, new TaskWorkCalendarInput { IsEnabled = true, DayStart = "08:00", DayEnd = "16:00", TimeZoneId = "Arab Standard Time" }, 1)).Ok);
			// Thursday 2026-12-17, due after 1 day → Sunday 12-20 (not Friday).
			var start = new DateTime(2026, 12, 17);
			f.Db.TaskRecurrences.Add(new TaskRecurrence { CompanyId = Co, Title = "جرد", Frequency = "Daily", IntervalCount = 1, DueAfterDays = 1, StartDate = start, IsActive = true, CreatedAt = start });
			await f.Db.SaveChangesAsync();
			Assert.Equal(1, (await TaskRecurrenceReconcile.RunAsync(f.Db, f.Orchestration, Co, () => new DateTime(2026, 12, 17, 10, 0, 0))).Raised);
			var t = f.TasksFor(Co).Single();
			Assert.Equal(new DateTime(2026, 12, 20, 23, 59, 0), t.DueDate);
		}

		[Fact]
		public async Task Escalation_grace_is_counted_in_working_hours()
		{
			// No global clock is swapped (other suites read it in parallel): the last four days around the real "now"
			// are made official holidays, so a task 50 calendar hours late has 0 working hours of lateness.
			using var f = new OrchestrationFixture();
			var worker = f.AddEmployee(Co, "worker");
			var nowUtc = DateTime.UtcNow;
			var todayKw = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Kuwait).Date;
			for (int i = -3; i <= 1; i++)
				f.Db.OfficialHolidays.Add(new OfficialHoliday { CompanyID = Co, NameAr = "عطلة " + i, HolidayDate = todayKw.AddDays(i), CreatedAt = DateTime.UtcNow });
			var task = new TaskItem { CompanyId = Co, Title = "late", AssigneeEmployeeId = worker.ID, CreatedByEmployeeId = 0, Status = "New",
				DueDate = DateTime.SpecifyKind(nowUtc.AddHours(-50), DateTimeKind.Unspecified), CreatedAt = DateTime.UtcNow.AddDays(-5) };
			f.Db.TaskItems.Add(task); await f.Db.SaveChangesAsync();

			Assert.True((await TaskWorkCalendarSettings.SaveAsync(f.Db, Co, new TaskWorkCalendarInput { IsEnabled = true, DayStart = "08:00", DayEnd = "16:00", TimeZoneId = "Arab Standard Time" }, 1)).Ok);
			Assert.Equal(CrossBuy.BL.TasksCalendar.TaskEscalationState.Overdue, (await f.Escalation.EvaluateAsync(Co, task.ID)).State);   // late, not yet escalation-due

			Assert.True((await TaskWorkCalendarSettings.SaveAsync(f.Db, Co, new TaskWorkCalendarInput { IsEnabled = false, DayStart = "08:00", DayEnd = "16:00", TimeZoneId = "Arab Standard Time" }, 1)).Ok);
			Assert.Equal(CrossBuy.BL.TasksCalendar.TaskEscalationState.EscalationPending, (await f.Escalation.EvaluateAsync(Co, task.ID)).State);   // plain hours: 50 > 24
		}
	}
}
