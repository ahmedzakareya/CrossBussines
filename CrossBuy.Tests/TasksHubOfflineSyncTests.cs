using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.Communication;
using CrossBuy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.21 (owner 2026-12-14 «yes» to the offline prototype): what the phone did with no connection.
	// REAL: TaskService (and the business events it records), TaskRelationsService, TimesheetService, the
	// communication platform's comments, and the receipts table with its unique index — all on one database.
	// DOUBLED: ITasksAccessService only (allow-list per action, company still checked), so a refusal is a refusal
	// for the reason the test means. Every "nothing happened" assertion sits next to a control where it did.
	public class TasksHubOfflineSyncTests
	{
		private const int Co = CommunicationTestHost.CompanyId, Me = CommunicationTestHost.Author, Boss = CommunicationTestHost.Manager, Other = CommunicationTestHost.Colleague;

		private sealed class Access : ITasksAccessService
		{
			public readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { TasksActions.Read, TasksActions.Edit, TasksActions.Complete, TasksActions.Create };
			public Task<bool> CanAsync(BusinessContext c, string action, PermissionTarget? target = null, CancellationToken ct = default)
				=> Task.FromResult(c.CompanyId == Co && Allowed.Contains(action));
			public Task<AccessScope> ResolveScopeAsync(BusinessContext c, string action, CancellationToken ct = default)
				=> Task.FromResult(new AccessScope { Breadth = AccessBreadth.None, CompanyId = c.CompanyId });
		}

		private sealed class Services : IServiceProvider
		{
			private readonly Dictionary<Type, object> _map = new();
			public void Add<T>(T impl) where T : notnull => _map[typeof(T)] = impl;
			public object? GetService(Type t) => _map.TryGetValue(t, out var v) ? v : null;
		}

		/// Whoever is signed in for the request: the business event names them as its actor, as in production.
		private sealed class Who : IBusinessContextAccessor
		{
			public BusinessContext Current = Ctx();
			public Task<BusinessContext> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(Current);
			public Task<BusinessContext?> TryGetCurrentAsync(CancellationToken ct = default) => Task.FromResult<BusinessContext?>(Current);
		}

		private sealed class World : IDisposable
		{
			public readonly Who SignedIn = new();
			public readonly CommunicationTestHost Host = new();
			public readonly Access Access = new();
			public readonly ITaskService Tasks;
			public World()
			{
				var events = new BusinessEventService(Host.Db, new EntityRegistry(Host.Db), SignedIn, NullLogger<BusinessEventService>.Instance);
				Tasks = new TaskService(Host.Db, new TaskCalendarEventPublisher(events), new TaskNotificationService(Host.Db, new UatRecordingNotificationService(Host.Db)));
			}
			public TaskOfflineSyncService Sync()
			{
				var sp = new Services();
				sp.Add<ICommCommentService>(Host.Comments());
				return new TaskOfflineSyncService(Host.Db, Access, Tasks, new TaskRelationsService(Host.Db, Tasks), new TimesheetService(Host.Db), sp);
			}
			public int Seed(int assignee = Me, string status = "InProgress")
			{
				var t = new TaskItem { CompanyId = Co, Title = "جرد رف الأدوية المبرّدة", AssigneeEmployeeId = assignee, CreatedByEmployeeId = Boss, Status = status, Priority = "Normal", CreatedAt = DateTime.UtcNow.AddDays(-1) };
				Host.Db.TaskItems.Add(t); Host.Db.SaveChanges();
				return t.ID;
			}
			public Models.Context.CrossDbContext Fresh() => Host.NewContext();
			public void Dispose() => Host.Dispose();
		}

		private static BusinessContext Ctx(int employee = Me, int company = Co) => new()
		{ CompanyId = company, EmployeeId = employee, UserId = "user-" + employee, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		private static OfflineTaskAction Done(int taskId, DateTime at, DateTime baseAt, Guid? id = null) => new()
		{ Id = id ?? Guid.NewGuid(), Kind = OfflineTaskKinds.Status, TaskId = taskId, Status = TaskStatuses.Done, At = at, BaseAt = baseAt };

		[Fact]
		public async Task Control_done_on_the_phone_keeps_its_real_time_and_a_second_copy_is_done_once()
		{
			using var w = new World();
			int id = w.Seed();
			var read = DateTime.UtcNow.AddMinutes(-40);
			var doneAt = DateTime.UtcNow.AddMinutes(-30);
			var action = Done(id, doneAt, read);

			var first = Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { action }));
			Assert.Equal(OfflineTaskResults.Done, first.Result);
			var task = await w.Fresh().TaskItems.AsNoTracking().SingleAsync(t => t.ID == id);
			Assert.Equal("Done", task.Status);
			Assert.Equal(doneAt, task.CompletedAt!.Value, TimeSpan.FromSeconds(1));   // the phone's 09:12, not the send time

			// The answer was lost; the phone sends the same action again.
			var again = Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { action }));
			Assert.Equal(OfflineTaskResults.Duplicate, again.Result);
			var db = w.Fresh();
			Assert.Equal(1, await db.BusinessEvents.CountAsync(e => e.EntityId == id && e.EventType == "Task.Completed"));
			var receipt = await db.TaskSyncReceipts.SingleAsync();
			Assert.Equal((action.Id, TaskSyncOutcomes.Done, (int?)id), (receipt.ClientActionId, receipt.Outcome, receipt.TaskId));
		}

		[Fact]
		public async Task A_comment_written_offline_is_added_once_even_when_sent_twice()
		{
			using var w = new World();
			int id = w.Seed();
			var c = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Comment, TaskId = id, Body = "أُتلفت 10 علب وسُجّل المحضر", At = DateTime.UtcNow, BaseAt = DateTime.UtcNow.AddMinutes(-5) };
			Assert.Equal(OfflineTaskResults.Done, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { c })).Result);
			Assert.Equal(OfflineTaskResults.Duplicate, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { c })).Result);
			var bodies = await new CommDb(w.Fresh()).Comments.AsNoTracking().Select(x => x.Body).ToListAsync();
			Assert.Equal("أُتلفت 10 علب وسُجّل المحضر", Assert.Single(bodies));
		}

		[Fact]
		public async Task Someone_else_reassigning_after_the_phone_read_is_a_conflict_until_the_person_decides()
		{
			using var w = new World();
			int id = w.Seed();
			var read = DateTime.UtcNow.AddSeconds(-5);
			// While the phone is offline the manager moves the task to a colleague (the real service records Task.Reassigned).
			var t = await w.Host.Db.TaskItems.AsNoTracking().SingleAsync(x => x.ID == id);
			w.SignedIn.Current = Ctx(Boss);
			var (ok, err, _) = await w.Tasks.SaveAsync(Co, new TaskSaveInput { Id = id, Title = t.Title, AssigneeEmployeeId = Other, Priority = "Normal" }, Boss);
			Assert.True(ok, err);
			w.SignedIn.Current = Ctx();

			var comment = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Comment, TaskId = id, Body = "تعليقي", At = DateTime.UtcNow.AddSeconds(-3), BaseAt = read };
			var r = Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { comment }));
			Assert.Equal(OfflineTaskResults.Conflict, r.Result);
			Assert.Equal(Boss, r.Conflict!.ActorEmployeeId);
			Assert.Equal(Other, r.Conflict.AssigneeEmployeeId);
			Assert.Empty(await new CommDb(w.Fresh()).Comments.ToListAsync());     // nothing written
			Assert.Empty(await w.Fresh().TaskSyncReceipts.ToListAsync());          // and nothing remembered: it may still be sent

			comment.Force = true;   // «أضِف تعليقي للمهمة كما هي الآن»
			Assert.Equal(OfflineTaskResults.Done, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { comment })).Result);
			Assert.Single(await new CommDb(w.Fresh()).Comments.ToListAsync());
		}

		[Fact]
		public async Task My_own_changes_after_the_read_are_not_a_conflict()
		{
			using var w = new World();
			int id = w.Seed(status: "New");
			var read = DateTime.UtcNow.AddSeconds(-5);
			var start = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Status, TaskId = id, Status = TaskStatuses.InProgress, At = DateTime.UtcNow.AddSeconds(-4), BaseAt = read };
			var done = Done(id, DateTime.UtcNow.AddSeconds(-2), read);
			var rs = await w.Sync().ApplyAsync(Ctx(), new[] { start, done });
			Assert.All(rs, r => Assert.Equal(OfflineTaskResults.Done, r.Result));
			Assert.Equal("Done", (await w.Fresh().TaskItems.SingleAsync(x => x.ID == id)).Status);
		}

		[Fact]
		public async Task The_phone_clock_is_bounded_never_in_the_future_never_before_the_read()
		{
			var now = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
			var read = now.AddHours(-2);
			Assert.Equal(now, TaskOfflineSyncService.Bound(now.AddHours(5), read, now));
			Assert.Equal(read, TaskOfflineSyncService.Bound(read.AddHours(-3), read, now));
			Assert.Equal(now.AddDays(-TaskOfflineSyncService.MaxAgeDays), TaskOfflineSyncService.Bound(now.AddDays(-30), null, now));
			Assert.Equal(now.AddMinutes(-30), TaskOfflineSyncService.Bound(now.AddMinutes(-30), read, now));   // control: a true time stays
		}

		[Fact]
		public async Task An_offline_timer_logs_its_real_period_and_an_overlapping_one_is_refused_and_remembered()
		{
			using var w = new World();
			int id = w.Seed();
			var s = DateTime.UtcNow.AddMinutes(-70); var e = s.AddMinutes(58);
			var timer = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Timer, TaskId = id, StartedAt = s, EndedAt = e, At = e, BaseAt = s.AddMinutes(-1) };
			Assert.Equal(OfflineTaskResults.Done, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { timer })).Result);
			var line = await w.Fresh().TimesheetEntries.AsNoTracking().SingleAsync();
			Assert.Equal((0.97m, "Timer", id), (line.Hours, line.Source, line.TaskId));
			Assert.Equal(0.97m, (await w.Fresh().TaskItems.SingleAsync(x => x.ID == id)).ActualHours);

			var overlap = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Timer, TaskId = id, StartedAt = s.AddMinutes(10), EndedAt = e.AddMinutes(5), At = e, BaseAt = s.AddMinutes(-1) };
			var r = Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { overlap }));
			Assert.Equal(OfflineTaskResults.Failed, r.Result);
			Assert.Single(await w.Fresh().TimesheetEntries.ToListAsync());
			// A second copy of the refused action is answered from the receipt and never runs.
			Assert.Equal(OfflineTaskResults.Failed, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { overlap })).Result);
			Assert.Equal(TaskSyncOutcomes.Failed, (await w.Fresh().TaskSyncReceipts.SingleAsync(x => x.ClientActionId == overlap.Id)).Outcome);
		}

		[Fact]
		public async Task Offline_is_not_a_way_around_a_permission_or_a_company()
		{
			using var w = new World();
			int id = w.Seed();
			w.Access.Allowed.Remove(TasksActions.Complete);
			var r = Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { Done(id, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(-1)) }));
			Assert.Equal(OfflineTaskResults.Failed, r.Result);
			Assert.Equal("InProgress", (await w.Fresh().TaskItems.SingleAsync(x => x.ID == id)).Status);

			w.Access.Allowed.Add(TasksActions.Complete);
			// Another company's person names this task: it does not exist for them.
			var foreign = Assert.Single(await w.Sync().ApplyAsync(Ctx(CommunicationTestHost.OtherCompanyEmployee, CommunicationTestHost.OtherCompanyId),
				new[] { Done(id, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(-1)) }));
			Assert.Equal(OfflineTaskResults.Failed, foreign.Result);
			Assert.Equal("InProgress", (await w.Fresh().TaskItems.SingleAsync(x => x.ID == id)).Status);
			// Control: the same action by its holder goes through.
			Assert.Equal(OfflineTaskResults.Done, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { Done(id, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(-1)) })).Result);
		}

		[Fact]
		public async Task A_task_made_offline_is_for_oneself_and_a_sub_task_lands_under_its_parent()
		{
			using var w = new World();
			int parent = w.Seed();
			var create = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Create, Title = "تذكير: طلب ثلاجة جديدة", Priority = "High", At = DateTime.UtcNow };
			var sub = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.SubTask, TaskId = parent, Title = "صوّر الرف", At = DateTime.UtcNow, BaseAt = DateTime.UtcNow.AddMinutes(-1) };
			var rs = await w.Sync().ApplyAsync(Ctx(), new[] { create, sub });
			Assert.All(rs, r => Assert.Equal(OfflineTaskResults.Done, r.Result));
			var db = w.Fresh();
			var made = await db.TaskItems.SingleAsync(t => t.ID == (int)rs[0].ResultId!.Value);
			Assert.Equal((Me, "High", (int?)null), (made.AssigneeEmployeeId, made.Priority, made.ParentTaskId));
			var child = await db.TaskItems.SingleAsync(t => t.ID == (int)rs[1].ResultId!.Value);
			Assert.Equal(parent, child.ParentTaskId);

			var empty = new OfflineTaskAction { Id = Guid.NewGuid(), Kind = OfflineTaskKinds.Create, Title = "  " };
			Assert.Equal(OfflineTaskResults.Failed, Assert.Single(await w.Sync().ApplyAsync(Ctx(), new[] { empty })).Result);
		}
	}
}
