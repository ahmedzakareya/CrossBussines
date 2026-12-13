using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.32: every approved sales / purchase order is one queue task due on its expected date; its progress follows
	// the delivered (received) quantity; a pass never opens a second task; when the order closes the task closes as not-work.
	// Order 5's follow-up is never closed by order 50's state.
	public class TasksHubOrderFollowUpTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[] { new OrderFollowUpRule() });

		private static SalesOrder So(string no, decimal qty, decimal delivered, DateTime? expected, string status = "Approved")
		{
			var o = new SalesOrder { CompanyID = Co, OrderNo = no, OrderDate = new DateTime(2026, 12, 1), ExpectedDate = expected, CustomerId = 1, Status = status };
			o.Lines.Add(new SalesOrderLine { LineNo = 1, Qty = qty, DeliveredQty = delivered });
			return o;
		}

		private static PurchaseOrder Po(string no, decimal qty, decimal received, string status = "Approved")
		{
			var o = new PurchaseOrder { CompanyID = Co, OrderNo = no, OrderDate = new DateTime(2026, 12, 9), VendorId = 1, Status = status };
			o.Lines.Add(new PurchaseOrderLine { LineNo = 1, Qty = qty, ReceivedQty = received });
			return o;
		}

		private static Task<OrderFollowUpResult> Pass(OrchestrationFixture f) => OrderFollowUpReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

		[Fact]
		public async Task Open_orders_get_one_task_that_follows_progress_and_closes_with_the_order()
		{
			using var f = Fixture();
			var so = So("SO-2026-00005", 10m, 4m, new DateTime(2026, 12, 15));
			var closedSo = So("SO-2026-00006", 1m, 1m, null, "Closed");
			var po = Po("PO-2026-00050", 20m, 0m);
			f.Db.SalesOrders.AddRange(so, closedSo);
			f.Db.PurchaseOrders.Add(po);
			await f.Db.SaveChangesAsync();

			Assert.Equal(new OrderFollowUpResult(2, 0, 0), await Pass(f));
			Assert.Equal(new OrderFollowUpResult(0, 0, 0), await Pass(f));   // nothing twice

			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, tasks.Count);
			var s = tasks.Single(t => t.TaskTypeCode == TaskTypeCatalogue.SalesOrderDelivery);
			Assert.Equal(("تسليم أمر بيع: SO-2026-00005", "Deliver a sales order: SO-2026-00005"), (s.Title, s.TitleEn));
			Assert.Equal((0, 40, new DateTime(2026, 12, 15), (bool?)false), (s.AssigneeEmployeeId, s.ProgressPct, s.DueDate!.Value.Date, s.CountsForProductivity));
			var p = tasks.Single(t => t.TaskTypeCode == TaskTypeCatalogue.PurchaseOrderReceipt);
			Assert.Equal((EntityRegistry.PurchaseOrder, (int?)po.ID, new DateTime(2026, 12, 12)), (p.EntityType, p.EntityId, p.DueDate!.Value.Date));   // no expected date: 3 days

			// half received, then the sales order closes
			var line = f.Db.PurchaseOrderLines.Single(l => l.PurchaseOrderId == po.ID); line.ReceivedQty = 10m;
			var tracked = f.Db.SalesOrders.Single(x => x.ID == so.ID); tracked.Status = "Closed";
			await f.Db.SaveChangesAsync();
			Assert.Equal(new OrderFollowUpResult(0, 1, 1), await Pass(f));

			tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			var sDone = tasks.Single(t => t.TaskTypeCode == TaskTypeCatalogue.SalesOrderDelivery);
			Assert.Equal((TaskStatuses.Done, (bool?)false), (sDone.Status, sDone.CountsForProductivity));
			var pNow = tasks.Single(t => t.TaskTypeCode == TaskTypeCatalogue.PurchaseOrderReceipt);
			Assert.Equal((TaskStatuses.New, 50), (pNow.Status, pNow.ProgressPct));
			Assert.Equal(new OrderFollowUpResult(0, 0, 0), await Pass(f));
		}
	}
}
