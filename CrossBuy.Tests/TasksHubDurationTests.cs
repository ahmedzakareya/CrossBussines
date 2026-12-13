using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub sections 5 and 5b: the duration baseline, overrun on open tasks, and capacity.
	// Numbers are chosen so every expected value is known by hand: ten tasks of 10, 20 … 100 minutes
	// give median 50 and P90 90 by nearest rank.
	public class TasksHubDurationTests
	{
		private const int Co = 1, OtherCo = 2;
		private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
		private const string Consult = "Hospital.Consultation";

		private static Employee Emp(int id, int companyId) => new()
		{
			ID = id, FirstName = "T", LastName = "T", FullName = "emp" + id, FullNameEn = "emp" + id,
			EmpCompanyID = companyId, IsActive = true, Address = "-", PhoneNumber = "-",
			Email = $"e{id}@example.com", ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
		};

		private static TaskItem Done(int companyId, string? type, int minutes, int assignee = 10, int? team = null, int daysAgo = 5) => new()
		{
			CompanyId = companyId, Title = "t", Status = TaskStatuses.Done, TaskTypeCode = type,
			AssigneeEmployeeId = assignee, AssigneeTeamId = team, CreatedByEmployeeId = 99,
			CreatedAt = Now.AddDays(-daysAgo).AddMinutes(-minutes), CompletedAt = Now.AddDays(-daysAgo),
		};

		private static TaskItem Open(string? type, int elapsedMinutes, int assignee = 10, bool started = true, DateTime? due = null, int companyId = Co) => new()
		{
			CompanyId = companyId, Title = "o", Status = started ? TaskStatuses.InProgress : TaskStatuses.New, TaskTypeCode = type,
			AssigneeEmployeeId = assignee, CreatedByEmployeeId = 99, DueDate = due,
			CreatedAt = started ? Now.AddDays(-30) : Now.AddMinutes(-elapsedMinutes),
			StartedAt = started ? Now.AddMinutes(-elapsedMinutes) : null,
		};

		private static void TenFinished(PlatformTestHost host, int assignee = 10, int? team = null, int companyId = Co)
		{
			for (int m = 10; m <= 100; m += 10) host.Seed.TaskItems.Add(Done(companyId, Consult, m, assignee, team));
		}

		private static TaskDurationStats Stats(PlatformTestHost host) => new(host.Db, () => Now);

		[Fact]
		public async Task No_type_and_a_type_never_completed_are_two_different_reasons_both_with_zero_samples()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var a = await Stats(host).BaselineAsync(Co, null, 10, null);
			var b = await Stats(host).BaselineAsync(Co, Consult, 10, null);
			Assert.Equal((TaskBaselines.None, TaskBaselineReasons.NoTaskType, 0), (a.Baseline, a.Reason, a.SampleSize));
			Assert.Equal((TaskBaselines.None, TaskBaselineReasons.TypeNeverCompleted, 0), (b.Baseline, b.Reason, b.SampleSize));
			Assert.Null(b.P90Minutes);
		}

		[Fact]
		public async Task Too_few_samples_reports_how_many_and_a_manual_target_takes_over_with_sample_zero()
		{
			using var host = new PlatformTestHost(companyId: Co);
			for (int i = 0; i < 3; i++) host.Seed.TaskItems.Add(Done(Co, Consult, 30));
			await host.Seed.SaveChangesAsync();

			var few = await Stats(host).BaselineAsync(Co, Consult, 10, null);
			Assert.Equal((TaskBaselines.None, TaskBaselineReasons.TooFewSamples, 3), (few.Baseline, few.Reason, few.SampleSize));

			host.Seed.TaskTypes.Add(new TaskType { CompanyId = Co, Code = Consult, NameAr = "استشارة", Module = "Hospital", ManualTargetMinutes = 45, CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			var manual = await Stats(host).BaselineAsync(Co, Consult, 10, null);
			Assert.Equal((TaskBaselines.ManualTarget, (string?)null, 0, 45), (manual.Baseline, manual.Reason, manual.SampleSize, manual.P90Minutes));
		}

		[Fact]
		public async Task Ten_samples_give_median_50_and_p90_90_and_another_company_never_counts()
		{
			using var host = new PlatformTestHost(companyId: Co);
			TenFinished(host, assignee: 11);
			// Ten very slow tasks in ANOTHER company and one older than the window: none may move the numbers.
			for (int i = 0; i < 10; i++) host.Seed.TaskItems.Add(Done(OtherCo, Consult, 5000, 11));
			host.Seed.TaskItems.Add(Done(Co, Consult, 9000, 11, daysAgo: 200));
			await host.Seed.SaveChangesAsync();

			var b = await Stats(host).BaselineAsync(Co, Consult, assigneeEmployeeId: 10, teamId: null);

			Assert.Equal(TaskBaselines.Company, b.Baseline);
			Assert.Equal((10, 50, 80, 90), (b.SampleSize, b.MedianMinutes, b.P75Minutes, b.P90Minutes));
			Assert.Equal("ExcludingHold", b.DurationBasis);
		}

		[Fact]
		public async Task The_assignee_baseline_wins_over_the_team_and_the_team_over_the_company()
		{
			using var host = new PlatformTestHost(companyId: Co);
			TenFinished(host, assignee: 10);               // person 10: 10..100
			for (int i = 0; i < 10; i++) host.Seed.TaskItems.Add(Done(Co, Consult, 300, assignee: 12, team: 7));
			await host.Seed.SaveChangesAsync();

			var mine = await Stats(host).BaselineAsync(Co, Consult, 10, 7);
			var team = await Stats(host).BaselineAsync(Co, Consult, 13, 7);
			var co = await Stats(host).BaselineAsync(Co, Consult, 13, null);

			Assert.Equal((TaskBaselines.Assignee, 50), (mine.Baseline, mine.MedianMinutes));
			Assert.Equal((TaskBaselines.Team, 300), (team.Baseline, team.MedianMinutes));
			Assert.Equal((TaskBaselines.Company, 20), (co.Baseline, co.SampleSize));
		}

		[Fact]
		public async Task Overrun_fires_on_p90_the_ratio_is_against_the_median_and_overdue_is_a_separate_fact()
		{
			using var host = new PlatformTestHost(companyId: Co);
			TenFinished(host);
			var slow = Open(Consult, 95);                                   // > P90 90
			var normal = Open(Consult, 60, due: Now.AddHours(-1));        // late by date, not slow
			var neverStarted = Open(Consult, 91, started: false);          // measured from CreatedAt
			var untyped = Open(null, 500);
			var foreign = Open(Consult, 999, companyId: OtherCo);
			host.Seed.TaskItems.AddRange(slow, normal, neverStarted, untyped, foreign);
			await host.Seed.SaveChangesAsync();

			var r = await Stats(host).ForOpenTasksAsync(Co, new[] { slow.ID, normal.ID, neverStarted.ID, untyped.ID, foreign.ID });

			Assert.Equal((95, true, 1.9m, false), (r[slow.ID].ElapsedMinutes, r[slow.ID].IsOverrun, r[slow.ID].OverrunRatio, r[slow.ID].IsOverdue));
			Assert.Equal((false, true), (r[normal.ID].IsOverrun, r[normal.ID].IsOverdue));
			Assert.True(r[neverStarted.ID].IsOverrun);
			Assert.Equal((false, (decimal?)null, TaskBaselineReasons.NoTaskType), (r[untyped.ID].IsOverrun, r[untyped.ID].OverrunRatio, r[untyped.ID].Baseline.Reason));
			Assert.False(r.ContainsKey(foreign.ID));
		}

		[Fact]
		public async Task Capacity_sums_the_remaining_median_counts_unestimated_work_and_ignores_other_companies()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10, Co), Emp(11, Co), Emp(20, OtherCo));
			TenFinished(host, assignee: 11);
			host.Seed.TaskItems.AddRange(
				Open(Consult, 20, assignee: 10),      // 30 left
				Open(Consult, 95, assignee: 10),      // past the median: 0 left, overrun
				Open(null, 10, assignee: 10),         // cannot be estimated
				Open(Consult, 10, assignee: 11, due: Now.AddDays(-1)));
			await host.Seed.SaveChangesAsync();

			var cap = await new TaskCapacityService(host.Db, Stats(host), id => id == 11).CapacityAsync(Co, new[] { 10, 11, 20, 404 });

			var p = cap[10];
			Assert.Equal((3, 2, 1, 30, 1, 0), (p.OpenTasks, p.EstimatedTasks, p.UnestimatedTasks, p.RemainingMinutes, p.OverrunTasks, p.OverdueTasks));
			Assert.Equal(0.06m, p.LoadDays);
			Assert.False(p.Online);
			Assert.Equal((1, 40, 1, true), (cap[11].OpenTasks, cap[11].RemainingMinutes, cap[11].OverdueTasks, cap[11].Online));
			Assert.False(cap.ContainsKey(20));
			Assert.False(cap.ContainsKey(404));
		}
		[Fact]
		public async Task Daily_capacity_comes_from_the_published_roster_and_falls_back_to_480_only_without_one()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10, Co), Emp(11, Co));
			// A Ramadan shift: 09:00-15:30 with a 30-minute break = 360 working minutes.
			var shift = new CrossBuy.Models.Context.Hr.WorkShift { CompanyID = Co, Code = "RAM", NameAr = "رمضان", NameEn = "Ramadan", StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(15, 30, 0), BreakMinutes = 30 };
			var published = new CrossBuy.Models.Context.Hr.RosterPeriod { CompanyID = Co, NameAr = "ر", NameEn = "r", StartDate = DateTime.UtcNow.Date, EndDate = DateTime.UtcNow.Date.AddDays(30), Status = CrossBuy.Models.Context.Hr.RosterPeriodStatus.Published };
			var draft = new CrossBuy.Models.Context.Hr.RosterPeriod { CompanyID = Co, NameAr = "م", NameEn = "d", StartDate = DateTime.UtcNow.Date, EndDate = DateTime.UtcNow.Date.AddDays(30), Status = CrossBuy.Models.Context.Hr.RosterPeriodStatus.Draft };
			host.Seed.WorkShifts.Add(shift);
			host.Seed.RosterPeriods.AddRange(published, draft);
			await host.Seed.SaveChangesAsync();
			for (int d = 1; d <= 3; d++)
			{
				var day = DateTime.UtcNow.Date.AddDays(d);
				host.Seed.RosterAssignments.Add(new CrossBuy.Models.Context.Hr.RosterAssignment { CompanyID = Co, PeriodID = published.ID, EmployeeID = 10, WorkDate = day, ShiftID = shift.ID, PlannedStart = day.AddHours(9), PlannedEnd = day.AddHours(15.5) });
				// Person 11 is only on a DRAFT roster: a draft is not a commitment, so 11 falls back.
				host.Seed.RosterAssignments.Add(new CrossBuy.Models.Context.Hr.RosterAssignment { CompanyID = Co, PeriodID = draft.ID, EmployeeID = 11, WorkDate = day, ShiftID = shift.ID, PlannedStart = day.AddHours(9), PlannedEnd = day.AddHours(15.5) });
			}
			await host.Seed.SaveChangesAsync();

			var cap = await new TaskCapacityService(host.Db, Stats(host), _ => false).CapacityAsync(Co, new[] { 10, 11 });

			Assert.Equal((360, TaskCapacityService.SourceRoster), (cap[10].DailyCapacityMinutes, cap[10].CapacitySource));
			Assert.Equal((480, TaskCapacityService.SourceDefault), (cap[11].DailyCapacityMinutes, cap[11].CapacitySource));
		}
	}
}
