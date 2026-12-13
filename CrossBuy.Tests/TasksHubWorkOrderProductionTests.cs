using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: a released work order opens one production task, due on its planned end; partial production moves
	// its progress; completion closes it without double-counting the WorkDone task; cancellation closes it as not-work.
	public class TasksHubWorkOrderProductionTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

		// same order as Program.cs: the WorkDone rule, then close, then open
		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new BusinessDocumentWorkRule(), new WorkOrderProductionCloseRule(), new WorkOrderProductionOpenRule() });

		private static BusinessEventEnvelope Event(string type, int id, int? actor, decimal produced = 0) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.ManufWorkOrder, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = ManufWorkOrderEventPayload.Version, Visibility = BusinessEventVisibility.Internal, OccurredAt = At,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(new ManufWorkOrderEventPayload
			{
				WorkOrderNumber = $"WO-{id:D5}", ItemId = 7, ItemName = "FG-1 — كعكة", ItemNameEn = "FG-1 — Cake",
				PlannedQuantity = 40m, CompletedQuantityAfter = produced,
				PlannedEndDate = new DateTime(2026, 12, 14), NewStatus = type == ManufWorkOrderEvents.Completed ? "Completed" : "Released",
			}, Web)),
		};

		private static List<TaskItem> Production(OrchestrationFixture f) =>
			f.TasksFor(Co).Where(t => t.TaskTypeCode == TaskTypeCatalogue.WorkOrderProduction).OrderBy(t => t.ID).ToList();

		[Fact]
		public async Task A_released_order_is_one_queue_task_that_tracks_progress_and_closes_on_completion_without_double_credit()
		{
			using var f = Fixture();
			var planner = f.AddEmployee(Co, "planner");
			var foreman = f.AddEmployee(Co, "foreman");

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Created, 8, planner.ID));   // a draft is planning, not work
			Assert.Empty(Production(f));

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Released, 8, planner.ID));
			var t = Assert.Single(Production(f));
			Assert.Equal("تنفيذ أمر تشغيل WO-00008: FG-1 — كعكة × 40", t.Title);
			Assert.Equal("Produce work order WO-00008: FG-1 — Cake × 40", t.TitleEn);
			Assert.Equal(0, t.AssigneeEmployeeId);                                  // the manufacturing queue
			Assert.Equal(new DateTime(2026, 12, 14), t.DueDate?.Date);

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Produced, 8, foreman.ID, produced: 10m));
			Assert.Equal(25, Production(f)[0].ProgressPct);

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Produced, 80, foreman.ID, produced: 30m));   // "8" must not match "80"
			Assert.Equal(25, Production(f)[0].ProgressPct);

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Completed, 8, foreman.ID, produced: 40m));
			var closed = Assert.Single(Production(f));
			Assert.Equal((TaskStatuses.Done, (bool?)false), (closed.Status, closed.CountsForProductivity));
			var done = Assert.Single(f.TasksFor(Co), x => x.TaskTypeCode == TaskTypeCatalogue.WorkOrderCompleted);
			Assert.Equal(foreman.ID, done.AssigneeEmployeeId);                     // the order is credited once, here
			Assert.NotEqual(false, done.CountsForProductivity);
		}

		[Fact]
		public async Task A_cancelled_order_closes_its_task_as_not_work()
		{
			using var f = Fixture();
			var owner = f.AddEmployee(Co, "owner");

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Released, 9, owner.ID));
			Assert.Single(Production(f));

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Cancelled, 9, owner.ID));
			var t = Assert.Single(Production(f));
			Assert.Equal((TaskStatuses.Done, (bool?)false), (t.Status, t.CountsForProductivity));
			Assert.DoesNotContain(f.TasksFor(Co), x => x.TaskTypeCode == TaskTypeCatalogue.WorkOrderCompleted);
		}

		[Fact]
		public async Task An_immediate_order_completed_from_draft_has_no_production_task_to_close()
		{
			using var f = Fixture();
			var who = f.AddEmployee(Co, "maker");
			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Completed, 10, who.ID, produced: 40m));
			Assert.Empty(Production(f));
			Assert.Single(f.TasksFor(Co), x => x.TaskTypeCode == TaskTypeCatalogue.WorkOrderCompleted);
		}

		// §9.29: an open order released before the rule existed (no event, no ledger row) gets its production task from
		// its current state, with its progress; an order that already has its task, a draft and a completed order get
		// nothing; a second pass makes nothing more.
		[Fact]
		public async Task Open_orders_without_their_task_get_it_once_from_their_current_state()
		{
			using var f = Fixture();
			var owner = f.AddEmployee(Co, "owner");
			var orders = new[]
			{
				new CrossBuy.Models.Context.Inventory.ManufWorkOrder { CompanyID = Co, WoNo = "WO-E1", Qty = 40m, ProducedQty = 10m, Status = "InProgress", PlannedEnd = new DateTime(2026, 12, 20) },
				new CrossBuy.Models.Context.Inventory.ManufWorkOrder { CompanyID = Co, WoNo = "WO-E2", Qty = 5m, Status = "Released" },
				new CrossBuy.Models.Context.Inventory.ManufWorkOrder { CompanyID = Co, WoNo = "WO-E3", Qty = 5m, Status = "Draft" },
				new CrossBuy.Models.Context.Inventory.ManufWorkOrder { CompanyID = Co, WoNo = "WO-E4", Qty = 5m, Status = "Completed" },
			};
			f.Db.ManufWorkOrders.AddRange(orders);
			await f.Db.SaveChangesAsync();
			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Released, orders[1].ID, owner.ID));   // WO-E2 already has its task
			Assert.Single(Production(f));

			int made = await WorkOrderProductionEnsure.EnsureAsync(f.Db, f.Orchestration, Co, () => At);

			Assert.Equal(1, made);
			var all = Production(f);
			Assert.Equal(2, all.Count);
			var t = Assert.Single(all, x => x.EntityId == orders[0].ID);
			Assert.Equal("تنفيذ أمر تشغيل WO-E1 × 40", t.Title);
			Assert.Equal((0, 25, new DateTime(2026, 12, 20)), (t.AssigneeEmployeeId, t.ProgressPct, t.DueDate!.Value.Date));
			Assert.Equal(0, await WorkOrderProductionEnsure.EnsureAsync(f.Db, f.Orchestration, Co, () => At));
			Assert.Equal(2, Production(f).Count);
		}

		// §9.29: a rule that creates a task straight into its type's team queue tells every member and the lead, once.
		[Fact]
		public async Task A_task_created_into_a_team_queue_notifies_the_team()
		{
			using var f = Fixture();
			var lead = f.AddEmployee(Co, "lead");
			var m1 = f.AddEmployee(Co, "m1");
			var m2 = f.AddEmployee(Co, "m2");
			var team = new TaskTeam { CompanyId = Co, NameAr = "فريق الإنتاج", LeadEmployeeId = lead.ID, AutoAssignMode = "None", IsActive = true, CreatedAt = At };
			f.Db.TaskTeams.Add(team);
			await f.Db.SaveChangesAsync();
			f.Db.TaskTeamMembers.AddRange(
				new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = m1.ID, CreatedAt = At },
				new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = m2.ID, CreatedAt = At });
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = TaskTypeCatalogue.WorkOrderProduction, NameAr = "تنفيذ أمر تشغيل", Module = "Manufacturing", DefaultTeamId = team.ID, CreatedAt = At });
			await f.Db.SaveChangesAsync();
			var sent = new CrossBuy.Tests.TestSupport.UatRecordingNotificationService(f.Db);
			var orchestration = new TaskOrchestrationService(f.Db,
				new ITaskOrchestrationRule[] { new WorkOrderProductionCloseRule(), new WorkOrderProductionOpenRule() },
				f.Tasks, f.Policies, notify: new CrossBuy.BL.TasksCalendar.TaskNotificationService(f.Db, sent));

			var e = Event(ManufWorkOrderEvents.Released, 11, lead.ID);
			await orchestration.ProjectAsync(e);
			await orchestration.ProjectAsync(e);   // a redelivery creates nothing and tells nobody again

			var t = Assert.Single(Production(f));
			Assert.Equal((0, (int?)team.ID), (t.AssigneeEmployeeId, t.AssigneeTeamId));
			Assert.Equal(new[] { lead.ID, m1.ID, m2.ID }.OrderBy(x => x), sent.Sent.Select(n => n.RecipientEmployeeId).OrderBy(x => x));
		}
	}
}
