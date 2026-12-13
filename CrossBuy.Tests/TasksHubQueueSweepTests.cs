using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksHub;
using CrossBuy.Tests.TestSupport;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub §9.24: a queue task nobody takes in a day is handed out by turns (or to the lead), and a
	// teamless typed task joins the team that now handles its type.
	public class TasksHubQueueSweepTests
	{
		private const int Co = 1;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

		private sealed class RecordingEvents : IBusinessEventService
		{
			public readonly List<BusinessEventRecord> Recorded = new();
			public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
			{ Recorded.Add(record); return Task.FromResult((long)Recorded.Count); }
			public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored)
				=> throw new InvalidOperationException("not used");
		}

		private static Employee Emp(int id) => new()
		{
			ID = id, FirstName = "T", LastName = "T", FullName = "emp" + id, FullNameEn = "emp" + id,
			EmpCompanyID = Co, IsActive = true, Address = "-", PhoneNumber = "-",
			Email = $"e{id}@example.com", ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
		};

		private static async Task<TaskTeam> TeamAsync(PlatformTestHost host, string mode, int? lead, params int[] members)
		{
			var team = new TaskTeam { CompanyId = Co, NameAr = "فريق " + Guid.NewGuid().ToString("N")[..6], LeadEmployeeId = lead, AutoAssignMode = mode, CreatedAt = Now };
			host.Seed.TaskTeams.Add(team);
			await host.Seed.SaveChangesAsync();
			foreach (var m in members)
				host.Seed.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = m, CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			return team;
		}

		private static async Task<TaskItem> TaskAsync(PlatformTestHost host, int? teamId, double hoursAgo, string? type = null, DateTime? due = null)
		{
			var t = new TaskItem
			{
				CompanyId = Co, Title = "t", AssigneeEmployeeId = 0, AssigneeTeamId = teamId, CreatedByEmployeeId = 0,
				Status = TaskStatuses.New, CreatedAt = Now.AddHours(-hoursAgo), TaskTypeCode = type, DueDate = due,
			};
			host.Seed.TaskItems.Add(t);
			await host.Seed.SaveChangesAsync();
			return t;
		}

		private static TaskQueueSweepService Sweep(PlatformTestHost host, RecordingEvents ev) =>
			new(host.Db, new TaskAssignmentService(host.Db, ev, null, _ => false), ev, null, null, () => Now);

		[Fact]
		public async Task Hand_out_now_takes_one_teams_whole_queue_without_the_wait_and_names_the_manager()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10), Emp(11), Emp(12));
			var team = await TeamAsync(host, TaskTeamAssignModes.None, 12, 10, 11);
			var other = await TeamAsync(host, TaskTeamAssignModes.None, 12, 10);
			var fresh1 = await TaskAsync(host, team.ID, 1);
			var fresh2 = await TaskAsync(host, team.ID, 0.5);
			var elsewhere = await TaskAsync(host, other.ID, 1);
			var ev = new RecordingEvents();

			var r = await Sweep(host, ev).DistributeTeamNowAsync(Co, team.ID, actorEmployeeId: 12);

			Assert.Equal(2, r.Distributed);
			Assert.Equal(new[] { 10, 11 }, new[] { (await Row(host, fresh1.ID)).AssigneeEmployeeId, (await Row(host, fresh2.ID)).AssigneeEmployeeId }.OrderBy(x => x));
			Assert.Equal(0, (await Row(host, elsewhere.ID)).AssigneeEmployeeId);   // another team's queue is untouched
			Assert.All(ev.Recorded, e => Assert.Equal(12, e.ActorEmployeeIdOverride));
			Assert.Contains(ev.Recorded, e => System.Text.Json.JsonSerializer.Serialize(e.Payload).Contains("\"assignMode\":\"QueueNow\""));
		}

		// §9.34: a manager routes a type to a team and presses «وزّع الآن» at once. The type's tasks already open outside
		// any queue join THIS team and are handed out in the same press - not an hour later - and another team's are left alone.
		[Fact]
		public async Task Hand_out_now_first_takes_in_the_teams_own_types_still_outside_any_queue()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10), Emp(11), Emp(12));
			var team = await TeamAsync(host, TaskTeamAssignModes.None, 12, 10, 11);
			var other = await TeamAsync(host, TaskTeamAssignModes.None, 12, 10);
			host.Seed.TaskTypes.AddRange(
				new TaskType { CompanyId = Co, Code = "Insurance.ClaimSubmit", NameAr = "x", Module = "Hospital", DefaultTeamId = team.ID, CreatedAt = Now },
				new TaskType { CompanyId = Co, Code = "Sales.DeliveryInvoicing", NameAr = "y", Module = "Sales", DefaultTeamId = other.ID, CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			var mine = await TaskAsync(host, null, 0.1, type: "Insurance.ClaimSubmit");
			var theirs = await TaskAsync(host, null, 0.1, type: "Sales.DeliveryInvoicing");
			var ev = new RecordingEvents();

			var r = await Sweep(host, ev).DistributeTeamNowAsync(Co, team.ID, actorEmployeeId: 12);

			Assert.Equal((1, 1), (r.Adopted, r.Distributed));
			var m = await Row(host, mine.ID);
			Assert.Equal(team.ID, m.AssigneeTeamId);
			Assert.Contains(m.AssigneeEmployeeId, new[] { 10, 11 });
			var t = await Row(host, theirs.ID);
			Assert.Equal((null, 0), (t.AssigneeTeamId, t.AssigneeEmployeeId));   // the other team's type waits for its own press or the sweep
		}

		[Fact]
		public void The_wait_is_a_day_unless_configured()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var ev = new RecordingEvents();
			var assign = new TaskAssignmentService(host.Db, ev, null, _ => false);
			var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
				.AddInMemoryCollection(new Dictionary<string, string?> { ["Tasks:QueueSweep:WaitHours"] = "4" }).Build();
			Assert.Equal(24, new TaskQueueSweepService(host.Db, assign, ev).WaitHours);
			Assert.Equal(4, new TaskQueueSweepService(host.Db, assign, ev, config: cfg).WaitHours);
			var bad = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
				.AddInMemoryCollection(new Dictionary<string, string?> { ["Tasks:QueueSweep:WaitHours"] = "0" }).Build();
			Assert.Equal(24, new TaskQueueSweepService(host.Db, assign, ev, config: bad).WaitHours);
		}

		private static Task<TaskItem> Row(PlatformTestHost host, int id) =>
			host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == id);

		[Fact]
		public async Task A_day_old_queue_task_is_handed_out_by_turns_even_in_claim_mode()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10), Emp(11), Emp(12));
			var team = await TeamAsync(host, TaskTeamAssignModes.None, 12, 10, 11);
			var a = await TaskAsync(host, team.ID, 30, due: Now.Date.AddDays(-1));
			var b = await TaskAsync(host, team.ID, 26, due: Now.Date);
			var fresh = await TaskAsync(host, team.ID, 2);
			var ev = new RecordingEvents();

			var r = await Sweep(host, ev).SweepAsync(Co);

			Assert.Equal(2, r.Distributed);
			Assert.Equal(10, (await Row(host, a.ID)).AssigneeEmployeeId);   // earliest due first
			Assert.Equal(11, (await Row(host, b.ID)).AssigneeEmployeeId);   // then the next member
			Assert.Equal(0, (await Row(host, fresh.ID)).AssigneeEmployeeId); // its day is not over
			Assert.Equal(11, (await host.Db.TaskTeams.AsNoTracking().SingleAsync(t => t.ID == team.ID)).LastAssignedEmployeeId);
			Assert.All(ev.Recorded, e => Assert.Equal(TaskEvents.Assigned, e.EventType));
			Assert.Equal(2, ev.Recorded.Select(e => e.DedupKey).Distinct().Count());

			// Run again: nothing left to hand out, nothing recorded twice.
			var again = await Sweep(host, ev).SweepAsync(Co);
			Assert.Equal(0, again.Distributed);
			Assert.Equal(2, ev.Recorded.Count);
		}

		[Fact]
		public async Task A_task_moved_to_the_team_recently_gets_its_full_day()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10));
			var team = await TeamAsync(host, TaskTeamAssignModes.RoundRobin, null, 10);
			var t = await TaskAsync(host, team.ID, 72);
			host.Seed.BusinessEvents.Add(new CrossBuy.Models.Context.Platform.BusinessEvent
			{
				EventUid = Guid.NewGuid(), CompanyID = Co, EntityType = "Task", EntityId = t.ID,
				EventType = TaskEvents.AssignedToTeam, Visibility = "Internal", CreatedAt = Now.AddHours(-3),
			});
			await host.Seed.SaveChangesAsync();

			var r = await Sweep(host, new RecordingEvents()).SweepAsync(Co);

			Assert.Equal(0, r.Distributed);
			Assert.Equal(0, (await Row(host, t.ID)).AssigneeEmployeeId);
		}

		[Fact]
		public async Task A_team_with_no_member_gives_it_to_the_lead_and_one_with_neither_leaves_it()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(12));
			var led = await TaskTeamLeadOnly(host, 12);
			var empty = await TaskTeamLeadOnly(host, null);
			var t1 = await TaskAsync(host, led.ID, 25);
			var t2 = await TaskAsync(host, empty.ID, 25);
			var ev = new RecordingEvents();

			var r = await Sweep(host, ev).SweepAsync(Co);

			Assert.Equal(1, r.ToLead);
			Assert.Equal(1, r.NoTaker);
			Assert.Equal(12, (await Row(host, t1.ID)).AssigneeEmployeeId);
			Assert.Equal(0, (await Row(host, t2.ID)).AssigneeEmployeeId);
			Assert.Null((await host.Db.TaskTeams.AsNoTracking().SingleAsync(t => t.ID == led.ID)).LastAssignedEmployeeId);
		}

		private static Task<TaskTeam> TaskTeamLeadOnly(PlatformTestHost host, int? lead) =>
			TeamAsync(host, TaskTeamAssignModes.RoundRobin, lead);

		[Fact]
		public async Task A_teamless_typed_task_joins_its_types_team_and_waits_a_day_there()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10));
			var team = await TeamAsync(host, TaskTeamAssignModes.None, null, 10);
			host.Seed.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Hr.ProbationReview", NameAr = "x", Module = "Hr", DefaultTeamId = team.ID, CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			var orphan = await TaskAsync(host, null, 500, type: "Hr.ProbationReview");
			var untyped = await TaskAsync(host, null, 500);
			var ev = new RecordingEvents();

			var r = await Sweep(host, ev).SweepAsync(Co);

			Assert.Equal(1, r.Adopted);
			Assert.Equal(0, r.Distributed);
			var row = await Row(host, orphan.ID);
			Assert.Equal(team.ID, row.AssigneeTeamId);
			Assert.Equal(0, row.AssigneeEmployeeId);
			Assert.Null((await Row(host, untyped.ID)).AssigneeTeamId);
			Assert.Equal(new[] { TaskEvents.AssignedToTeam }, ev.Recorded.Select(e => e.EventType));
		}

		[Fact]
		public async Task Saving_a_team_takes_over_task_types_and_unticking_releases_them()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10));
			await host.Seed.SaveChangesAsync();
			var admin = new TaskTeamAdminService(host.Db, _ => false);

			var made = await admin.SaveAsync(Co, new TaskTeamSaveInput
			{
				NameAr = "فريق الموارد البشرية", Mode = TaskTeamAssignModes.None, MemberIds = new() { 10 },
				TypeCodes = new() { TaskTypeCatalogue.WorkOrderProduction },
			});
			Assert.True(made.Ok);
			var type = await host.Db.TaskTypes.AsNoTracking().SingleAsync(t => t.CompanyId == Co && t.Code == TaskTypeCatalogue.WorkOrderProduction);
			Assert.Equal(made.Id, type.DefaultTeamId);

			var bad = await admin.SaveAsync(Co, new TaskTeamSaveInput
			{ Id = made.Id, NameAr = "فريق الموارد البشرية", Mode = TaskTeamAssignModes.None, MemberIds = new() { 10 }, TypeCodes = new() { "No.Such.Type" } });
			Assert.True(bad.Errors.ContainsKey("typeCodes"));

			var cleared = await admin.SaveAsync(Co, new TaskTeamSaveInput
			{ Id = made.Id, NameAr = "فريق الموارد البشرية", Mode = TaskTeamAssignModes.None, MemberIds = new() { 10 }, TypeCodes = new() });
			Assert.True(cleared.Ok);
			Assert.Null((await host.Db.TaskTypes.AsNoTracking().SingleAsync(t => t.ID == type.ID)).DefaultTeamId);
		}

		// The team list's "waiting" is what «وزّع الطابور الآن» hands out: the queue AND the team's types still outside any
		// queue. Without the second part a newly routed type showed 0 and the button did not appear at all.
		[Fact]
		public async Task A_teams_waiting_count_includes_its_types_still_outside_any_queue()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(10));
			var team = await TeamAsync(host, TaskTeamAssignModes.None, 10, 10);
			host.Seed.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Sales.DeliveryInvoicing", NameAr = "y", Module = "Sales", DefaultTeamId = team.ID, CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			await TaskAsync(host, team.ID, 1);                                   // in the queue
			await TaskAsync(host, null, 1, type: "Sales.DeliveryInvoicing");    // outside it, the team's type
			await TaskAsync(host, null, 1, type: "Hr.ProbationReview");         // outside it, nobody's type

			var (rows, _) = await new TaskTeamAdminService(host.Db, _ => false).ListAsync(Co, null, 1, 20);
			Assert.Equal((2, 1), (rows.Single(r => r.Id == team.ID).Waiting, rows.Single(r => r.Id == team.ID).Open));
		}
	}
}
