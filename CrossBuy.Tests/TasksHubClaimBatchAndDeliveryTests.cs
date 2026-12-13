using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.34 / §9.35 — two state reconciles.
	//  * A draft claim batch is «send it» (due the 5th of the next month); submitting closes it credited to the sender at the
	//    submission time and opens «chase the payer» (due 30 days on); the payer's answer closes that. A batch submitted
	//    before the rule existed gets only the follow-up, never an invented submission task.
	//  * A posted delivery with no invoice is «invoice it» (due the next day); billing closes it as not-work.
	public class TasksHubClaimBatchAndDeliveryTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task A_claim_batch_is_sent_then_chased_and_each_step_closes_on_the_batchs_own_columns()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new HospitalClaimBatchRule() });
			var clerk = f.AddEmployee(Co, "claims");
			var draft = new HospitalClaimBatch { CompanyId = Co, BatchNo = "CLB-202611-GIG-05", PayerId = 1, Period = "2026-11", Status = HospitalClaimBatchStatus.Draft, CreatedAt = Now };
			var old = new HospitalClaimBatch { CompanyId = Co, BatchNo = "CLB-202611-GIG-50", PayerId = 1, Period = "2026-11", Status = HospitalClaimBatchStatus.Submitted, CreatedAt = Now,
				SubmittedAt = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc), SubmittedByEmployeeId = clerk.ID };
			var paid = new HospitalClaimBatch { CompanyId = Co, BatchNo = "CLB-202610-GIG-01", PayerId = 1, Period = "2026-10", Status = HospitalClaimBatchStatus.Paid, CreatedAt = Now };
			f.Db.Set<HospitalClaimBatch>().AddRange(draft, old, paid);
			await f.Db.SaveChangesAsync();
			Task<HospitalClaimBatchResult> Pass() => HospitalClaimBatchReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new HospitalClaimBatchResult(2, 0), await Pass());
			Assert.Equal(new HospitalClaimBatchResult(0, 0), await Pass());   // nothing twice
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, tasks.Count);   // the old batch: only its follow-up; the paid one: nothing
			Assert.Equal(("إرسال دفعة مطالبات للتأمين: CLB-202611-GIG-05", new DateTime(2026, 12, 5), 0), (tasks[0].Title, tasks[0].DueDate!.Value.Date, tasks[0].AssigneeEmployeeId));
			Assert.Equal((TaskTypeCatalogue.InsuranceClaimAnswer, new DateTime(2026, 12, 20), EntityRegistry.HospitalClaimBatch, (int?)old.ID),
				(tasks[1].TaskTypeCode!, tasks[1].DueDate!.Value.Date, tasks[1].EntityType!, tasks[1].EntityId));

			// the clerk submits the draft; the old batch gets its answer
			var sentAt = new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
			var d = f.Db.Set<HospitalClaimBatch>().Single(x => x.ID == draft.ID);
			d.Status = HospitalClaimBatchStatus.Submitted; d.SubmittedAt = sentAt; d.SubmittedByEmployeeId = clerk.ID;
			var o = f.Db.Set<HospitalClaimBatch>().Single(x => x.ID == old.ID);
			o.Status = HospitalClaimBatchStatus.Partial; o.SettledAt = sentAt.AddHours(1);
			await f.Db.SaveChangesAsync();
			Assert.Equal(new HospitalClaimBatchResult(1, 2), await Pass());
			Assert.Equal(new HospitalClaimBatchResult(0, 0), await Pass());

			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, tasks.Count);
			Assert.Equal((TaskStatuses.Done, clerk.ID, (DateTime?)sentAt), (tasks[0].Status, tasks[0].AssigneeEmployeeId, tasks[0].CompletedAt));
			Assert.Equal((TaskStatuses.Done, (DateTime?)sentAt.AddHours(1)), (tasks[1].Status, tasks[1].CompletedAt));
			Assert.Equal(("Follow up a payer's answer on a claim batch: CLB-202611-GIG-05", TaskStatuses.New, new DateTime(2027, 1, 10)),
				(tasks[2].TitleEn, tasks[2].Status, tasks[2].DueDate!.Value.Date));
		}

		[Fact]
		public async Task An_unbilled_delivery_is_a_reminder_that_closes_as_not_work_when_billed()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new DeliveryInvoicingRule() });
			var a = new DeliveryNote { CompanyID = Co, DeliveryNo = "DN-2026-00005", DeliveryDate = new DateTime(2026, 11, 25), WarehouseId = 1, Status = "Posted" };
			var b = new DeliveryNote { CompanyID = Co, DeliveryNo = "DN-2026-00050", DeliveryDate = new DateTime(2026, 11, 26), WarehouseId = 1, Status = "Posted" };
			var billed = new DeliveryNote { CompanyID = Co, DeliveryNo = "DN-2026-00051", DeliveryDate = new DateTime(2026, 11, 26), WarehouseId = 1, Status = "Posted", InvoiceId = 9 };
			f.Db.DeliveryNotes.AddRange(a, b, billed);
			await f.Db.SaveChangesAsync();
			Task<DeliveryInvoicingResult> Pass() => DeliveryInvoicingReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new DeliveryInvoicingResult(2, 0), await Pass());
			Assert.Equal(new DeliveryInvoicingResult(0, 0), await Pass());
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("فوترة إذن تسليم: DN-2026-00005", new DateTime(2026, 11, 26), (bool?)false), (tasks[0].Title, tasks[0].DueDate!.Value.Date, tasks[0].CountsForProductivity));

			f.Db.DeliveryNotes.Single(x => x.ID == a.ID).InvoiceId = 10;
			await f.Db.SaveChangesAsync();
			Assert.Equal(new DeliveryInvoicingResult(0, 1), await Pass());
			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(TaskStatuses.Done, tasks[0].Status);
			Assert.NotEqual(TaskStatuses.Done, tasks[1].Status);   // 50 is still unbilled
			Assert.Equal(new DeliveryInvoicingResult(0, 0), await Pass());
		}
	}
}
