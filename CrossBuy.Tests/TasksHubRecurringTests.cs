using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.2: RECURRING TASKS. The calendar (daily / weekly on chosen days / monthly on a day, clamped to the
	// month's end), one ordinary task per due day through the orchestration path, no back-fill, and the screen's
	// validation landing under the right field.
	public class TasksHubRecurringTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static TaskRecurrence Def(string freq, DateTime start, int every = 1, string? days = null, int? monthDay = null, DateTime? end = null) =>
			new() { CompanyId = Co, Title = "جرد", Frequency = freq, IntervalCount = every, WeekDays = days, MonthDay = monthDay, StartDate = start, EndDate = end, IsActive = true };

		private static List<DateTime> Days(TaskRecurrence r, DateTime from, int n) =>
			Enumerable.Range(0, n).Select(i => from.AddDays(i)).Where(d => TaskRecurrenceSchedule.IsDue(r, d)).ToList();

		[Fact]
		public void Schedule_daily_weekly_monthly_and_end_date()
		{
			var start = new DateTime(2026, 12, 13);   // a Sunday
			Assert.Equal(new[] { 13, 16, 19, 22 }, Days(Def("Daily", start, 3), start, 12).Select(d => d.Day));
			// Every 2 weeks on Sunday and Wednesday: weeks of 13 Dec and 27 Dec only.
			Assert.Equal(new[] { 13, 16, 27, 30 }, Days(Def("Weekly", start, 2, "0,3"), start, 21).Select(d => d.Day));
			// Monthly on the 31st clamps to the month's last day; every 1 month.
			var m = Def("Monthly", new DateTime(2027, 1, 1), 1, monthDay: 31);
			Assert.Equal(new[] { new DateTime(2027, 1, 31), new DateTime(2027, 2, 28), new DateTime(2027, 3, 31), new DateTime(2027, 4, 30) },
				Days(m, new DateTime(2027, 1, 1), 120));
			// Never before the start, never after the end.
			var ended = Def("Daily", start, end: new DateTime(2026, 12, 15));
			Assert.False(TaskRecurrenceSchedule.IsDue(ended, start.AddDays(-1)));
			Assert.Equal(3, Days(ended, start.AddDays(-3), 10).Count);
			Assert.Null(TaskRecurrenceSchedule.NextOn(ended, new DateTime(2026, 12, 16)));
			Assert.Equal(new DateTime(2026, 12, 16), TaskRecurrenceSchedule.NextOn(Def("Weekly", start, 1, "3"), new DateTime(2026, 12, 14)));
		}

		[Fact]
		public async Task A_due_day_raises_one_task_carrying_priority_and_link_never_back_fills()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new TaskRecurrenceRule() });
			var worker = f.AddEmployee(Co, "fridge");
			var weekly = Def("Weekly", new DateTime(2026, 12, 1), 1, "0");   // Sundays
			weekly.Priority = "High"; weekly.AssigneeEmployeeId = worker.ID; weekly.DueAfterDays = 1; weekly.TitleEn = "Fridge count";
			var paused = Def("Daily", new DateTime(2026, 12, 1)); paused.IsActive = false;
			f.Db.TaskRecurrences.AddRange(weekly, paused);
			await f.Db.SaveChangesAsync();
			// Another company's daily definition: the write guard refuses it through EF, so it goes in as SQL.
			f.Db.Database.ExecuteSqlRaw("INSERT INTO TaskRecurrences (ID, CompanyId, Title, Priority, Frequency, IntervalCount, DueAfterDays, StartDate, IsActive, CreatedAt) VALUES (9901, 1041, 'X', 'Normal', 'Daily', 1, 0, '2026-12-01 00:00:00', 1, '2026-12-01 00:00:00')");

			Task<TaskRecurrenceResult> On(DateTime d) => TaskRecurrenceReconcile.RunAsync(f.Db, f.Orchestration, Co, () => d.AddHours(10));
			var sunday = new DateTime(2026, 12, 13);
			Assert.Equal(0, (await On(sunday.AddDays(1))).Raised);   // Monday: not due
			Assert.Equal(1, (await On(sunday)).Raised);
			Assert.Equal(0, (await On(sunday)).Raised);              // same day again: deduped
			Assert.Equal(1, (await On(sunday.AddDays(14))).Raised); // the 20th was missed: not back-filled

			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, tasks.Count);
			var t0 = tasks[0];
			Assert.Equal(("جرد — 13 ديسمبر 2026", "Fridge count — 13 Dec 2026", worker.ID, "High", new DateTime(2026, 12, 14, 23, 59, 0)),
				(t0.Title, t0.TitleEn!, t0.AssigneeEmployeeId, t0.Priority, t0.DueDate!.Value));
			Assert.Equal((EntityRegistry.TaskRecurrence, (int?)weekly.ID, TaskOrigins.Manual), (t0.EntityType!, t0.EntityId, t0.Origin));
			Assert.StartsWith("جرد — 27", tasks[1].Title);
			Assert.Equal(sunday.AddDays(14), f.Db.TaskRecurrences.AsNoTracking().Single(r => r.ID == weekly.ID).LastRunDate);
		}

		[Fact]
		public async Task Save_refuses_each_bad_field_under_its_own_key_then_saves()
		{
			using var f = new OrchestrationFixture();
			var svc = new TaskRecurrenceService(f.Db);
			var today = new DateTime(2026, 12, 12);
			var bad = await svc.SaveAsync(Co, new TaskRecurrenceInput
			{
				Title = " ", Frequency = "Weekly", IntervalCount = 13, WeekDays = Array.Empty<int>(), DueAfterDays = 61,
				StartDate = today.AddDays(-1), EndDate = today.AddDays(-5), AssigneeEmployeeId = 999999, TaskTypeCode = "No.SuchType",
			}, null, today);
			Assert.Equal(new[] { "assigneeEmployeeId", "dueAfterDays", "endDate", "intervalCount", "startDate", "taskTypeCode", "title", "weekDays" },
				bad.Errors.Keys.OrderBy(k => k, StringComparer.Ordinal));
			Assert.Equal(0, f.Db.TaskRecurrences.Count());

			var monthly = await svc.SaveAsync(Co, new TaskRecurrenceInput { Title = "إقفال", Frequency = "Monthly", IntervalCount = 1, StartDate = today }, null, today);
			Assert.Equal(new[] { "monthDay" }, monthly.Errors.Keys);

			var ok = await svc.SaveAsync(Co, new TaskRecurrenceInput { Title = " جرد ", Frequency = "Weekly", WeekDays = new[] { 3, 0, 3, 9 }, StartDate = today, Priority = "Bogus" }, 7, today);
			Assert.True(ok.Ok);
			var row = f.Db.TaskRecurrences.AsNoTracking().Single(r => r.ID == ok.Id);
			Assert.Equal(("جرد", "0,3", "Normal", (int?)null), (row.Title, row.WeekDays, row.Priority, row.MonthDay));

			var (rows, total) = await svc.ListAsync(Co, "جر", 1, 20, today);
			Assert.Equal(1, total);
			Assert.Equal(new DateTime(2026, 12, 13), rows[0].Next);
			Assert.True(await svc.SetActiveAsync(Co, ok.Id, false, 7));
			Assert.False(await svc.SetActiveAsync(OrchestrationFixture.CompanyB, ok.Id, true, 7));   // another company cannot touch it
			Assert.Null((await svc.ListAsync(Co, null, 1, 20, today)).Rows[0].Next);
		}
	}
}
