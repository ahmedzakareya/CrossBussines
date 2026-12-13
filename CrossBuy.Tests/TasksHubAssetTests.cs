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
	// Tasks hub: fixed assets. Registered / disposed / maintained-off-schedule are work done; an active
	// maintenance schedule always has exactly one open "maintenance due" task that follows its date.
	public class TasksHubAssetTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

		// same order as Program.cs: close before open
		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new AssetWorkRule(), new MaintenanceDueCloseRule(), new MaintenanceDueOpenRule() });

		private static BusinessEventEnvelope Event(string type, int assetId, FixedAssetEventPayload p, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.FixedAsset, Id = assetId },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = At,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(p, Web)),
		};

		private static FixedAssetEventPayload Sched(DateTime? prev, DateTime next, bool active = true) =>
			new() { AssetNo = "FA-2026-0007", AssetName = "مولد كهرباء", ScheduleId = 31, ScheduleTitle = "تغيير زيت", PreviousDue = prev, NextDue = next, ScheduleActive = active };

		[Fact]
		public async Task A_schedule_keeps_one_open_due_task_that_moves_with_its_date_and_closes_when_done()
		{
			using var f = Fixture();
			var planner = f.AddEmployee(Co, "planner");
			var tech = f.AddEmployee(Co, "technician");
			var jan = new DateTime(2027, 1, 15); var feb = new DateTime(2027, 2, 1); var mar = new DateTime(2027, 3, 1);

			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.MaintenanceScheduled, 7, Sched(null, jan), planner.ID));       // created
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.MaintenanceScheduled, 7, Sched(jan, jan), planner.ID));        // saved, same date
			var open = Assert.Single(f.TasksFor(Co));
			Assert.Equal("صيانة مستحقة: FA-2026-0007 — تغيير زيت", open.Title);
			Assert.Equal(jan, open.DueDate?.Date);
			Assert.Equal(TaskTypeCatalogue.MaintenanceDue, open.TaskTypeCode);

			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.MaintenanceScheduled, 7, Sched(jan, feb), planner.ID));        // moved
			var afterMove = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, afterMove.Count);
			Assert.Equal(TaskStatuses.Done, afterMove[0].Status);                 // the January one, closed as not-work
			Assert.NotEqual(TaskStatuses.Done, afterMove[1].Status);
			Assert.Equal(feb, afterMove[1].DueDate?.Date);

			// the technician logs it: February's task is theirs and done, March's opens; no separate work-done task
			var done = new FixedAssetEventPayload { AssetNo = "FA-2026-0007", ScheduleId = 31, ScheduleTitle = "تغيير زيت", PreviousDue = feb, NextDue = mar, ScheduleActive = true, Amount = 40m };
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Maintained, 7, done, tech.ID));
			var all = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, all.Count);
			Assert.Equal(TaskStatuses.Done, all[1].Status);
			Assert.Equal(tech.ID, all[1].AssigneeEmployeeId);
			Assert.Equal(mar, all[2].DueDate?.Date);
			Assert.DoesNotContain(all, t => t.TaskTypeCode == TaskTypeCatalogue.AssetMaintained);

			// stopped: March's closes, nothing opens
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.MaintenanceScheduled, 7, Sched(mar, mar, active: false), planner.ID));
			Assert.All(f.TasksFor(Co), t => Assert.Equal(TaskStatuses.Done, t.Status));
			Assert.Equal(3, f.TasksFor(Co).Count());
		}

		[Fact]
		public async Task Registered_disposed_and_unscheduled_maintenance_are_work_but_a_receipts_asset_is_not()
		{
			using var f = Fixture();
			var acc = f.AddEmployee(Co, "accountant");
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Acquired, 7, new() { AssetNo = "FA-2026-0007", AssetName = "مولد", Amount = 9000m }, acc.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Acquired, 8, new() { AssetNo = "FA-2026-0008", Source = FixedAssetEvents.SourceGoodsReceipt }, acc.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Maintained, 7, new() { AssetNo = "FA-2026-0007", Amount = 15m }, acc.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Disposed, 7, new() { AssetNo = "FA-2026-0007", AssetName = "مولد" }, acc.ID));

			var t = f.TasksFor(Co).OrderBy(x => x.ID).ToList();
			Assert.Equal(new[] { "تسجيل أصل ثابت: FA-2026-0007 — مولد", "صيانة أصل: FA-2026-0007", "استبعاد أصل ثابت: FA-2026-0007 — مولد" }, t.Select(x => x.Title));
			Assert.All(t, x => Assert.Equal(TaskOrigins.WorkDone, x.Origin));
		}

		[Fact]
		public void The_depreciation_run_is_presented_and_mapped()
		{
			var json = JsonSerializer.Serialize(new DepreciationRunPayload { Period = "2026-11", Assets = 12, Total = 3400m, JournalNumber = "JV-1" }, Web);
			Assert.True(TimelineEventPresenter.TryPresent(JournalEntryEvents.DepreciationPosted, 1, json, out var p, out _));
			Assert.Equal("ترحيل الإهلاك الشهري", p!.TitleAr);
			Assert.Contains("12", p.DescriptionAr);
			Assert.Equal(TaskTypeCatalogue.DepreciationRun, BusinessDocumentWorkRule.Map[JournalEntryEvents.DepreciationPosted].Type);
			foreach (var e in new[] { FixedAssetEvents.Acquired, FixedAssetEvents.Disposed, FixedAssetEvents.Maintained, FixedAssetEvents.MaintenanceScheduled })
				Assert.True(BusinessEventTypes.TryValidate(e, EntityRegistry.FixedAsset, out var err), err);
		}

		[Fact]
		public async Task The_english_title_carries_the_assets_english_name_and_falls_back_to_the_arabic_one()
		{
			using var f = Fixture();
			var acc = f.AddEmployee(Co, "acc-en");
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Acquired, 8, new() { AssetNo = "FA-0001", AssetName = "سيارة الشركة", AssetNameEn = "Company Car", Amount = 1m }, acc.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Acquired, 9, new() { AssetNo = "FA-0002", AssetName = "مولد", Amount = 1m }, acc.ID));
			var ts = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(("تسجيل أصل ثابت: FA-0001 — سيارة الشركة", "Fixed asset registered: FA-0001 — Company Car"), (ts[0].Title, ts[0].TitleEn));
			Assert.Equal("Fixed asset registered: FA-0002 — مولد", ts[1].TitleEn);
		}
	}
}
