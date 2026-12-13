using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §5, basis ExcludingHold: time ON HOLD (Task.HoldApproved → Task.HoldResumed) is taken out of BOTH sides —
	// the finished samples a baseline is built from, and the elapsed time of an open task measured against it.
	public class TasksHubHoldTimeTests
	{
		private const int Co = 1, OtherCo = 2;
		private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
		private const string Consult = "Hospital.Consultation";

		private static void Hold(PlatformTestHost host, int taskId, string type, DateTime at, int company = Co)
		{
			host.Seed.BusinessEvents.Add(new BusinessEvent
			{
				EventUid = Guid.NewGuid(), CompanyID = company, EntityType = "Task", EntityId = taskId, EventType = type,
				PayloadVersion = 1, Visibility = "Internal", CreatedAt = at,
			});
			host.Seed.SaveChanges();
		}

		[Fact]
		public void Within_counts_only_hold_inside_the_window_and_an_unresumed_hold_runs_to_the_end()
		{
			var s = Now; var e = Now.AddMinutes(100);
			Assert.Equal(30, TaskHoldTime.Within(new[] { (s.AddMinutes(10), true), (s.AddMinutes(40), false) }, s, e, null));
			Assert.Equal(20, TaskHoldTime.Within(new[] { (s.AddMinutes(-50), true), (s.AddMinutes(20), false) }, s, e, null));   // clipped at the start
			Assert.Equal(40, TaskHoldTime.Within(new[] { (s.AddMinutes(60), true) }, s, e, null));                               // completed while held
			Assert.Equal(25, TaskHoldTime.Within(new[] { (s.AddMinutes(0), true), (s.AddMinutes(10), false), (s.AddMinutes(85), true) }, s, e, null) );
			Assert.Equal(0, TaskHoldTime.Within(new[] { (s.AddMinutes(10), false) }, s, e, null));                               // a resume with no hold
			Assert.Equal(70, TaskHoldTime.Within(null, s, e, s.AddMinutes(30)));                                                 // a stamp older than the events
		}

		[Fact]
		public async Task Hold_time_leaves_the_baseline_and_the_open_tasks_elapsed_time()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var done = new List<TaskItem>();
			for (int m = 10; m <= 100; m += 10)
			{
				var t = new TaskItem
				{
					CompanyId = Co, Title = "t", Status = TaskStatuses.Done, TaskTypeCode = Consult, AssigneeEmployeeId = 10, CreatedByEmployeeId = 99,
					CreatedAt = Now.AddDays(-5).AddMinutes(-m), CompletedAt = Now.AddDays(-5),
				};
				host.Seed.TaskItems.Add(t); done.Add(t);
			}
			var open = new TaskItem
			{
				CompanyId = Co, Title = "o", Status = TaskStatuses.InProgress, TaskTypeCode = Consult, AssigneeEmployeeId = 10, CreatedByEmployeeId = 99,
				CreatedAt = Now.AddDays(-1), StartedAt = Now.AddMinutes(-120), HoldApprovedAtUtc = Now.AddMinutes(-100),
			};
			host.Seed.TaskItems.Add(open);
			await host.Seed.SaveChangesAsync();

			// The 100-minute task sat 60 minutes on hold → 40. Another company's events on the same id change nothing.
			var slow = done[^1];
			Hold(host, slow.ID, TaskEvents.HoldApproved, Now.AddDays(-5).AddMinutes(-90));
			Hold(host, slow.ID, TaskEvents.HoldResumed, Now.AddDays(-5).AddMinutes(-30));
			Hold(host, done[0].ID, TaskEvents.HoldApproved, Now.AddDays(-5).AddMinutes(-10), company: OtherCo);

			var stats = new TaskDurationStats(host.Db, () => Now);
			var b = await stats.BaselineAsync(Co, Consult, 10, null);
			// 10,20,30,40,40,50,60,70,80,90 → median (rank 5) 40, P90 (rank 9) 80.
			Assert.Equal((TaskHoldTime.Basis, 10, 40, 80), (b.DurationBasis, b.SampleSize, b.MedianMinutes, b.P90Minutes));

			// The open task: 120 minutes since it started, 100 of them on hold (stamp, no events) → 20, no overrun.
			var o = (await stats.ForOpenTasksAsync(Co, new[] { open.ID }))[open.ID];
			Assert.Equal((20, false), (o.ElapsedMinutes, o.IsOverrun));
		}
	}
}
