using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Tests.TestSupport;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub, section 4 of docs/CrossBuy_Tasks_Hub_Design.md: team assignment, the team queue, claim,
	// auto-pick, and the visibility a team grants. Each rule is asserted on BOTH sides where it has two
	// (the list predicate and the per-task check), because the two drifting apart is the failure that
	// matters most here.
	public class TasksHubAssignmentTests
	{
		private const int Co = 1;
		private const int OtherCo = 2;

		private sealed class RecordingEvents : IBusinessEventService
		{
			public readonly List<BusinessEventRecord> Recorded = new();
			public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
			{ Recorded.Add(record); return Task.FromResult((long)Recorded.Count); }
			public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored)
				=> throw new InvalidOperationException("not used");
		}

		private sealed class AllowAllProvider : IPlatformPermissionProvider
		{
			public Task<PermissionDecision> CanAsync(BusinessContext c, string entityType, int entityId, string action,
				CancellationToken ct = default) => Task.FromResult(PermissionDecision.Allow("test"));
		}

		private static Employee Emp(int id, int companyId) => new()
		{
			ID = id, FirstName = "T", LastName = "T", FullName = "emp" + id, FullNameEn = "emp" + id,
			EmpCompanyID = companyId, IsActive = true, Address = "-", PhoneNumber = "-",
			Email = $"e{id}@example.com", ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
		};

		private static BusinessContext Ctx(int employeeId, int companyId = Co) => new()
		{
			CompanyId = companyId, EmployeeId = employeeId, UserId = "user-" + employeeId,
			Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid(),
		};

		private static TasksAccessService Access(PlatformTestHost host)
		{
			var provider = new AllowAllProvider();
			return new TasksAccessService(host.Db,
				new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance),
				new OrgHierarchy(host.Db, NullLogger<OrgHierarchy>.Instance, host.HostBypass()),
				() => provider, NullLogger<TasksAccessService>.Instance);
		}

		// Team 1 in company 1: members 10 and 11, lead 12 (lead only, no member row).
		private static async Task<(TaskTeam team, TaskItem task)> SeedAsync(PlatformTestHost host, string mode = TaskTeamAssignModes.None)
		{
			host.Seed.Employee.AddRange(Emp(10, Co), Emp(11, Co), Emp(12, Co), Emp(13, Co), Emp(20, OtherCo));
			var team = new TaskTeam { CompanyId = Co, NameAr = "فريق الطوارئ", NameEn = "ER team", LeadEmployeeId = 12, AutoAssignMode = mode, CreatedAt = DateTime.UtcNow };
			host.Seed.TaskTeams.Add(team);
			await host.Seed.SaveChangesAsync();
			host.Seed.TaskTeamMembers.AddRange(
				new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = 10, CreatedAt = DateTime.UtcNow },
				new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = 11, CreatedAt = DateTime.UtcNow });
			var task = new TaskItem { CompanyId = Co, Title = "t", AssigneeEmployeeId = 0, CreatedByEmployeeId = 13, Status = "New", CreatedAt = DateTime.UtcNow };
			host.Seed.TaskItems.Add(task);
			await host.Seed.SaveChangesAsync();
			return (team, task);
		}

		private static TaskAssignmentService Svc(PlatformTestHost host, RecordingEvents ev, Func<int, bool>? online = null)
			=> new(host.Db, ev, null, online ?? (_ => false));

		[Fact]
		public async Task A_team_in_queue_mode_leaves_the_task_unassigned_and_records_one_team_event()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			var ev = new RecordingEvents();

			var r = await Svc(host, ev).AssignToTeamAsync(Co, task.ID, team.ID, actorEmployeeId: 13);

			Assert.True(r.Ok);
			Assert.Equal(0, r.AssigneeEmployeeId);
			var row = await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID);
			Assert.Equal(team.ID, row.AssigneeTeamId);
			Assert.Equal(0, row.AssigneeEmployeeId);
			Assert.Equal(new[] { TaskEvents.AssignedToTeam }, ev.Recorded.Select(e => e.EventType));
		}

		[Fact]
		public async Task Only_a_member_of_that_team_can_claim_and_only_once()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			var ev = new RecordingEvents();
			var svc = Svc(host, ev);
			await svc.AssignToTeamAsync(Co, task.ID, team.ID, 13);

			var outsider = await svc.ClaimAsync(Co, task.ID, 13);
			var first = await svc.ClaimAsync(Co, task.ID, 10);
			var second = await svc.ClaimAsync(Co, task.ID, 11);

			Assert.False(outsider.Ok);
			Assert.True(first.Ok);
			Assert.False(second.Ok);
			var row = await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID);
			Assert.Equal(10, row.AssigneeEmployeeId);
			Assert.Single(ev.Recorded, e => e.EventType == TaskEvents.Claimed);
		}

		[Fact]
		public async Task A_team_of_another_company_is_refused_even_when_the_id_is_given()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);

			var r = await Svc(host, new RecordingEvents()).AssignToTeamAsync(OtherCo, task.ID, team.ID, 20);

			Assert.False(r.Ok);
			Assert.Null((await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID)).AssigneeTeamId);
		}

		[Fact]
		public async Task Round_robin_prefers_online_members_and_moves_on_each_time()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, _) = await SeedAsync(host, TaskTeamAssignModes.RoundRobin);
			var ev = new RecordingEvents();

			// Nobody online: everyone is eligible, in turn.
			var svc = Svc(host, ev);
			var picks = new List<int>();
			for (int i = 0; i < 3; i++)
			{
				var t = new TaskItem { CompanyId = Co, Title = "rr" + i, CreatedByEmployeeId = 13, Status = "New", CreatedAt = DateTime.UtcNow };
				host.Seed.TaskItems.Add(t); await host.Seed.SaveChangesAsync();
				picks.Add((await svc.AssignToTeamAsync(Co, t.ID, team.ID, 13)).AssigneeEmployeeId);
			}
			Assert.Equal(new[] { 10, 11, 10 }, picks);

			// Only 11 online: 11 is picked even though 10 is next in turn.
			var onlineSvc = Svc(host, ev, id => id == 11);
			var t2 = new TaskItem { CompanyId = Co, Title = "on", CreatedByEmployeeId = 13, Status = "New", CreatedAt = DateTime.UtcNow };
			host.Seed.TaskItems.Add(t2); await host.Seed.SaveChangesAsync();
			Assert.Equal(11, (await onlineSvc.AssignToTeamAsync(Co, t2.ID, team.ID, 13)).AssigneeEmployeeId);
		}

		[Fact]
		public async Task Least_load_picks_the_member_with_fewer_open_tasks()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host, TaskTeamAssignModes.LeastLoad);
			host.Seed.TaskItems.AddRange(
				new TaskItem { CompanyId = Co, Title = "a", AssigneeEmployeeId = 10, CreatedByEmployeeId = 13, Status = "New", CreatedAt = DateTime.UtcNow },
				new TaskItem { CompanyId = Co, Title = "b", AssigneeEmployeeId = 10, CreatedByEmployeeId = 13, Status = "InProgress", CreatedAt = DateTime.UtcNow },
				new TaskItem { CompanyId = Co, Title = "c", AssigneeEmployeeId = 11, CreatedByEmployeeId = 13, Status = "Done", CreatedAt = DateTime.UtcNow });
			await host.Seed.SaveChangesAsync();

			var r = await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);

			Assert.Equal(11, r.AssigneeEmployeeId);   // 10 has two open tasks; 11's only task is Done
		}

		[Fact]
		public async Task A_member_sees_the_queued_task_in_the_list_AND_on_the_task_but_cannot_complete_it_before_claiming()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);
			var access = Access(host);
			var target = new PermissionTarget { CompanyId = Co, TaskId = task.ID };

			// List side: the Own predicate plus the caller's teams, as TaskReadAuthorizer passes them.
			var teams = await TaskTeamMembership.TeamIdsOf(host.Db, Co, 10).ToListAsync();
			var listed = await host.Db.TaskItems.WithinScope(AccessScope.Own(Co), 10, teams).Select(t => t.ID).ToListAsync();
			// Row side.
			bool canRead = await access.CanAsync(Ctx(10), TasksActions.Read, target);
			bool canComplete = await access.CanAsync(Ctx(10), TasksActions.Complete, target);

			Assert.Contains(task.ID, listed);
			Assert.True(canRead);
			Assert.False(canComplete);
		}

		[Fact]
		public async Task A_non_member_sees_the_queued_task_on_neither_side()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			host.Seed.Employee.Add(Emp(14, Co)); await host.Seed.SaveChangesAsync();
			await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);

			var teams = await TaskTeamMembership.TeamIdsOf(host.Db, Co, 14).ToListAsync();
			var listed = await host.Db.TaskItems.WithinScope(AccessScope.Own(Co), 14, teams).Select(t => t.ID).ToListAsync();
			bool canRead = await Access(host).CanAsync(Ctx(14), TasksActions.Read, new PermissionTarget { CompanyId = Co, TaskId = task.ID });

			Assert.Empty(teams);
			Assert.DoesNotContain(task.ID, listed);
			Assert.False(canRead);
		}

		[Fact]
		public async Task The_team_lead_may_reassign_within_the_team_a_member_may_not()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);
			var access = Access(host);
			var target = new PermissionTarget { CompanyId = Co, TaskId = task.ID };

			Assert.True(await access.CanAsync(Ctx(12), TasksActions.Reassign, target));
			Assert.False(await access.CanAsync(Ctx(10), TasksActions.Reassign, target));
		}

		[Fact]
		public async Task A_queued_task_tells_every_member_and_the_lead_once_never_the_actor_or_another_company()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			// A stray member row of ANOTHER company pointing at this team must never receive the title.
			host.Seed.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = OtherCo, TeamId = team.ID, EmployeeId = 20, CreatedAt = DateTime.UtcNow });
			await host.Seed.SaveChangesAsync();
			var sink = new UatRecordingNotificationService(host.Db);
			var notify = new TaskNotificationService(host.Db, sink);
			var svc = new TaskAssignmentService(host.Db, new RecordingEvents(), notify, _ => false);

			// Member 10 puts the task in the queue: 11 and lead 12 are told; 10 is the actor; 20 never.
			var r = await svc.AssignToTeamAsync(Co, task.ID, team.ID, actorEmployeeId: 10);
			Assert.True(r.Ok);
			Assert.Equal(new[] { 11, 12 }, sink.Sent.Where(n => n.Type == TaskNotificationKinds.QueuedForTeam)
				.Select(n => n.RecipientEmployeeId).OrderBy(x => x));

			// A retry of the SAME queue entry (same correlation) delivers nothing new.
			var corr = Guid.NewGuid();
			var first = await notify.TaskQueuedForTeamAsync(task.ID, 10, corr);
			await host.Db.SaveChangesAsync();
			var again = await notify.TaskQueuedForTeamAsync(task.ID, 10, corr);
			Assert.Equal(2, first.Count(o => o.Delivered));
			Assert.DoesNotContain(again, o => o.Delivered);

			// Once someone holds the task it is no longer queued: nobody is told.
			await svc.ClaimAsync(Co, task.ID, 11);
			Assert.Empty(await notify.TaskQueuedForTeamAsync(task.ID, 10, Guid.NewGuid()));
		}
		[Fact]
		public async Task Team_admin_refuses_people_of_another_company_and_a_duplicate_name_each_under_its_field()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, _) = await SeedAsync(host);
			var admin = new TaskTeamAdminService(host.Db, _ => false);

			var r = await admin.SaveAsync(Co, new TaskTeamSaveInput { NameAr = "فريق الطوارئ", LeadEmployeeId = 20, MemberIds = new() { 10, 20 }, Mode = "None" });

			Assert.False(r.Ok);
			Assert.Equal(new[] { "leadEmployeeId", "memberIds", "nameAr" }, r.Errors.Keys.OrderBy(k => k, StringComparer.Ordinal));
			Assert.Equal(1, await host.Db.TaskTeams.CountAsync());
		}

		[Fact]
		public async Task Team_admin_will_not_switch_off_a_team_with_tasks_waiting_in_its_queue()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);
			var admin = new TaskTeamAdminService(host.Db, _ => false);

			var off = await admin.SaveAsync(Co, new TaskTeamSaveInput { Id = team.ID, NameAr = team.NameAr, MemberIds = new() { 10, 11 }, Mode = "None", IsActive = false });
			Assert.False(off.Ok);
			Assert.True(off.Errors.ContainsKey("isActive"));

			// Once a member holds it, the queue is empty and the team may be switched off.
			await Svc(host, new RecordingEvents()).ClaimAsync(Co, task.ID, 10);
			var ok = await admin.SaveAsync(Co, new TaskTeamSaveInput { Id = team.ID, NameAr = team.NameAr, MemberIds = new() { 10, 11 }, Mode = "None", IsActive = false });
			Assert.True(ok.Ok);
		}

		[Fact]
		public async Task Team_admin_replaces_the_member_set_and_lists_the_queue_counts()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var (team, task) = await SeedAsync(host);
			await Svc(host, new RecordingEvents()).AssignToTeamAsync(Co, task.ID, team.ID, 13);
			var admin = new TaskTeamAdminService(host.Db, id => id == 13);

			var r = await admin.SaveAsync(Co, new TaskTeamSaveInput { Id = team.ID, NameAr = team.NameAr, LeadEmployeeId = 12, MemberIds = new() { 11, 13 }, Mode = TaskTeamAssignModes.LeastLoad });
			Assert.True(r.Ok);
			Assert.Equal(new[] { 11, 13 }, await host.Db.TaskTeamMembers.Where(m => m.TeamId == team.ID).Select(m => m.EmployeeId).OrderBy(x => x).ToListAsync());

			var (rows, total) = await admin.ListAsync(Co, "الطوارئ", 1, 20);
			Assert.Equal(1, total);
			var row = Assert.Single(rows);
			Assert.Equal(1, row.Waiting);
			Assert.Equal(13, row.Members[0].Id);   // online first
			Assert.Equal(12, row.Lead?.Id);
			Assert.Empty((await admin.ListAsync(OtherCo, null, 1, 20)).Rows);
		}
	}
}
