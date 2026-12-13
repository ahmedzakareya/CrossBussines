using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.33: a discount request waiting for a decision is one task, given to the one person who may decide it
	// (the queue when several may), due the next day. A decision closes it credited to the decider at the decision's
	// time; a withdrawal closes it as not-work. Request 5's task is never closed by request 50's state.
	public class TasksHubCrmDiscountApprovalTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Asked = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[] { new CrmDiscountApprovalRule() });

		private static Task<CrmDiscountApprovalResult> Pass(OrchestrationFixture f) => CrmDiscountApprovalReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

		private static CrmDiscountApproval Request(OrchestrationFixture f, string deal, decimal pct, int requester, string? dealEn = null)
		{
			var o = new Opportunity { CompanyID = Co, Title = deal, TitleEn = dealEn };
			f.Db.Opportunities.Add(o); f.Db.SaveChanges();
			var a = new CrmDiscountApproval { CompanyId = Co, OpportunityId = o.ID, RequestedPercent = pct, Reason = "competitor price", RequestedByEmployeeId = requester, RequestedAt = Asked, Status = "Pending" };
			f.Db.Set<CrmDiscountApproval>().Add(a); f.Db.SaveChanges();
			return a;
		}

		[Fact]
		public async Task A_request_is_the_approvers_task_until_it_is_decided_then_the_decider_is_credited()
		{
			using var f = Fixture();
			var rep = f.AddEmployee(Co, "rep");
			var manager = f.AddEmployee(Co, "manager");
			var lead = f.AddEmployee(Co, "lead");
			f.Db.CrmUserRoles.AddRange(new CrmUserRole { CompanyID = Co, EmployeeId = rep.ID, Role = "SalesRep" },
				new CrmUserRole { CompanyID = Co, EmployeeId = manager.ID, Role = "SalesManager" },
				new CrmUserRole { CompanyID = Co, EmployeeId = lead.ID, Role = "SalesLead" });
			f.Db.Set<CrmDiscountLimit>().AddRange(new CrmDiscountLimit { CompanyId = Co, Role = "SalesRep", MaxPercent = 5 },
				new CrmDiscountLimit { CompanyId = Co, Role = "SalesLead", MaxPercent = 15 });
			f.Db.SaveChanges();

			var small = Request(f, "Clinic fit-out", 12m, rep.ID);    // the lead's 15% and the manager both cover it -> the queue
			var big = Request(f, "جناح المستشفى", 18.5m, rep.ID, "Hospital wing");    // only the manager covers it -> the manager
			var withdrawn = Request(f, "Pharmacy shelves", 30m, rep.ID);

			Assert.Equal(new CrmDiscountApprovalResult(3, 0), await Pass(f));
			Assert.Equal(new CrmDiscountApprovalResult(0, 0), await Pass(f));   // nothing twice

			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, tasks.Count);
			Assert.Equal(("اعتماد خصم 12%: Clinic fit-out", 0), (tasks[0].Title, tasks[0].AssigneeEmployeeId));
			Assert.Equal(("Approve a discount 18.5%: Hospital wing", manager.ID), (tasks[1].TitleEn, tasks[1].AssigneeEmployeeId));
			Assert.Equal("اعتماد خصم 18.5%: جناح المستشفى", tasks[1].Title);
			Assert.Equal("Approve a discount 12%: Clinic fit-out", tasks[0].TitleEn);   // no English twin: the deal's own title
			Assert.All(tasks, t => Assert.Equal((TaskTypeCatalogue.CrmDiscountApproval, EntityRegistry.Opportunity, new DateTime(2026, 12, 11)),
				(t.TaskTypeCode!, t.EntityType!, t.DueDate!.Value.Date)));

			// the lead approves the small one, the rep withdraws the third; the big one is still waiting
			var decidedAt = new DateTime(2026, 12, 11, 10, 30, 0, DateTimeKind.Utc);
			var s = f.Db.Set<CrmDiscountApproval>().Single(x => x.ID == small.ID); s.Status = "Approved"; s.DecidedByEmployeeId = lead.ID; s.DecidedAt = decidedAt;
			var w = f.Db.Set<CrmDiscountApproval>().Single(x => x.ID == withdrawn.ID); w.Status = "Withdrawn";
			f.Db.SaveChanges();
			Assert.Equal(new CrmDiscountApprovalResult(0, 2), await Pass(f));
			Assert.Equal(new CrmDiscountApprovalResult(0, 0), await Pass(f));

			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal((TaskStatuses.Done, lead.ID, (DateTime?)decidedAt), (tasks[0].Status, tasks[0].AssigneeEmployeeId, tasks[0].CompletedAt));
			Assert.NotEqual(false, tasks[0].CountsForProductivity);   // the decision is work
			Assert.NotEqual(TaskStatuses.Done, tasks[1].Status);
			Assert.Equal((TaskStatuses.Done, (bool?)false), (tasks[2].Status, tasks[2].CountsForProductivity));
		}

		[Fact]
		public async Task A_request_nobody_else_may_decide_still_waits_in_the_queue()
		{
			using var f = Fixture();
			var manager = f.AddEmployee(Co, "manager");
			f.Db.CrmUserRoles.Add(new CrmUserRole { CompanyID = Co, EmployeeId = manager.ID, Role = "SalesManager" });
			f.Db.SaveChanges();
			Request(f, "Own deal", 20m, manager.ID);   // the only manager asked: nobody else's limit covers it

			Assert.Equal(new CrmDiscountApprovalResult(1, 0), await Pass(f));
			Assert.Equal(0, f.TasksFor(Co).Single().AssigneeEmployeeId);
		}
	}
}
