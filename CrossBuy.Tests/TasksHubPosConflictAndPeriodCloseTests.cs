using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Pos;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.38 / §9.39 — two state reconciles.
	//  * An open POS sync conflict is «review it», due the day after it was recorded; acknowledging completes it as work,
	//    credited to the acknowledger.
	//  * A period that has ENDED and is not Closed is «close it», due 10 days after it ends; SoftClosed keeps it open;
	//    Closed completes it credited to ClosedBy at ClosedAt. A reopen starts a NEW close task.
	public class TasksHubPosConflictAndPeriodCloseTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task A_sync_conflict_is_reviewed_and_the_reviewer_is_credited()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new PosSyncConflictRule() });
			var manager = f.AddEmployee(Co, "posmgr");
			var open = new PosSyncConflict { CompanyId = Co, SyncLogId = 1, ConflictType = "ReceiptNoMismatch", Detail = "رقم الإيصال لا يطابق", Status = "Open", CreatedAt = new DateTime(2026, 7, 30, 5, 0, 0) };
			var done = new PosSyncConflict { CompanyId = Co, SyncLogId = 2, ConflictType = "PriceDiff", Status = "Acknowledged", CreatedAt = new DateTime(2026, 7, 30, 5, 0, 0) };
			f.Db.PosSyncConflicts.AddRange(open, done);
			await f.Db.SaveChangesAsync();
			Task<PosSyncConflictResult> Pass() => PosSyncConflictReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new PosSyncConflictResult(1, 0), await Pass());
			Assert.Equal(new PosSyncConflictResult(0, 0), await Pass());
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(($"مراجعة تعارض مزامنة نقطة البيع: رقم إيصال لا يطابق الجهاز — #{open.ID}", new DateTime(2026, 7, 31), EntityRegistry.PosSyncConflict, "رقم الإيصال لا يطابق"),
				(t.Title, t.DueDate!.Value.Date, t.EntityType!, t.Description));

			var ackAt = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
			var c = f.Db.PosSyncConflicts.Single(x => x.ID == open.ID);
			c.Status = "Acknowledged"; c.AckedByEmployeeId = manager.ID; c.AckedAt = ackAt;
			await f.Db.SaveChangesAsync();
			Assert.Equal(new PosSyncConflictResult(0, 1), await Pass());
			t = Assert.Single(f.TasksFor(Co));
			Assert.Equal((TaskStatuses.Done, manager.ID, (DateTime?)ackAt, (bool?)true), (t.Status, t.AssigneeEmployeeId, t.CompletedAt, t.CountsForProductivity));
		}

		[Fact]
		public async Task An_ended_period_is_closed_and_a_reopen_starts_a_new_close()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new PeriodCloseRule() });
			var accountant = f.AddEmployee(Co, "closer");
			var year = new FiscalYear { CompanyID = Co, Name = "FY26", StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31), Status = "Open" };
			f.Db.FiscalYears.Add(year);
			await f.Db.SaveChangesAsync();
			FiscalPeriod P(byte no, DateTime s, DateTime e, string st) => new() { FiscalYearId = year.ID, PeriodNo = no, StartDate = s, EndDate = e, Status = st };
			var oct = P(10, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31), AccountingPeriodStatuses.Closed);
			var nov = P(11, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), AccountingPeriodStatuses.SoftClosed);
			var dec = P(12, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), AccountingPeriodStatuses.Open);
			var adj = P(13, new DateTime(2026, 12, 31), new DateTime(2026, 12, 31), AccountingPeriodStatuses.Open);
			f.Db.FiscalPeriods.AddRange(oct, nov, dec, adj);
			await f.Db.SaveChangesAsync();
			var clock = Now;
			Task<PeriodCloseResult> Pass() => PeriodCloseReconcile.RunAsync(f.Db, f.Orchestration, Co, () => clock);

			Assert.Equal(new PeriodCloseResult(1, 0), await Pass());   // November only: October is closed, December still running
			Assert.Equal(new PeriodCloseResult(0, 0), await Pass());
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(("إقفال الفترة المحاسبية: نوفمبر 2026", "Close the accounting period: Nov 2026", new DateTime(2026, 12, 10), EntityRegistry.FiscalPeriod, (int?)nov.ID),
				(t.Title, t.TitleEn!, t.DueDate!.Value.Date, t.EntityType!, t.EntityId));

			var closedAt = new DateTime(2026, 12, 12, 8, 30, 0, DateTimeKind.Utc);
			var n = f.Db.FiscalPeriods.Single(x => x.ID == nov.ID);
			n.Status = AccountingPeriodStatuses.Closed; n.ClosedBy = accountant.ID; n.ClosedAt = closedAt;
			await f.Db.SaveChangesAsync();
			Assert.Equal(new PeriodCloseResult(0, 1), await Pass());
			t = Assert.Single(f.TasksFor(Co));
			Assert.Equal((TaskStatuses.Done, accountant.ID, (DateTime?)closedAt), (t.Status, t.AssigneeEmployeeId, t.CompletedAt));

			// November is reopened to correct it: a NEW close task, the done one untouched
			n = f.Db.FiscalPeriods.Single(x => x.ID == nov.ID);
			n.Status = AccountingPeriodStatuses.Open; n.ReopenedBy = accountant.ID; n.ReopenedAt = closedAt.AddHours(1); n.ReopenReason = "تصحيح";
			await f.Db.SaveChangesAsync();
			Assert.Equal(new PeriodCloseResult(1, 0), await Pass());
			Assert.Equal(2, f.TasksFor(Co).Count());

			// the new year: December and the adjustment period have ended
			clock = new DateTime(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc);
			Assert.Equal(new PeriodCloseResult(2, 0), await Pass());
			var adjTask = f.TasksFor(Co).OrderBy(x => x.ID).Last();
			Assert.Equal("Close the accounting period: period 13 (31 Dec 2026)", adjTask.TitleEn);
		}
	}
}
