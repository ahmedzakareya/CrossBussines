using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.41: an open inbox conversation whose customer wrote after our last reply is the owner's «reply» task.
	// Several messages in a row are ONE task (keyed by the first unanswered one); our reply completes it credited to the
	// sender at the reply time; the next message after the reply is a new round; closing the conversation is not-work.
	public class TasksHubCrmConversationReplyTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task A_waiting_customer_is_one_task_per_round_closed_by_our_reply()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new CrmConversationReplyRule() });
			var agent = f.AddEmployee(Co, "agent");
			CrmConversation C(string name, int? owner, string status = "Open")
			{
				var c = new CrmConversation { CompanyId = Co, ChannelId = 1, ExternalKey = name, DisplayName = name, OwnerEmployeeId = owner, Status = status, CreatedAt = Now.AddDays(-30), LastMessageAt = Now.AddDays(-30) };
				f.Db.Set<CrmConversation>().Add(c); f.Db.SaveChanges(); return c;
			}
			void M(CrmConversation c, string dir, DateTime at, int? by = null)
			{
				f.Db.Set<CrmConversationMessage>().Add(new CrmConversationMessage { CompanyId = Co, ConversationId = c.ID, Direction = dir, Body = dir, SentByEmployeeId = by, At = at });
				f.Db.SaveChanges();
			}
			var waiting = C("فيصل", agent.ID);
			M(waiting, "System", new DateTime(2026, 11, 10, 11, 0, 0));
			M(waiting, "In", new DateTime(2026, 11, 10, 11, 54, 0));
			M(waiting, "In", new DateTime(2026, 11, 10, 11, 55, 0));   // same round
			var answered = C("هبة", agent.ID);
			M(answered, "In", new DateTime(2026, 11, 10, 9, 45, 0));
			M(answered, "Out", new DateTime(2026, 11, 10, 9, 46, 0), agent.ID);
			var fresh = C("زائر", null);
			M(fresh, "In", new DateTime(2026, 12, 12, 8, 0, 0));
			var closedConv = C("مغلقة", agent.ID, "Closed");
			M(closedConv, "In", new DateTime(2026, 11, 1));
			Task<CrmConversationReplyResult> Pass() => CrmConversationReplyReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new CrmConversationReplyResult(2, 0), await Pass());
			Assert.Equal(new CrmConversationReplyResult(0, 0), await Pass());
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("الرد على محادثة عميل: فيصل", agent.ID, new DateTime(2026, 12, 13, 9, 0, 0), (int?)waiting.ID),
				(tasks[0].Title, tasks[0].AssigneeEmployeeId, tasks[0].DueDate!.Value, tasks[0].EntityId));   // late: a day's grace
			Assert.Equal((0, new DateTime(2026, 12, 13, 8, 0, 0)), (tasks[1].AssigneeEmployeeId, tasks[1].DueDate!.Value));   // a day after it wrote

			// we answer Faisal; the visitor's conversation is closed without a reply
			var replyAt = new DateTime(2026, 12, 12, 8, 30, 0, DateTimeKind.Utc);
			M(waiting, "Out", replyAt, agent.ID);
			f.Db.Set<CrmConversation>().Single(x => x.ID == fresh.ID).Status = "Closed";
			await f.Db.SaveChangesAsync();
			Assert.Equal(new CrmConversationReplyResult(0, 2), await Pass());
			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal((TaskStatuses.Done, (DateTime?)replyAt, (bool?)true), (tasks[0].Status, tasks[0].CompletedAt, tasks[0].CountsForProductivity));
			Assert.Equal((TaskStatuses.Done, (bool?)false), (tasks[1].Status, tasks[1].CountsForProductivity));

			// Faisal writes again: a new round
			M(waiting, "In", new DateTime(2026, 12, 12, 8, 45, 0));
			Assert.Equal(new CrmConversationReplyResult(1, 0), await Pass());
			Assert.Equal(3, f.TasksFor(Co).Count());
		}
	}
}
