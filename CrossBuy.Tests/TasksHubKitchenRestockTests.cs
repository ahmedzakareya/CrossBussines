using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: a kitchen shortage task closes itself once the shelf is filled — an inbound movement posted after the task
	// opened AND stock on hand now. Credited to the movement's author when it names a company employee; uncounted when it
	// names nobody. Stock that came in BEFORE the shortage, or came in and ran out again, leaves the task open.
	public class TasksHubKitchenRestockTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		[Fact]
		public async Task A_shortage_closes_when_the_shelf_is_filled_credited_only_to_a_named_author()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new KitchenShortageRule() });
			var keeper = f.AddEmployee(Co, "keeper");
			var outsider = f.AddEmployee(OrchestrationFixture.CompanyB, "outsider");
			var wh = new Warehouse { CompanyID = Co, Code = "K1", Name = "مخزن المطبخ", NameEn = "Kitchen store" };
			f.Db.Warehouses.Add(wh);
			Item I(string code, string name) { var i = new Item { CompanyID = Co, ItemCode = code, Barcode = code, Name = name, NameEn = code, IsActive = true }; f.Db.Items.Add(i); f.Db.SaveChanges(); return i; }
			var flour = I("RM-1", "دقيق"); var oil = I("RM-2", "زيت"); var salt = I("RM-3", "ملح"); var rice = I("RM-4", "أرز");
			DateTime at = DateTime.UtcNow;

			// Stock that came in an hour BEFORE the shortage is not a restock.
			void In(Item i, string? by, DateTime when) { f.Db.StockMovements.Add(new StockMovement { CompanyID = Co, ItemId = i.ID, WarehouseId = wh.ID, Direction = 1, QtyBase = 5, MovementDate = when, CreatedAt = when, CreatedBy = by }); f.Db.SaveChanges(); }
			void OnHand(Item i, decimal q) { f.Db.StockBalances.Add(new StockBalance { CompanyID = Co, ItemId = i.ID, WarehouseId = wh.ID, QtyOnHand = q }); f.Db.SaveChanges(); }
			In(flour, keeper.ID.ToString(), at.AddHours(-1));

			foreach (var i in new[] { flour, oil, salt, rice })
				await f.Orchestration.ProjectAsync(new BusinessEventEnvelope
				{
					EventUid = Guid.NewGuid(), EventType = PosPrepEvents.ShortageRecorded,
					Entity = new BusinessEventEntity { Code = EntityRegistry.PosOrder, Id = 700 + i.ID },
					Actor = new BusinessEventActor(), Context = new BusinessEventContext { CompanyId = Co },
					PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = at,
					Payload = JsonNode.Parse($$"""{"itemId":{{i.ID}},"warehouseId":{{wh.ID}},"itemName":"{{i.Name}}","itemCode":"{{i.ItemCode}}"}"""),
				});
			Assert.Equal(4, f.TasksFor(Co).Count);
			Task<KitchenRestockResult> Pass() => KitchenRestockReconcile.RunAsync(f.Db, f.Orchestration, Co);

			OnHand(flour, 5);
			Assert.Equal(new KitchenRestockResult(0), await Pass());          // only the old receipt: still short

			DateTime later = DateTime.UtcNow.AddMinutes(5);
			In(flour, keeper.UserId, later);                                    // by the keeper's user id
			In(oil, null, later); OnHand(oil, 5);                               // nobody named
			In(salt, outsider.ID.ToString(), later); OnHand(salt, 5);           // another company's employee: not a credit
			In(rice, keeper.ID.ToString(), later); OnHand(rice, 0);             // came in and ran out again
			Assert.Equal(new KitchenRestockResult(3), await Pass());
			Assert.Equal(new KitchenRestockResult(0), await Pass());

			var t = f.TasksFor(Co).ToDictionary(x => x.EntityId!.Value);
			Assert.Equal((TaskStatuses.Done, keeper.ID, true), (t[flour.ID].Status, t[flour.ID].AssigneeEmployeeId, t[flour.ID].CountsForProductivity != false));
			Assert.Equal((TaskStatuses.Done, 0, (bool?)false), (t[oil.ID].Status, t[oil.ID].AssigneeEmployeeId, t[oil.ID].CountsForProductivity));
			Assert.Equal((TaskStatuses.Done, 0, (bool?)false), (t[salt.ID].Status, t[salt.ID].AssigneeEmployeeId, t[salt.ID].CountsForProductivity));
			Assert.NotEqual(TaskStatuses.Done, t[rice.ID].Status);
			Assert.Equal(later, t[flour.ID].CompletedAt!.Value, TimeSpan.FromSeconds(1));
		}
	}
}
