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
	// Tasks hub §9.31: admitting, discharging and signing the discharge summary are finished work for the person who
	// did each; a pre-authorization request opens one task in the queue, due the next day, closed by whoever records
	// the payer's answer - and request 5's answer never closes request 50's task.
	public class TasksHubHospitalStayWorkTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new HospitalAdmitWorkRule(), new HospitalDischargeWorkRule(), new HospitalDischargeSummaryWorkRule(), new HospitalPreauthRule() });

		private static BusinessEventEnvelope Event(string type, string entity, int id, int? actor, object payload) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = At.AddHours(1),
			Payload = JsonNode.Parse(JsonSerializer.Serialize(payload, Web)),
		};

		[Fact]
		public async Task Admit_discharge_and_summary_are_finished_work_for_whoever_did_each()
		{
			using var f = Fixture();
			var clerk = f.AddEmployee(Co, "clerk");
			var nurse = f.AddEmployee(Co, "nurse");
			var doctor = f.AddEmployee(Co, "doctor");
			var admitted = Event(HospitalStayWorkEvents.Admitted, EntityRegistry.HospitalAdmission, 12, clerk.ID, new HospitalStayWorkPayload(null, At));
			await f.Orchestration.ProjectAsync(admitted);
			await f.Orchestration.ProjectAsync(admitted);   // redelivery
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.SummarySigned, EntityRegistry.HospitalAdmission, 12, doctor.ID, new HospitalStayWorkPayload(null, At.AddDays(3))));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.Discharged, EntityRegistry.HospitalAdmission, 12, nurse.ID, new HospitalStayWorkPayload(null, At.AddDays(3))));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.Discharged, EntityRegistry.HospitalAdmission, 13, null, new HospitalStayWorkPayload(null, At)));   // nobody

			var tasks = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(
				new[] { (TaskTypeCatalogue.HospitalAdmit, clerk.ID), (TaskTypeCatalogue.HospitalDischargeSummary, doctor.ID), (TaskTypeCatalogue.HospitalDischarge, nurse.ID) },
				tasks.Select(t => (t.TaskTypeCode!, t.AssigneeEmployeeId)).ToArray());
			Assert.Equal("قبول مريض للتنويم: تنويم #12", tasks[0].Title);
			Assert.Equal("Discharge summary signed: admission #12", tasks[1].TitleEn);
			Assert.All(tasks, t => Assert.Equal((TaskStatuses.Done, TaskOrigins.WorkDone, EntityRegistry.HospitalAdmission), (t.Status, t.Origin, t.EntityType)));
			Assert.Equal(At.AddDays(3), tasks[2].CompletedAt);
		}

		[Fact]
		public async Task A_preauth_request_waits_in_the_queue_until_its_own_answer_is_recorded()
		{
			using var f = Fixture();
			var desk = f.AddEmployee(Co, "desk");
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.PreauthRequested, EntityRegistry.HospitalPreauth, 5, desk.ID, new HospitalPreauthPayload("PA-000005", At)));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.PreauthRequested, EntityRegistry.HospitalPreauth, 50, desk.ID, new HospitalPreauthPayload("PA-000050", At)));

			var open = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, open.Count);
			Assert.Equal("متابعة موافقة التأمين المسبقة: PA-000005", open[0].Title);
			Assert.Equal((0, TaskStatuses.New, At.AddDays(1).Date), (open[0].AssigneeEmployeeId, open[0].Status, open[0].DueDate!.Value.Date));

			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.PreauthDecided, EntityRegistry.HospitalPreauth, 5, desk.ID, new HospitalPreauthPayload("PA-000005", At.AddHours(3), true)));
			var after = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(TaskStatuses.Done, after[0].Status);
			Assert.NotEqual(TaskStatuses.Done, after[1].Status);   // 50 is still waiting for its payer
		}

		// The hourly pass gives every request still waiting for its payer its follow-up task, once, due the day after it
		// was made; answered requests and requests that already have their task get nothing.
		[Fact]
		public async Task Waiting_requests_without_their_task_get_it_once_due_the_day_after_the_request()
		{
			using var f = Fixture();
			var asked = new DateTime(2026, 11, 3, 7, 0, 0, DateTimeKind.Utc);
			CrossBuy.Models.Context.Hospital.HospitalPreauth Pa(string no, string status) => new()
				{ CompanyId = Co, RequestNo = no, PatientId = 1, PayerId = 1, PolicyId = 1, ServiceId = int.Parse(no[^1..]), Amount = 10m, Status = status, RequestedAt = asked };
			var waiting = Pa("PA-000001", CrossBuy.Models.Context.Hospital.HospitalPreauthStatus.Pending);
			var covered = Pa("PA-000002", CrossBuy.Models.Context.Hospital.HospitalPreauthStatus.Pending);
			var answered = Pa("PA-000003", CrossBuy.Models.Context.Hospital.HospitalPreauthStatus.Approved);
			f.Db.AddRange(waiting, covered, answered);
			await f.Db.SaveChangesAsync();
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.PreauthRequested, EntityRegistry.HospitalPreauth, covered.ID, null, new HospitalPreauthPayload("PA-000002", asked)));

			Assert.Equal(1, await HospitalPreauthEnsure.EnsureAsync(f.Db, f.Orchestration, Co));
			Assert.Equal(0, await HospitalPreauthEnsure.EnsureAsync(f.Db, f.Orchestration, Co));

			var t = Assert.Single(f.TasksFor(Co), x => x.EntityId == waiting.ID);
			Assert.Equal(("متابعة موافقة التأمين المسبقة: PA-000001", asked.AddDays(1).Date), (t.Title, t.DueDate!.Value.Date));
			Assert.Equal(2, f.TasksFor(Co).Count);
			Assert.Empty(f.Db.Set<CrossBuy.Models.Context.Platform.BusinessEvent>().ToList());   // nothing pretends to be history
		}
	}
}
