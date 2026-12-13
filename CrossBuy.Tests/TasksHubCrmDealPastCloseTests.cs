using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.36: an open deal past its expected close date is its owner's review task. Moving the date forward closes it
	// credited to the owner; winning or losing closes it as not-work; a deal late again for its NEW date gets a new task.
	public class TasksHubCrmDealPastCloseTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task A_late_deal_is_its_owners_review_until_reforecast_or_ended()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new CrmDealPastCloseRule() });
			var owner = f.AddEmployee(Co, "owner");
			Opportunity Deal(string title, DateTime? close, string stage = "Qualification", string? en = null)
			{
				var o = new Opportunity { CompanyID = Co, Title = title, TitleEn = en, Stage = stage, ExpectedCloseDate = close, OwnerEmployeeId = owner.ID };
				f.Db.Opportunities.Add(o); f.Db.SaveChanges(); return o;
			}
			var late = Deal("توريد مطابخ", new DateTime(2026, 11, 12), en: "Kitchen supply");
			var won = Deal("صفقة مكسوبة", new DateTime(2026, 11, 1), "Won");
			var future = Deal("صفقة قادمة", new DateTime(2027, 3, 1));
			var noDate = Deal("بلا موعد", null);
			var lost = Deal("صفقة ستُخسر", new DateTime(2026, 12, 1));
			Task<CrmDealPastCloseResult> Pass(DateTime? at = null) => CrmDealPastCloseReconcile.RunAsync(f.Db, f.Orchestration, Co, () => at ?? Now);

			Assert.Equal(new CrmDealPastCloseResult(2, 0), await Pass());
			Assert.Equal(new CrmDealPastCloseResult(0, 0), await Pass());   // nothing twice
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("مراجعة صفقة تجاوزت موعد إغلاقها: توريد مطابخ", "Review a deal past its close date: Kitchen supply", owner.ID, new DateTime(2026, 12, 13)),
				(tasks[0].Title, tasks[0].TitleEn, tasks[0].AssigneeEmployeeId, tasks[0].DueDate!.Value.Date));
			Assert.Equal((EntityRegistry.Opportunity, (int?)late.ID), (tasks[0].EntityType!, tasks[0].EntityId));

			// the owner pushes the late deal to January; the other one is lost
			f.Db.Opportunities.Single(o => o.ID == late.ID).ExpectedCloseDate = new DateTime(2027, 1, 20);
			f.Db.Opportunities.Single(o => o.ID == lost.ID).Stage = "Lost";
			f.Db.SaveChanges();
			Assert.Equal(new CrmDealPastCloseResult(0, 2), await Pass());
			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(TaskStatuses.Done, tasks[0].Status);
			Assert.NotEqual(false, tasks[0].CountsForProductivity);   // counted: revising the forecast is the owner's work
			Assert.Equal((TaskStatuses.Done, (bool?)false), (tasks[1].Status, tasks[1].CountsForProductivity));

			// January passes and the deal is still open: a new review, not the finished one
			Assert.Equal(new CrmDealPastCloseResult(1, 0), await Pass(new DateTime(2027, 1, 25, 9, 0, 0, DateTimeKind.Utc)));
			Assert.Equal(3, f.TasksFor(Co).Count);
			Assert.Empty(f.TasksFor(Co).Where(t => t.EntityId == won.ID || t.EntityId == future.ID || t.EntityId == noDate.ID));
		}

		// Nothing else tells an owner that their forecast went stale, so the review task does (NotifyAssignee): once, to the
		// owner only, and a later pass that finds the same late deal tells nobody again.
		[Fact]
		public async Task The_owner_is_told_once_that_the_review_is_theirs()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new CrmDealPastCloseRule() });
			var owner = f.AddEmployee(Co, "owner");
			f.Db.Opportunities.Add(new Opportunity { CompanyID = Co, Title = "توريد مطابخ", Stage = "Proposal", ExpectedCloseDate = new DateTime(2026, 11, 12), OwnerEmployeeId = owner.ID });
			f.Db.SaveChanges();
			var sent = new CrossBuy.Tests.TestSupport.UatRecordingNotificationService(f.Db);
			var orchestration = new TaskOrchestrationService(f.Db, new ITaskOrchestrationRule[] { new CrmDealPastCloseRule() },
				f.Tasks, f.Policies, notify: new CrossBuy.BL.TasksCalendar.TaskNotificationService(f.Db, sent));

			await CrmDealPastCloseReconcile.RunAsync(f.Db, orchestration, Co, () => Now);
			await CrmDealPastCloseReconcile.RunAsync(f.Db, orchestration, Co, () => Now);

			Assert.Equal(new[] { owner.ID }, sent.Sent.Select(n => n.RecipientEmployeeId).ToArray());
		}
	}
}
