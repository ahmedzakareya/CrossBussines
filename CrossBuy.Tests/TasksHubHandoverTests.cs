using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub section 4b: handover of a long-running task. The task never moves until the receiver
	// accepts; the receiver may READ it meanwhile (list AND row) and nothing more; acceptance is atomic
	// and refuses a task that changed hands; a handed-over task leaves the per-assignee duration sample.
	public class TasksHubHandoverTests
	{
		private const int Co = 1, OtherCo = 2;
		private const int Holder = 10, Receiver = 11, Stranger = 12, Creator = 13, Foreign = 20;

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

		private static BusinessContext Ctx(int employeeId) => new()
		{
			CompanyId = Co, EmployeeId = employeeId, UserId = "user-" + employeeId,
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

		private static async Task<TaskItem> SeedAsync(PlatformTestHost host)
		{
			host.Seed.Employee.AddRange(Emp(Holder, Co), Emp(Receiver, Co), Emp(Stranger, Co), Emp(Creator, Co), Emp(Foreign, OtherCo));
			var task = new TaskItem { CompanyId = Co, Title = "مشروع طويل", AssigneeEmployeeId = Holder, CreatedByEmployeeId = Creator, Status = "InProgress", CreatedAt = DateTime.UtcNow };
			host.Seed.TaskItems.Add(task);
			await host.Seed.SaveChangesAsync();
			return task;
		}

		private const string Note = "أنجزت المرحلة الأولى، والملفات في مجلد المشروع.";

		private static TaskHandoverRequest Req(int taskId, int to = Receiver, string note = Note) => new() { TaskId = taskId, ToEmployeeId = to, Note = note, RemainingMinutes = 600 };

		[Fact]
		public async Task A_request_leaves_the_task_with_its_holder_and_lets_only_the_receiver_read_it_on_both_sides()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var task = await SeedAsync(host);
			var sink = new UatRecordingNotificationService(host.Db);
			var ev = new RecordingEvents();
			var svc = new TaskHandoverService(host.Db, ev, new TaskNotificationService(host.Db, sink));

			var r = await svc.RequestAsync(Co, Req(task.ID), Holder, actorSupervises: false);

			Assert.True(r.Ok);
			Assert.Equal(Holder, (await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID)).AssigneeEmployeeId);
			Assert.Equal(new[] { TaskEvents.HandoverRequested }, ev.Recorded.Select(e => e.EventType));
			Assert.Equal(new[] { Receiver }, sink.Sent.Where(n => n.Type == TaskNotificationKinds.HandoverRequested).Select(n => n.RecipientEmployeeId));

			var access = Access(host);
			var target = new PermissionTarget { CompanyId = Co, TaskId = task.ID };
			foreach (var (who, expected) in new[] { (Receiver, true), (Stranger, false) })
			{
				var offered = await TaskHandoverAccess.PendingTaskIdsFor(host.Db, Co, who).ToListAsync();
				var listed = await host.Db.TaskItems.WithinScope(AccessScope.Own(Co), who, null, offered).Select(t => t.ID).ToListAsync();
				Assert.Equal(expected, listed.Contains(task.ID));
				Assert.Equal(expected, await access.CanAsync(Ctx(who), TasksActions.Read, target));
			}
			// Reading to decide is not owning: the receiver cannot complete or edit before accepting.
			Assert.False(await access.CanAsync(Ctx(Receiver), TasksActions.Complete, target));
			Assert.False(await access.CanAsync(Ctx(Receiver), TasksActions.Edit, target));
		}

		[Fact]
		public async Task Each_bad_request_is_refused_under_its_own_field_and_a_second_pending_one_is_refused()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var task = await SeedAsync(host);
			var svc = new TaskHandoverService(host.Db, new RecordingEvents());

			var notHolder = await svc.RequestAsync(Co, Req(task.ID), Stranger, actorSupervises: false);
			var badNote = await svc.RequestAsync(Co, Req(task.ID, note: "قصير"), Holder, false);
			var toSelf = await svc.RequestAsync(Co, Req(task.ID, to: Holder), Holder, false);
			var toForeign = await svc.RequestAsync(Co, Req(task.ID, to: Foreign), Holder, false);
			var bySupervisor = await svc.RequestAsync(Co, Req(task.ID), Stranger, actorSupervises: true);
			var second = await svc.RequestAsync(Co, Req(task.ID, to: Creator), Holder, false);

			Assert.True(notHolder.Errors.ContainsKey("form"));
			Assert.True(badNote.Errors.ContainsKey("note"));
			Assert.True(toSelf.Errors.ContainsKey("toEmployeeId"));
			Assert.True(toForeign.Errors.ContainsKey("toEmployeeId"));
			Assert.True(bySupervisor.Ok);
			Assert.True(second.Errors.ContainsKey("form"));
			Assert.Equal(1, await host.Db.TaskHandovers.CountAsync());
		}

		[Fact]
		public async Task Only_the_receiver_accepts_and_the_task_moves_to_them_with_one_event()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var task = await SeedAsync(host);
			var ev = new RecordingEvents();
			var svc = new TaskHandoverService(host.Db, ev);
			var h = await svc.RequestAsync(Co, Req(task.ID), Holder, false);

			var byStranger = await svc.AcceptAsync(Co, h.HandoverId, Stranger);
			var byReceiver = await svc.AcceptAsync(Co, h.HandoverId, Receiver);
			var again = await svc.AcceptAsync(Co, h.HandoverId, Receiver);

			Assert.False(byStranger.Ok);
			Assert.True(byReceiver.Ok);
			Assert.False(again.Ok);
			Assert.Equal(Receiver, (await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID)).AssigneeEmployeeId);
			Assert.Single(ev.Recorded, e => e.EventType == TaskEvents.HandoverAccepted);
			Assert.Equal(TaskHandoverStatuses.Accepted, (await host.Db.TaskHandovers.AsNoTracking().SingleAsync()).Status);
		}

		[Fact]
		public async Task Accepting_a_task_that_changed_hands_meanwhile_moves_nothing_and_keeps_the_request_pending()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var task = await SeedAsync(host);
			var svc = new TaskHandoverService(host.Db, new RecordingEvents());
			var h = await svc.RequestAsync(Co, Req(task.ID), Holder, false);
			// A manager reassigned the task to someone else before the receiver answered.
			await host.Db.TaskItems.Where(t => t.ID == task.ID).ExecuteUpdateAsync(u => u.SetProperty(t => t.AssigneeEmployeeId, Creator));

			var r = await svc.AcceptAsync(Co, h.HandoverId, Receiver);

			Assert.False(r.Ok);
			Assert.Equal(Creator, (await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID)).AssigneeEmployeeId);
			Assert.Equal(TaskHandoverStatuses.Pending, (await host.Db.TaskHandovers.AsNoTracking().SingleAsync()).Status);
		}

		[Fact]
		public async Task Decline_needs_a_reason_the_task_stays_and_withdraw_belongs_to_the_requester_or_holder()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var task = await SeedAsync(host);
			var svc = new TaskHandoverService(host.Db, new RecordingEvents());
			var h1 = await svc.RequestAsync(Co, Req(task.ID), Holder, false);

			Assert.True((await svc.DeclineAsync(Co, h1.HandoverId, Receiver, "  ")).Errors.ContainsKey("reason"));
			Assert.True((await svc.DeclineAsync(Co, h1.HandoverId, Receiver, "عندي مهام عاجلة هذا الأسبوع")).Ok);
			Assert.Equal(Holder, (await host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == task.ID)).AssigneeEmployeeId);

			var h2 = await svc.RequestAsync(Co, Req(task.ID), Holder, false);
			Assert.True(h2.Ok);   // the declined one no longer blocks a new request
			Assert.False((await svc.WithdrawAsync(Co, h2.HandoverId, Receiver)).Ok);
			Assert.True((await svc.WithdrawAsync(Co, h2.HandoverId, Holder)).Ok);
			Assert.Empty(await svc.IncomingAsync(Co, Receiver));
		}

		[Fact]
		public async Task A_handed_over_task_leaves_the_assignee_sample_but_stays_in_the_company_sample()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
			var done = new List<TaskItem>();
			for (int i = 0; i < 10; i++)
				done.Add(new TaskItem { CompanyId = Co, Title = "d", Status = TaskStatuses.Done, TaskTypeCode = "Long", AssigneeEmployeeId = Receiver,
					CreatedByEmployeeId = Creator, CreatedAt = now.AddDays(-3).AddMinutes(-100), CompletedAt = now.AddDays(-3) });
			host.Seed.TaskItems.AddRange(done);
			await host.Seed.SaveChangesAsync();
			host.Seed.TaskHandovers.Add(new TaskHandover { CompanyId = Co, TaskId = done[0].ID, FromEmployeeId = Holder, ToEmployeeId = Receiver,
				RequestedByEmployeeId = Holder, Note = Note, Status = TaskHandoverStatuses.Accepted, RequestedAt = now.AddDays(-4) });
			await host.Seed.SaveChangesAsync();

			var b = await new TaskDurationStats(host.Db, () => now).BaselineAsync(Co, "Long", Receiver, null);

			// 9 personal samples are too few, so the company baseline (all 10) answers.
			Assert.Equal((TaskBaselines.Company, 10), (b.Baseline, b.SampleSize));
		}
	}
}
