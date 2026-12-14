using CrossBuy.BL.TasksCalendar;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.19 (owner 2026-12-14 «موافق عليهم كلهم»): dependency arrows on the timeline.
	//   · an arrow is drawn only when BOTH ends are on the screen — never toward a task the authorised read withheld;
	//   · another company's edge never appears;
	//   · a finish-bound edge whose successor is due before its predecessor (plus the lag) is a clash; start-bound
	//     kinds are never judged, because a bar's start is its creation day, not a planned start.
	public class TasksHubTimelineArrowTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static int AddTask(OrchestrationFixture f, int company = Co)
		{
			var t = new TaskItem { CompanyId = company, Title = "ع" + Guid.NewGuid().ToString("N")[..4], Status = "New", Priority = "Normal",
				DueDate = DateTime.UtcNow.Date.AddDays(3), CreatedAt = DateTime.UtcNow.AddDays(-1) };
			f.Db.TaskItems.Add(t); f.Db.SaveChanges();
			return t.ID;
		}

		private static void Edge(OrchestrationFixture f, int pred, int succ, int company = Co, string kind = TaskDependencyKinds.FinishToStart)
		{
			f.Db.TaskDependencies.Add(new TaskDependency { CompanyId = company, PredecessorTaskId = pred, SuccessorTaskId = succ, Kind = kind, CreatedAt = DateTime.UtcNow });
			f.Db.SaveChanges();
		}

		[Fact]
		public async Task Edges_are_returned_only_when_both_ends_are_shown_and_only_for_the_company()
		{
			using var f = new OrchestrationFixture();
			int a = AddTask(f), b = AddTask(f), hidden = AddTask(f);
			int x = AddTask(f, OrchestrationFixture.CompanyB), y = AddTask(f, OrchestrationFixture.CompanyB);
			Edge(f, a, b);
			Edge(f, hidden, b);                                        // its predecessor is not on the screen
			Edge(f, b, hidden, kind: TaskDependencyKinds.StartToStart); // its successor is not on the screen
			Edge(f, x, y, OrchestrationFixture.CompanyB);             // another company

			var svc = new TaskDependencyService(f.Db);
			var edges = await svc.EdgesAmongAsync(Co, new[] { a, b, x, y });
			var e = Assert.Single(edges);
			Assert.Equal((a, b, TaskDependencyKinds.FinishToStart), (e.PredecessorTaskId, e.SuccessorTaskId, e.Kind));

			Assert.Empty(await svc.EdgesAmongAsync(Co, Array.Empty<int>()));
			Assert.Empty(await svc.EdgesAmongAsync(0, new[] { a, b }));   // unresolved company reads nothing
		}

		[Fact]
		public void A_finish_bound_edge_clashes_when_the_successor_is_due_first_start_bound_never_does()
		{
			var d = new DateTime(2026, 12, 14);
			Assert.True(TaskDependencyEdge.Clashes(TaskDependencyKinds.FinishToStart, 0, d, d.AddDays(-1)));
			Assert.False(TaskDependencyEdge.Clashes(TaskDependencyKinds.FinishToStart, 0, d, d));
			Assert.True(TaskDependencyEdge.Clashes(TaskDependencyKinds.FinishToStart, 2, d, d.AddDays(1)));   // the lag counts
			Assert.False(TaskDependencyEdge.Clashes(TaskDependencyKinds.FinishToStart, -2, d, d.AddDays(-1))); // a lead allows it
			Assert.True(TaskDependencyEdge.Clashes(TaskDependencyKinds.FinishToFinish, 0, d, d.AddDays(-3)));
			Assert.False(TaskDependencyEdge.Clashes(TaskDependencyKinds.StartToStart, 0, d, d.AddDays(-30)));
			Assert.False(TaskDependencyEdge.Clashes(TaskDependencyKinds.StartToFinish, 0, d, d.AddDays(-30)));
		}
	}
}
