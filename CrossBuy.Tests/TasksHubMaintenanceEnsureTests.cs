using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Tests.TestSupport;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub §9.28: an active maintenance schedule whose "maintenance due" task was never made gets the
	// same fact a save raises; one that has its task, or is stopped, gets nothing.
	public class TasksHubMaintenanceEnsureTests
	{
		private const int Co = 1;

		private sealed class RecordingEvents : IBusinessEventService
		{
			public readonly List<BusinessEventRecord> Recorded = new();
			public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
			{ Recorded.Add(record); return Task.FromResult((long)Recorded.Count); }
			public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored)
				=> throw new InvalidOperationException("not used");
		}

		[Fact]
		public async Task Only_active_schedules_without_their_task_raise_the_fact()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var asset = new FixedAsset { CompanyID = Co, AssetNo = "FA-T-1", Name = "مولد", AcquisitionDate = DateTime.Today.AddYears(-1), Cost = 1000m };
			host.Seed.FixedAssets.Add(asset);
			await host.Seed.SaveChangesAsync();
			var due = DateTime.Today.AddDays(-3);
			var missing = new MaintenanceSchedule { CompanyID = Co, AssetId = asset.ID, Title = "تغيير زيت", NextDueDate = due, IsActive = true };
			var covered = new MaintenanceSchedule { CompanyID = Co, AssetId = asset.ID, Title = "فحص", NextDueDate = due, IsActive = true };
			var stopped = new MaintenanceSchedule { CompanyID = Co, AssetId = asset.ID, Title = "معايرة", NextDueDate = due, IsActive = false };
			host.Seed.MaintenanceSchedules.AddRange(missing, covered, stopped);
			await host.Seed.SaveChangesAsync();
			host.Seed.TaskAutoLogs.Add(new TaskAutoLog { CompanyId = Co, TaskId = 1, CreatedAt = DateTime.UtcNow,
				RuleKey = MaintenanceDueOpenRule.KeyFor(covered.ID, covered.NextDueDate) });
			await host.Seed.SaveChangesAsync();
			var ev = new RecordingEvents();
			var svc = new MaintenanceService(host.Db, null!, ev);

			int raised = await svc.EnsureDueTasksAsync(Co);

			Assert.Equal(1, raised);
			var e = Assert.Single(ev.Recorded);
			Assert.Equal(FixedAssetEvents.MaintenanceScheduled, e.EventType);
			Assert.Equal(asset.ID, e.EntityId);
			var p = Assert.IsType<FixedAssetEventPayload>(e.Payload);
			Assert.Equal((missing.ID, due.Date, true, (DateTime?)null), (p.ScheduleId!.Value, p.NextDue!.Value, p.ScheduleActive, p.PreviousDue));
			Assert.EndsWith($":ensure:{due:yyyyMMdd}", e.DedupKey);
		}
	}
}
