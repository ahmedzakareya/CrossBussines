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
	// Tasks hub §9.30: each lab and imaging step done by a person is one finished task credited to that person, titled by
	// the order (never the patient), timed from the order's own times; a step with no person (autoverification) is no task,
	// and a redelivered fact is no second task.
	public class TasksHubHospitalOrderWorkTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime Start = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new LabResultWorkRule(), new LabVerifyWorkRule(), new RadScanWorkRule(), new RadReportWorkRule() });

		private static BusinessEventEnvelope Event(string type, string entity, int id, int? actor, string no, string name, string? nameEn) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = Start.AddHours(5),
			Payload = JsonNode.Parse(JsonSerializer.Serialize(new HospitalOrderWorkPayload(no, name, nameEn, Start, Start.AddMinutes(25)), Web)),
		};

		[Fact]
		public async Task Each_lab_and_imaging_step_is_one_finished_task_for_the_person_who_did_it()
		{
			using var f = Fixture();
			var tech = f.AddEmployee(Co, "tech");
			var path = f.AddEmployee(Co, "path");
			var radTech = f.AddEmployee(Co, "radtech");
			var radiologist = f.AddEmployee(Co, "radiologist");

			var resulted = Event(HospitalOrderWorkEvents.LabResulted, EntityRegistry.HospitalLabOrder, 5, tech.ID, "LAB-000005", "صورة دم كاملة", "Complete blood count");
			await f.Orchestration.ProjectAsync(resulted);
			await f.Orchestration.ProjectAsync(resulted);   // redelivery
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.LabVerified, EntityRegistry.HospitalLabOrder, 5, path.ID, "LAB-000005", "صورة دم كاملة", "Complete blood count"));
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.LabVerified, EntityRegistry.HospitalLabOrder, 6, null, "LAB-000006", "سكر", null));   // autoverified
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.RadScanned, EntityRegistry.HospitalRadOrder, 9, radTech.ID, "RAD-000009", "أشعة صدر", "Chest X-ray"));
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.RadSigned, EntityRegistry.HospitalRadOrder, 9, radiologist.ID, "RAD-000009", "أشعة صدر", "Chest X-ray"));

			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(4, tasks.Count);
			Assert.Equal(
				new[] { (TaskTypeCatalogue.LabResult, tech.ID), (TaskTypeCatalogue.LabVerify, path.ID), (TaskTypeCatalogue.RadScan, radTech.ID), (TaskTypeCatalogue.RadReport, radiologist.ID) },
				tasks.Select(t => (t.TaskTypeCode!, t.AssigneeEmployeeId)).ToArray());
			Assert.Equal("إدخال نتيجة تحليل: LAB-000005 — صورة دم كاملة", tasks[0].Title);
			Assert.Equal("Lab result entered: LAB-000005 — Complete blood count", tasks[0].TitleEn);
			Assert.Equal("Imaging report signed: RAD-000009 — Chest X-ray", tasks[3].TitleEn);
			Assert.All(tasks, t =>
			{
				Assert.Equal(TaskStatuses.Done, t.Status);
				Assert.Equal(TaskOrigins.WorkDone, t.Origin);
				Assert.Equal((Start, Start.AddMinutes(25)), (t.StartedAt!.Value, t.CompletedAt!.Value));
			});
			Assert.Equal((EntityRegistry.HospitalRadOrder, (int?)9), (tasks[2].EntityType, tasks[2].EntityId));
		}
	}
}
