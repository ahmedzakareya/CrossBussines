using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: the kitchen. A shortage becomes ONE restock task per item, warehouse and day in the team
	// queue; a cooked-then-cancelled order becomes a waste-review task; normal consumption is silent.
	public class TasksHubKitchenTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime At = new(2026, 12, 10, 13, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new KitchenShortageRule(), new KitchenWasteReviewRule() });

		private static BusinessEventEnvelope Event(string type, int orderId, string json, DateTime? at = null) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.PosOrder, Id = orderId },
			Actor = new BusinessEventActor { EmployeeId = null },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = at ?? At,
			Payload = JsonNode.Parse(json),
		};

		private static string Shortage(int orderId, int itemId) =>
			$$"""{"orderId":{{orderId}},"lineId":1,"itemId":{{itemId}},"required":2.5,"consumed":0.5,"shortfall":2.0,"warehouseId":4,"itemName":"دقيق","itemNameEn":"Flour","itemCode":"RM-010","warehouseName":"مخزن المطبخ","warehouseNameEn":"Kitchen store"}""";

		[Fact]
		public async Task Shortages_of_one_item_on_one_day_share_one_restock_task_in_the_team_queue()
		{
			using var f = Fixture();
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ShortageRecorded, 501, Shortage(501, 10)));
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ShortageRecorded, 502, Shortage(502, 10)));   // same shelf, same day
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal("نقص مكوّن في المطبخ: دقيق — مخزن المطبخ", t.Title);
			Assert.Equal(TaskTypeCatalogue.KitchenShortage, t.TaskTypeCode);
			Assert.Equal(At.Date, t.DueDate?.Date);

			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ShortageRecorded, 503, Shortage(503, 11)));   // another item
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ShortageRecorded, 504, Shortage(504, 10), At.AddDays(1)));   // next day
			Assert.Equal(3, f.TasksFor(Co).Count());
		}

		[Fact]
		public async Task Waste_with_value_opens_a_review_task_and_consumption_or_zero_waste_does_not()
		{
			using var f = Fixture();
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ConsumptionRecorded, 601, """{"orderId":601,"lineId":1,"warehouseId":4}"""));
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.WasteRecorded, 602, """{"orderId":602,"value":0}"""));
			Assert.Empty(f.TasksFor(Co));

			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.WasteRecorded, 603, """{"orderId":603,"value":12.75,"reason":"x","receiptNo":"T1-0042"}"""));
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.WasteRecorded, 603, """{"orderId":603,"value":12.75,"receiptNo":"T1-0042"}"""));   // replay
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal("مراجعة هدر المطبخ: الطلب T1-0042 — بقيمة 12.75", t.Title);
			Assert.Equal(TaskTypeCatalogue.KitchenWaste, t.TaskTypeCode);
			Assert.Equal(At.Date.AddDays(1), t.DueDate?.Date);
		}
	}
}
