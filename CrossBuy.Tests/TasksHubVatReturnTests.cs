using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.37 — VAT deadlines as a state reconcile.
	//  * The filing cycle is the company's own: the latest return's length. Each period of that length that has ENDED since
	//    the latest return with no return is «file it», due the last day of the month after the period; a period still
	//    running is not due yet. Filing a covering return completes it as work.
	//  * A return still "Filed" is «settle it», due the same deadline; "Settled" completes it as work.
	//  * No return at all, or an irregular latest period, means no known cycle: nothing is guessed. A period that stops
	//    being due because a later return moved the cycle on closes as not-work.
	public class TasksHubVatReturnTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

		private static VatReturn Ret(DateTime s, DateTime e, string status, decimal net = 100m) =>
			new() { CompanyID = Co, PeriodStart = s, PeriodEnd = e, OutputVat = net, InputVat = 0, NetDue = net, Status = status, FiledAt = e.AddDays(10), CreatedAt = e.AddDays(10) };

		[Fact]
		public async Task An_ended_period_is_filed_and_a_filed_return_is_settled_each_closing_as_work()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new VatReturnRule() });
			var q2 = Ret(new DateTime(2026, 4, 1), new DateTime(2026, 6, 30), "Filed", 19150m);
			f.Db.VatReturns.AddRange(Ret(new DateTime(2026, 1, 1), new DateTime(2026, 3, 31), "Settled"), q2);
			await f.Db.SaveChangesAsync();
			var clock = Now;
			Task<VatReturnResult> Pass() => VatReturnReconcile.RunAsync(f.Db, f.Orchestration, Co, () => clock);

			Assert.Equal(new VatReturnResult(2, 0), await Pass());   // Q3 to file (Q4 still running), Q2 to settle
			Assert.Equal(new VatReturnResult(0, 0), await Pass());
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("تقديم إقرار ضريبة القيمة المضافة من 1 يوليو 2026 إلى 30 سبتمبر 2026", new DateTime(2026, 10, 31), EntityRegistry.VatPeriod, (int?)20260701, 0),
				(tasks[0].Title, tasks[0].DueDate!.Value.Date, tasks[0].EntityType!, tasks[0].EntityId, tasks[0].AssigneeEmployeeId));
			Assert.Equal(("Settle the VAT return: 1 Apr 2026 to 30 Jun 2026", new DateTime(2026, 7, 31), EntityRegistry.VatReturn, (int?)q2.ID, TaskTypeCatalogue.AccountingVatSettlement),
				(tasks[1].TitleEn, tasks[1].DueDate!.Value.Date, tasks[1].EntityType!, tasks[1].EntityId, tasks[1].TaskTypeCode!));
			Assert.Contains("19,150.00", tasks[1].Description);

			// Q2 is settled and Q3 is filed
			f.Db.VatReturns.Single(x => x.ID == q2.ID).Status = "Settled";
			f.Db.VatReturns.Add(Ret(new DateTime(2026, 7, 1), new DateTime(2026, 9, 30), "Filed"));
			await f.Db.SaveChangesAsync();
			Assert.Equal(new VatReturnResult(1, 2), await Pass());   // both close; Q3 now waits to be settled
			Assert.Equal(new VatReturnResult(0, 0), await Pass());
			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, tasks.Count);
			Assert.All(tasks.Take(2), t => Assert.Equal((TaskStatuses.Done, (bool?)true), (t.Status, t.CountsForProductivity)));

			// the year ends: Q4 becomes due
			clock = new DateTime(2027, 1, 5, 9, 0, 0, DateTimeKind.Utc);
			Assert.Equal(new VatReturnResult(1, 0), await Pass());
			var q4 = f.TasksFor(Co).OrderBy(t => t.ID).Last();
			Assert.Equal(("File the VAT return: 1 Oct 2026 to 31 Dec 2026", new DateTime(2027, 1, 31)), (q4.TitleEn, q4.DueDate!.Value.Date));
		}

		[Fact]
		public async Task No_cycle_is_guessed_and_a_period_the_cycle_moved_past_closes_as_not_work()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new VatReturnRule() });
			var clock = Now;
			Task<VatReturnResult> Pass() => VatReturnReconcile.RunAsync(f.Db, f.Orchestration, Co, () => clock);

			Assert.Equal(new VatReturnResult(0, 0), await Pass());   // no return: no known cycle
			f.Db.VatReturns.Add(Ret(new DateTime(2026, 1, 1), new DateTime(2026, 6, 15), "Settled"));   // irregular
			await f.Db.SaveChangesAsync();
			Assert.Equal(new VatReturnResult(0, 0), await Pass());

			f.Db.VatReturns.Add(Ret(new DateTime(2026, 4, 1), new DateTime(2026, 6, 30), "Settled"));
			await f.Db.SaveChangesAsync();
			Assert.Equal(new VatReturnResult(1, 0), await Pass());   // Q3

			// the company files Q4 instead and never files Q3: Q3 is no longer "next", and nothing filed it
			clock = new DateTime(2027, 1, 5, 9, 0, 0, DateTimeKind.Utc);
			f.Db.VatReturns.Add(Ret(new DateTime(2026, 10, 1), new DateTime(2026, 12, 31), "Settled"));
			await f.Db.SaveChangesAsync();
			Assert.Equal(new VatReturnResult(0, 1), await Pass());
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal((TaskStatuses.Done, (bool?)false), (t.Status, t.CountsForProductivity));
		}
	}
}
