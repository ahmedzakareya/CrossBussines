using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.17 (market gap #1, owner 2026-12-13 «موافق»): no-code automation rules.
	//   · a rule is validated against its company before it is saved; a bad one saves NOTHING;
	//   · a matching task gets every action, through the bulk path (same events as by hand) and the task notifier;
	//   · a task that does not match leaves no run row; an inactive or deleted rule never runs;
	//   · one (rule, event) acts once; the loop guard stops a rule re-acting on one task inside the window;
	//   · a rule never touches another company's task;
	//   · the consumer only listens to Task.* events, and tasks the orchestration projects get «Created» too.
	public class TasksHubAutomationTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private sealed class Clock { public DateTime Now = DateTime.UtcNow; }

		private static TaskAutomationService Svc(OrchestrationFixture f, Clock? clock = null)
		{
			var accessor = new StubContextAccessor(new BusinessContext { CompanyId = Co, EmployeeId = 0, UserId = "system", Source = BusinessContextSource.System });
			var publisher = new TaskCalendarEventPublisher(new BusinessEventService(f.Db, new EntityRegistry(f.Db), accessor, NullLogger<BusinessEventService>.Instance));
			var notify = new TaskNotificationService(f.Db, new UatRecordingNotificationService(f.Db));
			var bulk = new TaskBulkService(f.Db, f.Tasks, publisher, notify);
			clock ??= new Clock();
			return new TaskAutomationService(f.Db, bulk, notify, () => clock.Now);
		}

		private static TaskItem Add(OrchestrationFixture f, int company = Co, string type = "Ops.Check", string priority = "Normal", string status = "New")
		{
			var t = new TaskItem { CompanyId = company, Title = "مهمة " + Guid.NewGuid().ToString("N")[..4], AssigneeEmployeeId = 0, CreatedByEmployeeId = 0,
				Status = status, Priority = priority, TaskTypeCode = type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(t); f.Db.SaveChanges();
			return t;
		}

		private static void AddType(OrchestrationFixture f, string code, int company = Co)
		{
			f.Db.TaskTypes.Add(new TaskType { CompanyId = company, Code = code, NameAr = code, Module = "Ops", IsActive = true, CreatedAt = DateTime.UtcNow });
			f.Db.SaveChanges();
		}

		private static TaskItem Read(OrchestrationFixture f, int id) => f.Db.TaskItems.AsNoTracking().Single(t => t.ID == id);
		private static TaskAutomationEvent Created(TaskItem t, Guid? uid = null) =>
			new(t.CompanyId, t.ID, TaskAutomationTriggers.Created, TaskEvents.Created, uid ?? Guid.NewGuid());

		[Fact]
		public async Task A_bad_rule_is_refused_field_by_field_and_saves_nothing()
		{
			using var f = new OrchestrationFixture();
			var other = f.AddEmployee(OrchestrationFixture.CompanyB, "other");
			var svc = Svc(f);

			var r = await svc.SaveAsync(Co, new TaskAutomationInput { Trigger = "Sometimes" }, 1);
			Assert.False(r.Ok);
			Assert.Contains("nameAr", r.Errors.Keys); Assert.Contains("trigger", r.Errors.Keys); Assert.Contains("actions", r.Errors.Keys);

			r = await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "س", Trigger = TaskAutomationTriggers.Created, CondStatus = "Done",
				CondTaskTypeCode = "No.Such", ActAssigneeEmployeeId = other.ID, ActDueWorkingDays = "abc" }, 1);
			Assert.Equal(new[] { "actAssignee", "actDue", "condStatus", "condType" }, r.Errors.Keys.OrderBy(k => k, StringComparer.Ordinal));

			// A status rule that sets the very status that starts it would only feed itself.
			r = await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "س", Trigger = TaskAutomationTriggers.StatusChanged, CondStatus = "Done", ActStatus = "Done" }, 1);
			Assert.Contains("actStatus", r.Errors.Keys);

			Assert.Empty(f.Db.TaskAutomationRules.AsNoTracking());
		}

		[Fact]
		public async Task A_matching_task_gets_every_action_and_a_non_matching_one_leaves_no_row()
		{
			using var f = new OrchestrationFixture();
			AddType(f, "Ops.Check");
			var lead = f.AddEmployee(Co, "lead"); var boss = f.AddEmployee(Co, "boss");
			var svc = Svc(f);
			var saved = await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "فحص عاجل", IsActive = true, Trigger = TaskAutomationTriggers.Created,
				CondTaskTypeCode = "Ops.Check", CondPriority = "Normal", ActPriority = "High", ActAssigneeEmployeeId = lead.ID,
				ActDueWorkingDays = "0", ActNotifyEmployeeId = boss.ID }, 1);
			Assert.True(saved.Ok, string.Join(",", saved.Errors.Keys));

			var hit = Add(f); var miss = Add(f, type: "Ops.Other");
			Assert.Equal(1, await svc.RunForEventAsync(Created(hit)));
			Assert.Equal(0, await svc.RunForEventAsync(Created(miss)));

			var t = Read(f, hit.ID);
			Assert.Equal(("High", lead.ID, (DateTime?)DateTime.Today), (t.Priority, t.AssigneeEmployeeId, t.DueDate?.Date));
			Assert.Equal("Normal", Read(f, miss.ID).Priority);

			// The assignee change went through the same path as by hand: the Task.Assigned event was recorded.
			Assert.True(f.Db.BusinessEvents.AsNoTracking().Any(e => e.EventType == TaskEvents.Assigned && e.EntityId == hit.ID));
			// The notice reached the person the rule names (and the new assignee heard of the assignment).
			Assert.True(f.Db.Notifications.AsNoTracking().Any(n => n.RecipientEmployeeID == boss.ID && n.DedupKey != null && n.DedupKey.Contains(TaskNotificationKinds.Automation)));

			var run = f.Db.TaskAutomationRuns.AsNoTracking().Single();
			Assert.Equal((saved.Id, hit.ID, TaskAutomationOutcomes.Applied), (run.RuleId, run.TaskId, run.Outcome));
		}

		[Fact]
		public async Task One_event_acts_once_and_the_loop_guard_stops_a_rule_re_acting_inside_the_window()
		{
			using var f = new OrchestrationFixture();
			var clock = new Clock();
			var svc = Svc(f, clock);
			await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "رفع", IsActive = true, Trigger = TaskAutomationTriggers.Assigned, ActPriority = "Urgent" }, 1);
			var t = Add(f);
			var uid = Guid.NewGuid();
			var ev = new TaskAutomationEvent(Co, t.ID, TaskAutomationTriggers.Assigned, TaskEvents.Assigned, uid);

			Assert.Equal(1, await svc.RunForEventAsync(ev));
			Assert.Equal(0, await svc.RunForEventAsync(ev));                          // redelivered: no second row
			Assert.Single(f.Db.TaskAutomationRuns.AsNoTracking());

			// Someone lowers the priority; a new event inside the window meets the guard, not the action.
			f.Db.TaskItems.Where(x => x.ID == t.ID).ExecuteUpdate(s => s.SetProperty(x => x.Priority, "Low"));
			clock.Now = clock.Now.AddMinutes(2);
			Assert.Equal(0, await svc.RunForEventAsync(ev with { EventUid = Guid.NewGuid() }));
			Assert.Equal("Low", Read(f, t.ID).Priority);
			Assert.Contains(f.Db.TaskAutomationRuns.AsNoTracking(), r => r.Outcome == TaskAutomationOutcomes.LoopGuard);

			// Past the window it acts again.
			clock.Now = clock.Now.Add(TaskAutomationService.LoopWindow);
			Assert.Equal(1, await svc.RunForEventAsync(ev with { EventUid = Guid.NewGuid() }));
			Assert.Equal("Urgent", Read(f, t.ID).Priority);
		}

		[Fact]
		public async Task Inactive_deleted_and_other_company_rules_never_act()
		{
			using var f = new OrchestrationFixture();
			var svc = Svc(f);
			var off = await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "متوقفة", IsActive = false, Trigger = TaskAutomationTriggers.Created, ActPriority = "High" }, 1);
			var gone = await svc.SaveAsync(Co, new TaskAutomationInput { NameAr = "محذوفة", IsActive = true, Trigger = TaskAutomationTriggers.Created, ActPriority = "High" }, 1);
			Assert.True(await svc.DeleteAsync(Co, gone.Id, 1));
			Assert.False(await svc.DeleteAsync(OrchestrationFixture.CompanyB, off.Id, 1));   // not B's to delete
			await svc.SaveAsync(OrchestrationFixture.CompanyB, new TaskAutomationInput { NameAr = "شركة أخرى", IsActive = true, Trigger = TaskAutomationTriggers.Created, ActPriority = "Urgent" }, 1);

			var mine = Add(f);
			Assert.Equal(0, await svc.RunForEventAsync(Created(mine)));
			Assert.Equal("Normal", Read(f, mine.ID).Priority);

			// B's rule, handed an event that claims company B for a company-A task, finds no task.
			Assert.Equal(0, await svc.RunForEventAsync(new TaskAutomationEvent(OrchestrationFixture.CompanyB, mine.ID, TaskAutomationTriggers.Created, TaskEvents.Created, Guid.NewGuid())));
			Assert.Equal("Normal", Read(f, mine.ID).Priority);
			Assert.Empty(f.Db.TaskAutomationRuns.AsNoTracking());

			var (rows, total) = await svc.ListAsync(Co, null, 1, 10);
			Assert.Equal((1, "متوقفة"), (total, rows.Single().Rule.NameAr));
		}

		private sealed class CountingAutomation : ITaskAutomationService
		{
			public List<TaskAutomationEvent> Seen { get; } = new();
			public Task<int> RunForEventAsync(TaskAutomationEvent e, CancellationToken ct = default) { Seen.Add(e); return Task.FromResult(0); }
			public Task<(List<TaskAutomationView> Rows, int Total)> ListAsync(int c, string? q, int p, int s, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<TaskAutomationRule?> GetAsync(int c, int id, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<TaskAutomationOptions> OptionsAsync(int c, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<TaskAutomationSaveResult> SaveAsync(int c, TaskAutomationInput i, int a, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<bool> DeleteAsync(int c, int id, int a, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(List<TaskAutomationRunRow> Rows, int Total)> RunsAsync(int c, int? r, int p, int s, CancellationToken ct = default) => throw new NotSupportedException();
		}

		private static BusinessEventEnvelope Envelope(string entity, string type, int id = 7) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type, Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor(), Context = new BusinessEventContext { CompanyId = Co }, PayloadVersion = 1,
			Visibility = BusinessEventVisibility.Internal, OccurredAt = DateTime.UtcNow,
		};

		[Fact]
		public async Task The_consumer_listens_to_task_events_only_and_projected_tasks_get_their_own_created_key()
		{
			var seen = new CountingAutomation();
			var consumer = new TaskAutomationConsumer(seen);
			Assert.Equal(BusinessEventConsumers.TaskAutomation, consumer.Consumer);
			Assert.Contains(BusinessEventConsumers.TaskAutomation, BusinessEventConsumers.Registered);

			await consumer.HandleAsync(Envelope("SalesInvoice", "SalesInvoice.Created"));
			await consumer.HandleAsync(Envelope(EntityRegistry.Task, TaskEvents.DueDateChanged));
			await consumer.HandleAsync(Envelope(EntityRegistry.Task, TaskEvents.Reassigned, 9));
			await consumer.HandleAsync(Envelope(EntityRegistry.Task, TaskEvents.Completed, 9));
			Assert.Equal(new[] { (9, TaskAutomationTriggers.Assigned), (9, TaskAutomationTriggers.Completed) }, seen.Seen.Select(e => (e.TaskId, e.Trigger)));

			// One source event may project two tasks: each gets its own, repeatable key.
			var src = Guid.NewGuid();
			Assert.Equal(TaskOrchestrationConsumer.DerivedUid(src, 1), TaskOrchestrationConsumer.DerivedUid(src, 1));
			Assert.NotEqual(TaskOrchestrationConsumer.DerivedUid(src, 1), TaskOrchestrationConsumer.DerivedUid(src, 2));
			Assert.NotEqual(src, TaskOrchestrationConsumer.DerivedUid(src, 1));
		}
	}
}
