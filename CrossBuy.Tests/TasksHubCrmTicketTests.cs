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
	// Tasks hub: a support ticket always has exactly one open task, held by its owner and due on its SLA
	// deadline; reassigning moves it, resolving credits the resolver, reopening opens a fresh one.
	public class TasksHubCrmTicketTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

		// same order as Program.cs: close before open
		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[] { new CrmTicketCloseRule(), new CrmTicketOpenRule(),
			new CrmTicketReplyCloseRule(), new CrmTicketReplyOpenRule(), new CrmTicketRescheduleRule(), new CrmTicketReplyRescheduleRule() });

		private static BusinessEventEnvelope Event(string type, int id, CrmTicketEventPayload p, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.CrmTicket, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = At,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(p, Web)),
		};

		private static CrmTicketEventPayload P(int? owner, DateTime due) =>
			new() { Subject = "الطابعة لا تعمل", SubjectEn = "Printer not working", Priority = "High", OwnerEmployeeId = owner, ResolutionDueAt = due };

		[Fact]
		public async Task One_open_task_per_ticket_follows_the_owner_and_closes_on_resolution_then_reopens_with_the_new_deadline()
		{
			using var f = Fixture();
			var sara = f.AddEmployee(Co, "sara"); var omar = f.AddEmployee(Co, "omar");
			var due = new DateTime(2026, 12, 11); var due2 = new DateTime(2026, 12, 20);

			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Created, 77, P(sara.ID, due), sara.ID));
			var t1 = Assert.Single(f.TasksFor(Co));
			Assert.Equal(("تذكرة دعم #77: الطابعة لا تعمل", "Support ticket #77: Printer not working"), (t1.Title, t1.TitleEn));
			Assert.Equal(sara.ID, t1.AssigneeEmployeeId);
			Assert.Equal(due, t1.DueDate?.Date);
			Assert.Equal(TaskTypeCatalogue.CrmTicket, t1.TaskTypeCode);

			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Assigned, 77, P(omar.ID, due), sara.ID));
			var afterMove = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, afterMove.Count);
			Assert.Equal(TaskStatuses.Done, afterMove[0].Status);
			Assert.False(afterMove[0].CountsForProductivity);                    // handing it on is not resolving it
			Assert.Equal(omar.ID, afterMove[1].AssigneeEmployeeId);
			Assert.NotEqual(TaskStatuses.Done, afterMove[1].Status);

			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Resolved, 77, P(omar.ID, due), omar.ID));
			var resolved = f.TasksFor(Co).OrderBy(t => t.ID).Last();
			Assert.Equal(TaskStatuses.Done, resolved.Status);
			Assert.NotEqual(false, resolved.CountsForProductivity);

			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Reopened, 77, P(omar.ID, due2), null));
			var all = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, all.Count);
			Assert.Single(all, t => t.Status != TaskStatuses.Done);
			Assert.Equal(due2, all[2].DueDate?.Date);
		}

		[Fact]
		public async Task An_unowned_ticket_goes_to_the_queue_and_another_tickets_events_never_touch_it()
		{
			using var f = Fixture();
			var agent = f.AddEmployee(Co, "agent");
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Created, 8, P(null, new DateTime(2026, 12, 12)), null));
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Created, 80, P(agent.ID, new DateTime(2026, 12, 12)), null));
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Resolved, 80, P(agent.ID, new DateTime(2026, 12, 12)), agent.ID));   // "8" must not match "80"
			var t8 = f.TasksFor(Co).Single(t => t.EntityId == 8);
			Assert.Equal(0, t8.AssigneeEmployeeId);
			Assert.NotEqual(TaskStatuses.Done, t8.Status);
			Assert.All(f.Ledger(Co), l => Assert.True(l.RuleKey.Length <= 80));
		}

		[Fact]
		public async Task The_first_reply_has_its_own_task_that_follows_the_owner_closes_on_the_reply_and_both_deadlines_move_with_the_sla()
		{
			using var f = Fixture();
			var sara = f.AddEmployee(Co, "sara-r"); var omar = f.AddEmployee(Co, "omar-r");
			var reply = new DateTime(2026, 12, 10, 13, 0, 0); var resolve = new DateTime(2026, 12, 12, 9, 0, 0);
			CrmTicketEventPayload Q(int owner, DateTime r1, DateTime r2, DateTime? answered = null) =>
				new() { Subject = "s", OwnerEmployeeId = owner, FirstResponseDueAt = r1, ResolutionDueAt = r2, FirstRespondedAt = answered };
			List<TaskItem> Of(string type) => f.TasksFor(Co).Where(t => t.TaskTypeCode == type).OrderBy(t => t.ID).ToList();

			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Created, 91, Q(sara.ID, reply, resolve), sara.ID));
			var r = Assert.Single(Of(TaskTypeCatalogue.CrmTicketFirstReply));
			Assert.Equal(("الرد الأول على تذكرة #91", sara.ID, reply), (r.Title, r.AssigneeEmployeeId, r.DueDate!.Value));

			// priority raised: both open tasks take the new deadlines, nothing new opens
			var reply2 = reply.AddHours(-2); var resolve2 = resolve.AddDays(-1);
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Rescheduled, 91, Q(sara.ID, reply2, resolve2), sara.ID));
			Assert.Equal(reply2, Assert.Single(Of(TaskTypeCatalogue.CrmTicketFirstReply)).DueDate);
			Assert.Equal(resolve2, Assert.Single(Of(TaskTypeCatalogue.CrmTicket)).DueDate);

			// handed on unanswered: the reply task moves with it
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Assigned, 91, Q(omar.ID, reply2, resolve2), sara.ID));
			var moved = Of(TaskTypeCatalogue.CrmTicketFirstReply);
			Assert.Equal(2, moved.Count);
			Assert.Equal((TaskStatuses.Done, (bool?)false), (moved[0].Status, moved[0].CountsForProductivity));
			Assert.Equal(omar.ID, moved[1].AssigneeEmployeeId);

			// omar answers: his reply task is done and credited; the ticket task stays open
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Responded, 91, Q(omar.ID, reply2, resolve2, answered: At), omar.ID));
			Assert.All(Of(TaskTypeCatalogue.CrmTicketFirstReply), t => Assert.Equal(TaskStatuses.Done, t.Status));
			Assert.NotEqual(false, Of(TaskTypeCatalogue.CrmTicketFirstReply)[1].CountsForProductivity);
			Assert.NotEqual(TaskStatuses.Done, Of(TaskTypeCatalogue.CrmTicket).Last().Status);

			// answered tickets never get a reply task again, even when reassigned or re-stamped
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Assigned, 91, Q(sara.ID, reply2, resolve2, answered: At), omar.ID));
			await f.Orchestration.ProjectAsync(Event(CrmTicketEvents.Rescheduled, 91, Q(sara.ID, reply, resolve, answered: At), omar.ID));
			Assert.Equal(2, Of(TaskTypeCatalogue.CrmTicketFirstReply).Count);
			Assert.Equal(resolve, Of(TaskTypeCatalogue.CrmTicket).Last().DueDate);
			Assert.All(f.Ledger(Co), l => Assert.True(l.RuleKey.Length <= 80));
		}
	}
}
