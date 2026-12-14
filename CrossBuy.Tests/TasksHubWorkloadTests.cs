using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.18 (owner 2026-12-14 «موافق عليهم كلهم»): the workload grid.
	//   · columns are overdue, the next N WORKING days, later, no date; a due date on a weekend lands on the next
	//     working day shown;
	//   · a cell counts the person's OPEN tasks; Done work and other companies never appear;
	//   · a task with no duration baseline is counted «unestimated», never given a number;
	//   · the team filter keeps that team's members only; the busiest person comes first.
	public class TasksHubWorkloadTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static readonly TaskWorkCalendar FriSat = new(true, TimeSpan.FromHours(8), TimeSpan.FromHours(16), TimeZoneInfo.Utc,
			new[] { DayOfWeek.Friday, DayOfWeek.Saturday }, Array.Empty<(DateTime, bool)>());

		[Fact]
		public void Columns_skip_the_weekend_and_a_weekend_due_date_lands_on_the_next_working_day()
		{
			var thu = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);   // a Thursday
			var (today, days) = TaskWorkloadService.Columns(FriSat, thu, "UTC", 3);
			Assert.Equal(thu.Date, today);
			Assert.Equal(new[] { thu.Date, thu.Date.AddDays(3), thu.Date.AddDays(4) }, days);   // Thu, Sun, Mon

			Assert.Equal((WorkloadColumns.Overdue, (DateTime?)null), TaskWorkloadService.Bucket(thu.Date.AddDays(-1), today, days));
			Assert.Equal((WorkloadColumns.Day, (DateTime?)thu.Date), TaskWorkloadService.Bucket(thu.Date, today, days));
			Assert.Equal((WorkloadColumns.Day, (DateTime?)thu.Date.AddDays(3)), TaskWorkloadService.Bucket(thu.Date.AddDays(1), today, days));   // Friday → Sunday
			Assert.Equal((WorkloadColumns.Later, (DateTime?)null), TaskWorkloadService.Bucket(thu.Date.AddDays(9), today, days));
			Assert.Equal((WorkloadColumns.NoDate, (DateTime?)null), TaskWorkloadService.Bucket(null, today, days));
		}

		private static TaskWorkloadService Svc(OrchestrationFixture f, DateTime now)
		{
			var stats = new TaskDurationStats(f.Db, () => now);
			return new TaskWorkloadService(f.Db, new TaskCapacityService(f.Db, stats, _ => false), stats, new TaskTeamAdminService(f.Db, _ => false), () => now);
		}

		private static void Add(OrchestrationFixture f, int assignee, DateTime? due, string status = "New", int company = Co)
		{
			f.Db.TaskItems.Add(new TaskItem { CompanyId = company, Title = "ع" + Guid.NewGuid().ToString("N")[..4], AssigneeEmployeeId = assignee,
				Status = status, Priority = "Normal", DueDate = due, CreatedAt = DateTime.UtcNow.AddDays(-1), CompletedAt = status == "Done" ? DateTime.UtcNow : null });
			f.Db.SaveChanges();
		}

		[Fact]
		public async Task A_cell_counts_open_work_only_and_marks_it_unestimated_without_a_baseline()
		{
			using var f = new OrchestrationFixture();
			var now = DateTime.UtcNow;
			var busy = f.AddEmployee(Co, "busy"); var calm = f.AddEmployee(Co, "calm");
			var today = now.Date;
			Add(f, busy.ID, today.AddDays(-2)); Add(f, busy.ID, null); Add(f, busy.ID, null);
			Add(f, busy.ID, today.AddDays(-1), status: "Done");                       // finished: never counted
			Add(f, calm.ID, null);
			Add(f, busy.ID, today, company: OrchestrationFixture.CompanyB);          // another company: never counted

			var grid = await Svc(f, now).GridAsync(Co, null, null, 1, 20);
			var people = grid.Rows.Select(r => r.Person.Id).ToList();
			Assert.True(people.IndexOf(busy.ID) < people.IndexOf(calm.ID));          // busiest first

			var row = grid.Rows.Single(r => r.Person.Id == busy.ID);
			var overdue = row.Cells.Single(c => c.Kind == WorkloadColumns.Overdue);
			var noDate = row.Cells.Single(c => c.Kind == WorkloadColumns.NoDate);
			Assert.Equal((1, 2), (overdue.Tasks, noDate.Tasks));
			Assert.Equal((0, 2), (noDate.EstimatedMinutes, noDate.Unestimated));      // no baseline: counted, not guessed
			Assert.Equal(3, row.Cells.Sum(c => c.Tasks));
			Assert.Equal(TaskWorkloadService.DayColumns + 3, row.Cells.Count);

			var cell = await Svc(f, now).CellAsync(Co, busy.ID, WorkloadColumns.NoDate, null);
			Assert.Equal(2, cell.Count);
			Assert.All(cell, t => Assert.Null(t.RemainingMinutes));
			Assert.Empty(await Svc(f, now).CellAsync(OrchestrationFixture.CompanyB, busy.ID, WorkloadColumns.NoDate, null));
		}

		[Fact]
		public async Task The_team_filter_and_the_search_narrow_the_people()
		{
			using var f = new OrchestrationFixture();
			var now = DateTime.UtcNow;
			var a = f.AddEmployee(Co, "alpha"); var b = f.AddEmployee(Co, "beta");
			var team = new TaskTeam { CompanyId = Co, NameAr = "الدعم", AutoAssignMode = TaskTeamAssignModes.None, IsActive = true, CreatedAt = now };
			f.Db.TaskTeams.Add(team); f.Db.SaveChanges();
			f.Db.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = a.ID }); f.Db.SaveChanges();

			var byTeam = await Svc(f, now).GridAsync(Co, team.ID, null, 1, 20);
			Assert.Equal(new[] { a.ID }, byTeam.Rows.Select(r => r.Person.Id));
			var bySearch = await Svc(f, now).GridAsync(Co, null, "beta", 1, 20);
			Assert.Equal(new[] { b.ID }, bySearch.Rows.Select(r => r.Person.Id));
			Assert.Equal(1, bySearch.Total);
		}
	}
}
