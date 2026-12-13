using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.44: a dated batch with stock LEFT in a warehouse and an expiry within 30 days is the warehouse keeper's
	// «act on it» task (the queue's when the warehouse has no keeper). A batch with a long date, one with nothing left, and
	// another company's batch are left alone. Emptying the batch in that warehouse closes the task as NOT-work.
	public class TasksHubStockBatchExpiryTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task An_expiring_batch_with_stock_left_is_its_keepers_task_until_emptied()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new StockBatchExpiryRule() });
			var keeper = f.AddEmployee(Co, "keeper");
			var main = new Warehouse { CompanyID = Co, Code = "W1", Name = "المخزن الرئيسي", NameEn = "Main store", KeeperEmployeeId = keeper.ID };
			var branch = new Warehouse { CompanyID = Co, Code = "W2", Name = "فرع 2", NameEn = "" };
			f.Db.Warehouses.AddRange(main, branch);
			var milk = new Item { CompanyID = Co, ItemCode = "MILK", Barcode = "MILK", Name = "حليب", NameEn = "Milk", IsActive = true };
			f.Db.Items.Add(milk);
			await f.Db.SaveChangesAsync();
			StockBatch B(Item i, string no, DateTime? exp) { var b = new StockBatch { CompanyID = i.CompanyID, ItemId = i.ID, BatchNo = no, ExpiryDate = exp }; f.Db.StockBatches.Add(b); f.Db.SaveChanges(); return b; }
			void M(StockBatch b, Warehouse w, short dir, decimal q) { f.Db.StockMovements.Add(new StockMovement { CompanyID = b.CompanyID, ItemId = b.ItemId, WarehouseId = w.ID, BatchId = b.ID, Direction = dir, QtyBase = q, MovementDate = Now }); f.Db.SaveChanges(); }

			var expired = B(milk, "LOT-A", new DateTime(2026, 12, 7));
			M(expired, main, 1, 50); M(expired, main, -1, 15);            // 35 left in main
			M(expired, branch, 1, 10); M(expired, branch, -1, 10);        // nothing left in the branch
			var soon = B(milk, "LOT-B", new DateTime(2027, 1, 5));
			M(soon, branch, 1, 20);                                        // 24 days left, no keeper → queue
			M(B(milk, "LOT-C", new DateTime(2027, 6, 1)), main, 1, 99);    // long date: fine
			// Another company's expired batch with stock left. The write guard refuses it through EF, so it goes in as SQL.
			f.Db.Database.ExecuteSqlRaw("INSERT INTO StockBatches (ID, CompanyID, ItemId, BatchNo, ExpiryDate) VALUES (9901, 1041, 9901, 'LOT-X', '2026-12-01 00:00:00')");
			f.Db.Database.ExecuteSqlRaw("INSERT INTO StockMovements (CompanyID, MovementDate, ItemId, WarehouseId, BatchId, Direction, QtyBase, UnitCost, TotalCost) VALUES (1041, '2026-12-01 00:00:00', 9901, 9901, 9901, 1, 5, 0, 0)");
			Task<StockBatchExpiryResult> Pass() => StockBatchExpiryReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new StockBatchExpiryResult(2, 0), await Pass());
			Assert.Equal(new StockBatchExpiryResult(0, 0), await Pass());
			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("التصرف في دفعة تنتهي صلاحيتها: حليب — LOT-A · المخزن الرئيسي — انتهت 7 ديسمبر 2026",
					"Act on an expiring batch: Milk — LOT-A · Main store — expired 7 Dec 2026", keeper.ID, new DateTime(2026, 12, 14, 9, 0, 0)),
				(tasks[0].Title, tasks[0].TitleEn!, tasks[0].AssigneeEmployeeId, tasks[0].DueDate!.Value));
			Assert.Equal((0, EntityRegistry.StockBatch, (int?)soon.ID, new DateTime(2026, 12, 29)),
				(tasks[1].AssigneeEmployeeId, tasks[1].EntityType!, tasks[1].EntityId, tasks[1].DueDate!.Value));
			Assert.Equal("Act on an expiring batch: Milk — LOT-B · فرع 2 — expires 5 Jan 2027", tasks[1].TitleEn);

			M(expired, main, -1, 35);                                     // written off
			Assert.Equal(new StockBatchExpiryResult(0, 1), await Pass());
			var done = f.TasksFor(Co).Single(t => t.ID == tasks[0].ID);
			Assert.Equal((TaskStatuses.Done, (bool?)false), (done.Status, done.CountsForProductivity));
		}
	}
}
