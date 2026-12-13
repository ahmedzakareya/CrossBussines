using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: a cashier's unit of work is the SHIFT. One WorkDone task per closed shift, for the cashier
	// who opened it, timed from opening to closing, with the number of sales in the title.
	public class TasksHubPosShiftTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static BusinessEventEnvelope Closed(int shiftId, PosShiftClosedPayload p, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = PosWorkEvents.ShiftClosed,
			Entity = new BusinessEventEntity { Code = EntityRegistry.PosShift, Id = shiftId },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = p.ClosedAt,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(p, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
		};

		[Fact]
		public async Task A_closed_shift_is_one_work_done_task_for_the_cashier_who_opened_it_timed_by_the_shift()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new PosShiftWorkRule() });
			var cashier = f.AddEmployee(Co, "cashier");
			var manager = f.AddEmployee(Co, "manager");
			var opened = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);
			var ev = Closed(77, new PosShiftClosedPayload("Lane 3", "Morning", cashier.ID, manager.ID, opened, opened.AddHours(8), 143, 9120.5m, -2m), manager.ID);

			await f.Orchestration.ProjectAsync(ev);
			await f.Orchestration.ProjectAsync(ev);   // redelivered

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(cashier.ID, t.AssigneeEmployeeId);                 // the cashier, not the manager who closed it
			Assert.Equal("وردية كاشير: Lane 3 · صباحية — 143 فاتورة", t.Title);
			Assert.Equal("Cashier shift: Lane 3 · Morning — 143 sales", t.TitleEn);
			Assert.Equal(TaskOrigins.WorkDone, t.Origin);
			Assert.Equal(TaskStatuses.Done, t.Status);
			Assert.Equal(opened, t.StartedAt);
			Assert.Equal(opened.AddHours(8), t.CompletedAt);
			Assert.Equal(TaskTypeCatalogue.PosShift, t.TaskTypeCode);
			Assert.Equal(EntityRegistry.PosShift, t.EntityType);
		}

		[Theory]
		[InlineData(0, "لا مبيعات")]
		[InlineData(1, "فاتورة واحدة")]
		[InlineData(2, "فاتورتان")]
		[InlineData(7, "7 فواتير")]
		[InlineData(25, "25 فاتورة")]
		public void The_sales_count_reads_as_arabic_counts_do(int n, string expected) => Assert.Equal(expected, PosShiftWorkRule.SalesAr(n));

		[Fact]
		public void A_shift_with_nobody_on_it_makes_no_task()
		{
			var d = new PosShiftWorkRule().Decide(Closed(5, new PosShiftClosedPayload(null, null, null, null, DateTime.UtcNow, DateTime.UtcNow, 0, 0, 0), null));
			Assert.Equal(TaskProjectionAction.Ignore, d.Action);
		}

		[Fact]
		public void The_cashier_sale_and_the_shift_never_both_count()
		{
			Assert.DoesNotContain(PosWorkEvents.ShiftClosed, BusinessDocumentWorkRule.Map.Keys);
			Assert.Equal(EntityRegistry.PosShift + ".Closed", PosWorkEvents.ShiftClosed);
		}
	}
}
