using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.42: an open ticket raised before the ticket rule existed gets the SAME task the rule opens for a new one,
	// once, with no second «first reply» task beside it, and a deadline no earlier than two days out. A ticket that already
	// has an open task, a resolved ticket and one younger than an hour are left alone. Resolving it closes it the usual way.
	public class TasksHubCrmTicketBackfillTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task An_old_open_ticket_gets_the_ticket_task_once_and_closes_on_resolve()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[]
				{ new CrmTicketCloseRule(), new CrmTicketOpenRule(), new CrmTicketReplyCloseRule(), new CrmTicketReplyOpenRule() });
			var agent = f.AddEmployee(Co, "desk");
			CrmTicket T(string subject, string status, DateTime created, DateTime? due = null)
			{
				var t = new CrmTicket { CompanyID = Co, Subject = subject, Status = status, Priority = "Normal", OwnerEmployeeId = agent.ID, CreatedAt = created,
					ResolutionDueAt = due, FirstResponseDueAt = created.AddHours(4) };
				f.Db.CrmTickets.Add(t); f.Db.SaveChanges(); return t;
			}
			var old = T("الطابعة لا تعمل", "New", new DateTime(2026, 6, 30), new DateTime(2026, 7, 2));
			var later = T("استفسار فاتورة", "Pending", new DateTime(2026, 10, 15), new DateTime(2026, 12, 20));
			T("تم الحل", "Resolved", new DateTime(2026, 6, 30));
			T("جديدة جدًا", "New", Now.AddMinutes(-10));
			Task<int> Pass() => CrmTicketBackfill.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(2, await Pass());
			Assert.Equal(0, await Pass());   // nothing twice
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, tasks.Count);   // no «first reply» task beside them
			Assert.All(tasks, t => Assert.Equal((TaskTypeCatalogue.CrmTicket, agent.ID), (t.TaskTypeCode!, t.AssigneeEmployeeId)));
			Assert.Equal(($"تذكرة دعم #{old.ID}: الطابعة لا تعمل", new DateTime(2026, 12, 14, 9, 0, 0)), (tasks[0].Title, tasks[0].DueDate!.Value));   // SLA long past: two days' grace
			Assert.Equal(new DateTime(2026, 12, 20), tasks[1].DueDate!.Value);   // a deadline still ahead is kept

			// resolved through the ticket's own event, exactly like any other ticket task
			await f.Orchestration.ProjectAsync(StateReconcileKit.Envelope(Co, EntityRegistry.CrmTicket, old.ID, CrmTicketEvents.Resolved, agent.ID, Now.AddHours(1), new CrmTicketEventPayload { Status = "Resolved" }));
			Assert.Equal(TaskStatuses.Done, f.TasksFor(Co).Single(t => t.ID == tasks[0].ID).Status);
			f.Db.CrmTickets.Single(x => x.ID == old.ID).Status = "Resolved";
			await f.Db.SaveChangesAsync();
			Assert.Equal(0, await Pass());
		}
	}
}
