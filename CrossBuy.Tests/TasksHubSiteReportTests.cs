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
	// Tasks hub: a construction daily site report is the site engineer's work when submitted, then a
	// review task and an approval task for the project's team queue, each closed by the person who acted.
	public class TasksHubSiteReportTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new SiteReportWorkRule(), new SiteReportReviewRule(), new SiteReportApprovalRule() });

		private static BusinessEventEnvelope Event(string type, int id, int actor, int minutes) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.DailySiteReport, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = At.AddMinutes(minutes),
			Payload = JsonNode.Parse(JsonSerializer.Serialize(new SiteReportEventPayload
			{ ProjectCode = "PRJ-7", ProjectName = "برج النخيل", SiteName = "الموقع أ", ReportDate = new DateTime(2026, 12, 9), RevisionNo = 1, At = At.AddMinutes(minutes) }, Web)),
		};

		[Fact]
		public async Task Submit_review_approve_is_three_pieces_of_work_by_three_people()
		{
			using var f = Fixture();
			var engineer = f.AddEmployee(Co, "engineer");
			var reviewer = f.AddEmployee(Co, "reviewer");
			var approver = f.AddEmployee(Co, "approver");

			await f.Orchestration.ProjectAsync(Event(SiteReportEvents.Submitted, 300, engineer.ID, 0));
			var afterSubmit = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, afterSubmit.Count);
			Assert.Equal("تقرير موقع يومي: PRJ-7 · 2026-12-09", afterSubmit[0].Title);
			Assert.Equal(TaskStatuses.Done, afterSubmit[0].Status);
			Assert.Equal(engineer.ID, afterSubmit[0].AssigneeEmployeeId);
			Assert.Equal("مراجعة تقرير موقع: PRJ-7 · 2026-12-09", afterSubmit[1].Title);
			Assert.NotEqual(TaskStatuses.Done, afterSubmit[1].Status);

			await f.Orchestration.ProjectAsync(Event(SiteReportEvents.Reviewed, 300, reviewer.ID, 40));
			await f.Orchestration.ProjectAsync(Event(SiteReportEvents.Approved, 300, approver.ID, 90));

			var all = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, all.Count);
			Assert.All(all, t => Assert.Equal(TaskStatuses.Done, t.Status));
			Assert.Equal(reviewer.ID, all[1].AssigneeEmployeeId);
			Assert.Equal("اعتماد تقرير موقع: PRJ-7 · 2026-12-09", all[2].Title);
			Assert.Equal(approver.ID, all[2].AssigneeEmployeeId);
			Assert.Equal(new[] { TaskTypeCatalogue.SiteReport, TaskTypeCatalogue.SiteReportReview, TaskTypeCatalogue.SiteReportApproval }, all.Select(t => t.TaskTypeCode));
			Assert.Equal(new[] { TaskOrigins.WorkDone, TaskOrigins.Rule, TaskOrigins.Rule }, all.Select(t => t.Origin));
		}

		[Fact]
		public void The_event_names_are_canonical_for_the_registered_entity()
		{
			foreach (var t in new[] { SiteReportEvents.Submitted, SiteReportEvents.Reviewed, SiteReportEvents.Approved })
				Assert.True(BusinessEventTypes.TryValidate(t, EntityRegistry.DailySiteReport, out var e), e);
		}
	}
}
