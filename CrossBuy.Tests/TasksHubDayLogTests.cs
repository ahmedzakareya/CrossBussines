using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.16 (owner 2026-12-13: «انا كمستخدم لو محتاج اشوف ال time sheet ال تم خلال اليوم ال هو اصلا اتوماتيك
	// المفروض اقدر»): one person's day — work recorded automatically, timer and manual time — on stated bases, with no
	// double count, the estimate kept out of the real total, and nothing of another person or another day.
	public class TasksHubDayLogTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		// Kuwait (Arab Standard Time, UTC+3, the default zone): 2026-12-10 local = 2026-12-09 21:00 → 2026-12-10 21:00 UTC.
		private static readonly DateTime Day = new(2026, 12, 10);
		private static DateTime Kw(int h, int m = 0) => new DateTime(2026, 12, 10).AddHours(h - 3).AddMinutes(m);   // local hour on 12-10 (may run past midnight) → UTC

		private static TaskItem Done(int who, string title, DateTime? startUtc, DateTime endUtc, string? type = null, string? origin = null) => new()
		{
			CompanyId = Co, Title = title, AssigneeEmployeeId = who, CreatedByEmployeeId = 0, Status = TaskStatuses.Done,
			StartedAt = startUtc, CompletedAt = endUtc, CreatedAt = (startUtc ?? endUtc).AddMinutes(-1), TaskTypeCode = type, Origin = origin,
		};

		[Fact]
		public async Task A_day_adds_measured_and_logged_time_and_keeps_the_estimate_apart()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "daylog");
			var other = f.AddEmployee(Co, "daylog-other");
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Pharmacy.Dispense", NameAr = "صرف", Module = "Pharmacy", ManualTargetMinutes = 7, IsActive = true, CreatedAt = DateTime.UtcNow });
			var measured = Done(me.ID, "مُقاس", Kw(9), Kw(10, 30));                                       // 90 min
			var auto = Done(me.ID, "صرف وصفة", null, Kw(11), "Pharmacy.Dispense", TaskOrigins.WorkDone);     // standard 7, estimate
			var bare = Done(me.ID, "بلا بداية", null, Kw(12));                                              // no minutes
			var timed = Done(me.ID, "بالمؤقت", Kw(13), Kw(15));                                             // 120 measured, but timer says 60
			var lateYesterday = Done(me.ID, "عبر منتصف الليل", Kw(-2), Kw(1));                               // 22:00 prev day → 01:00: 60 inside
			var notMine = Done(other.ID, "ليس لي", Kw(9), Kw(10));
			var otherDay = Done(me.ID, "يوم آخر", Kw(30), Kw(31));
			f.Db.TaskItems.AddRange(measured, auto, bare, timed, lateYesterday, notMine, otherDay);
			await f.Db.SaveChangesAsync();
			f.Db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = Co, TaskId = timed.ID, EmployeeId = me.ID, WorkDate = Day, Hours = 1m, Source = "Timer", StartedAt = Kw(13), EndedAt = Kw(14), CreatedAt = Kw(13) });
			f.Db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = Co, TaskId = measured.ID, EmployeeId = me.ID, WorkDate = Day, Hours = 0.5m, Source = "Manual", Description = "مراجعة", CreatedAt = DateTime.UtcNow });
			f.Db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = Co, TaskId = notMine.ID, EmployeeId = other.ID, WorkDate = Day, Hours = 3m, Source = "Manual", CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();

			var log = await new TaskDayLogService(f.Db).ForDayAsync(Co, me.ID, Day);

			Assert.Equal(5, log.TasksDone);
			// measured: lateYesterday 60 (90 for «مُقاس» is NOT counted: that task has manual time; 120 for «بالمؤقت» neither)
			Assert.Equal(60, log.MeasuredMinutes);
			Assert.Equal(60 + 30, log.LoggedMinutes);
			Assert.Equal(60 + 90, log.TotalMinutes);
			Assert.Equal(7, log.StandardMinutes);                 // the estimate, outside the total
			var byTitle = log.Items.Where(i => i.Kind == DayLogKinds.Auto).ToDictionary(i => i.TitleAr);
			Assert.Equal((DayLogBases.Standard, 7, true), (byTitle["صرف وصفة"].Basis, byTitle["صرف وصفة"].Minutes, byTitle["صرف وصفة"].Counted));
			Assert.Equal((DayLogBases.None, 0), (byTitle["بلا بداية"].Basis, byTitle["بلا بداية"].Minutes));
			Assert.Equal((DayLogBases.Measured, 120, false), (byTitle["بالمؤقت"].Basis, byTitle["بالمؤقت"].Minutes, byTitle["بالمؤقت"].Counted));
			Assert.DoesNotContain(log.Items, i => i.TitleAr is "ليس لي" or "يوم آخر");
			// in time order, and in the company's zone (09:00 local, not 06:00 UTC)
			Assert.Equal(new TimeSpan(9, 0, 0), log.Items.First(i => i.TitleAr == "مُقاس" && i.Kind == DayLogKinds.Auto).StartLocal!.Value.TimeOfDay);
			// a line with no clock time (manual) sits at the start of the day; the task begun the night before comes first
			Assert.Equal(log.Items.OrderBy(i => i.StartLocal ?? i.EndLocal ?? Day).ThenBy(i => i.TaskId).Select(i => i.TaskId), log.Items.Select(i => i.TaskId));
			Assert.Equal("عبر منتصف الليل", log.Items[0].TitleAr);
		}

		[Fact]
		public async Task Hold_time_is_taken_off_and_a_running_timer_counts_up_to_now()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "daylog-hold");
			var held = Done(me.ID, "أُوقفت", Kw(8), Kw(12));       // 240 min, of which an approved hold 10:00 → 11:00
			f.Db.TaskItems.Add(held);
			var running = new TaskItem { CompanyId = Co, Title = "جارية", AssigneeEmployeeId = me.ID, Status = TaskStatuses.InProgress, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(running);
			await f.Db.SaveChangesAsync();
			foreach (var (type, at) in new[] { ("Task.HoldApproved", Kw(10)), ("Task.HoldResumed", Kw(11)) })
				f.Db.BusinessEvents.Add(new CrossBuy.Models.Context.Platform.BusinessEvent { EventUid = Guid.NewGuid(), CompanyID = Co, EntityType = "Task", EntityId = held.ID, EventType = type, PayloadVersion = 1, Visibility = "Internal", CreatedAt = at });
			var now = DateTime.UtcNow;
			f.Db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = Co, TaskId = running.ID, EmployeeId = me.ID, WorkDate = now.Date, Hours = 0m, Source = "Timer", StartedAt = now.AddMinutes(-25), EndedAt = null, CreatedAt = now.AddMinutes(-25) });
			await f.Db.SaveChangesAsync();

			Assert.Equal(180, (await new TaskDayLogService(f.Db).ForDayAsync(Co, me.ID, Day)).MeasuredMinutes);
			var today = TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById("Arab Standard Time")).Date;
			var live = await new TaskDayLogService(f.Db).ForDayAsync(Co, me.ID, today);
			var timer = live.Items.Single(i => i.Running);
			Assert.InRange(timer.Minutes, 24, 26);
			Assert.Equal(timer.Minutes, live.LoggedMinutes);
		}

		[Fact]
		public async Task Another_companys_rows_and_a_bad_request_read_nothing()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "daylog-co");
			f.Db.TaskItems.Add(Done(me.ID, "x", Kw(9), Kw(10)));
			await f.Db.SaveChangesAsync();
			var svc = new TaskDayLogService(f.Db);
			Assert.Empty((await svc.ForDayAsync(OrchestrationFixture.CompanyB, me.ID, Day)).Items);
			Assert.Empty((await svc.ForDayAsync(Co, 0, Day)).Items);
			Assert.Single((await svc.ForDayAsync(Co, me.ID, Day)).Items);
		}
	}
}
