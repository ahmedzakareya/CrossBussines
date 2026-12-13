using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub step 4: hospital and pharmacy work becomes tasks, measured from the SOURCE's times.
	public class TasksHubHospitalWorkTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
		{
			new HospitalConsultationWorkRule(), new HospitalConsultRequestRule(), new PharmacyDispenseWorkRule(),
			new HospitalReferralRule(), new PharmacyReturnWorkRule(), new StockDocumentWorkRule(),
		});

		// The payload exactly as the producer serialises it (BusinessEventService uses Web defaults).
		private static BusinessEventEnvelope Event(string type, int entityId, object payload, int? actor, DateTime at)
		{
			int dot = type.IndexOf('.');
			return new BusinessEventEnvelope
			{
				EventUid = Guid.NewGuid(),
				EventType = type,
				Entity = new BusinessEventEntity { Code = type[..dot], Id = entityId },
				Actor = new BusinessEventActor { EmployeeId = actor },
				Context = new BusinessEventContext { CompanyId = Co },
				PayloadVersion = 1,
				Visibility = BusinessEventVisibility.Internal,
				OccurredAt = at,
				Payload = JsonNode.Parse(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
			};
		}

		[Fact]
		public async Task A_signed_visit_is_work_done_for_the_doctor_with_the_visits_own_times_and_only_once()
		{
			using var f = Fixture();
			var doctor = f.AddEmployee(Co, "doc");
			var started = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
			var signed = started.AddMinutes(18);
			var ev = Event(HospitalWorkEvents.EncounterSigned, 900, new HospitalEncounterSignedPayload(doctor.ID, started, signed), actor: 999, signed.AddMinutes(5));

			var first = await f.Orchestration.ProjectAsync(ev);
			var again = await f.Orchestration.ProjectAsync(ev);

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(first.TaskId, again.TaskId);
			Assert.True(again.AlreadyProjected);
			Assert.Equal(TaskStatuses.Done, t.Status);
			Assert.Equal(TaskOrigins.WorkDone, t.Origin);
			Assert.Equal(TaskTypeCatalogue.HospitalConsultation, t.TaskTypeCode);
			Assert.Equal(doctor.ID, t.AssigneeEmployeeId);           // the payload's doctor, not the event's actor
			Assert.Equal(started, t.StartedAt);
			Assert.Equal(signed, t.CompletedAt);                     // the source's time, not the dispatch time
			Assert.Null(t.DueDate);                                  // done work is never overdue
			Assert.Equal(EntityRegistry.HospitalEncounter, t.EntityType);
			Assert.Equal(900, t.EntityId);
			Assert.DoesNotContain("Patient", t.Title);

			// The type row was seeded on first use, from the catalogue, for this company only.
			var type = Assert.Single(f.Db.TaskTypes.AsNoTracking().Where(x => x.Code == TaskTypeCatalogue.HospitalConsultation));
			Assert.Equal(Co, type.CompanyId);
			Assert.Equal("كشف طبي", type.NameAr);
		}

		[Fact]
		public async Task A_consult_request_queues_to_the_types_team_then_accept_claims_it_and_answer_closes_it()
		{
			using var f = Fixture();
			var b = f.AddEmployee(Co, "consultant");
			var team = new TaskTeam { CompanyId = Co, NameAr = "الباطنة", IsActive = true, CreatedAt = DateTime.UtcNow };
			f.Db.TaskTeams.Add(team); f.Db.SaveChanges();
			// A manager pointed the type at the team (the row exists before the first event).
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = TaskTypeCatalogue.HospitalConsultRequest, NameAr = "طلب استشارة تخصصية", Module = "Hospital", DefaultTeamId = team.ID, CreatedAt = DateTime.UtcNow });
			f.Db.SaveChanges();

			var asked = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);
			var due = asked.AddHours(4);
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultRequested, 31, new HospitalConsultRequestPayload("CR-000031", null, asked, due, "Urgent"), 5, asked));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(0, t.AssigneeEmployeeId);
			Assert.Equal(team.ID, t.AssigneeTeamId);
			Assert.Equal(due, t.DueDate);
			Assert.Equal(TaskStatuses.New, t.Status);
			Assert.Contains("CR-000031", t.Title);
			Assert.Contains("عاجلة", t.Title);

			var accepted = asked.AddMinutes(40);
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultAccepted, 31, new HospitalConsultRequestPayload("CR-000031", null, accepted, due, "Urgent"), b.ID, accepted));
			t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(TaskStatuses.InProgress, t.Status);
			Assert.Equal(b.ID, t.AssigneeEmployeeId);
			Assert.Equal(accepted, t.StartedAt);

			var answered = accepted.AddMinutes(25);
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultAnswered, 31, new HospitalConsultRequestPayload("CR-000031", null, answered, due, "Urgent"), b.ID, answered));
			t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(TaskStatuses.Done, t.Status);
			Assert.Equal(answered, t.CompletedAt);
			Assert.Equal(accepted, t.StartedAt);                     // the answer never moves the start
			Assert.True(t.CountsForProductivity ?? true);
		}

		[Fact]
		public async Task A_cancelled_consult_closes_without_counting_as_anyones_work_and_answer_without_accept_credits_the_answerer()
		{
			using var f = Fixture();
			var b = f.AddEmployee(Co, "answerer");
			var at = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultRequested, 40, new HospitalConsultRequestPayload("CR-000040", null, at, at.AddDays(1), "Routine"), 5, at));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultCancelled, 40, new HospitalConsultRequestPayload("CR-000040", null, at.AddHours(1), null, "Routine"), 5, at.AddHours(1)));
			var cancelled = f.TasksFor(Co).Single(t => t.EntityId == 40);
			Assert.Equal(TaskStatuses.Done, cancelled.Status);
			Assert.False(cancelled.CountsForProductivity);
			Assert.Equal(0, cancelled.AssigneeEmployeeId);           // nobody is credited with a cancellation
			Assert.DoesNotContain("عاجلة", cancelled.Title);

			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultRequested, 41, new HospitalConsultRequestPayload("CR-000041", null, at, at.AddDays(1), "Routine"), 5, at));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ConsultAnswered, 41, new HospitalConsultRequestPayload("CR-000041", null, at.AddHours(2), null, "Routine"), b.ID, at.AddHours(2)));
			var answered = f.TasksFor(Co).Single(t => t.EntityId == 41);
			Assert.Equal(b.ID, answered.AssigneeEmployeeId);
			Assert.Null(answered.StartedAt);                         // duration falls back to CreatedAt, never reads zero
			Assert.Equal(at.AddHours(2), answered.CompletedAt);
		}

		[Fact]
		public async Task A_dispense_is_work_done_for_the_pharmacist_and_a_second_fill_adds_no_second_task()
		{
			using var f = Fixture();
			var ph = f.AddEmployee(Co, "pharmacist");
			var verified = new DateTime(2026, 12, 4, 11, 0, 0, DateTimeKind.Utc);
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Dispensed, 77, new HospitalDispensedPayload("RX-77", verified, verified.AddMinutes(7)), ph.ID, verified.AddMinutes(7)));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Dispensed, 77, new HospitalDispensedPayload("RX-77", verified, verified.AddHours(3)), ph.ID, verified.AddHours(3)));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(ph.ID, t.AssigneeEmployeeId);
			Assert.Equal(TaskTypeCatalogue.PharmacyDispense, t.TaskTypeCode);
			Assert.Equal(verified, t.StartedAt);
			Assert.Equal(verified.AddMinutes(7), t.CompletedAt);
			Assert.Equal(EntityRegistry.HospitalDispense, t.EntityType);

			// No pharmacist on the event -> no task: work with nobody to credit is not invented.
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Dispensed, 78, new HospitalDispensedPayload("RX-78", verified, verified), null, verified));
			Assert.Single(f.TasksFor(Co));
		}

		[Fact]
		public async Task An_internal_referral_goes_to_the_named_doctor_and_closes_on_completion_an_external_one_is_no_task_and_a_decline_credits_nobody()
		{
			using var f = Fixture();
			var to = f.AddEmployee(Co, "cardio");
			var sent = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);

			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralSent, 60, new HospitalReferralPayload("REF-000060", "Internal", to.ID, sent, sent.AddDays(2), "Routine"), 5, sent));
			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(to.ID, t.AssigneeEmployeeId);
			Assert.Equal(TaskTypeCatalogue.HospitalReferral, t.TaskTypeCode);
			Assert.Equal(sent.AddDays(2), t.DueDate);
			Assert.StartsWith("إحالة: ", t.Title);

			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralAccepted, 60, new HospitalReferralPayload("REF-000060", "Internal", null, sent.AddHours(1), null, null), to.ID, sent.AddHours(1)));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralCompleted, 60, new HospitalReferralPayload("REF-000060", "Internal", null, sent.AddHours(5), null, null), to.ID, sent.AddHours(5)));
			t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(TaskStatuses.Done, t.Status);
			Assert.Equal(sent.AddHours(1), t.StartedAt);
			Assert.Equal(sent.AddHours(5), t.CompletedAt);

			// External: the patient leaves the hospital; there is no internal work to track.
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralSent, 61, new HospitalReferralPayload("REF-000061", "External", null, sent, sent.AddDays(1), "Urgent"), 5, sent));
			Assert.Single(f.TasksFor(Co));

			// Declined: closed, nobody credited.
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralSent, 62, new HospitalReferralPayload("REF-000062", "Internal", null, sent, sent.AddDays(1), "Urgent"), 5, sent));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.ReferralDeclined, 62, new HospitalReferralPayload("REF-000062", "Internal", null, sent.AddHours(2), null, null), to.ID, sent.AddHours(2)));
			var declined = f.TasksFor(Co).Single(x => x.EntityId == 62);
			Assert.Equal(TaskStatuses.Done, declined.Status);
			Assert.False(declined.CountsForProductivity);
			Assert.Equal(0, declined.AssigneeEmployeeId);
			Assert.StartsWith("إحالة عاجلة: ", declined.Title);
		}

		[Fact]
		public async Task Each_pharmacy_return_is_its_own_work_done_task_for_the_receiver()
		{
			using var f = Fixture();
			var ph = f.AddEmployee(Co, "returns");
			var at = new DateTime(2026, 12, 6, 13, 0, 0, DateTimeKind.Utc);
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Returned, 77, new HospitalDispenseReturnedPayload(501, "RX-77", 2m, at), ph.ID, at));
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Returned, 77, new HospitalDispenseReturnedPayload(501, "RX-77", 2m, at), ph.ID, at));   // redelivered
			await f.Orchestration.ProjectAsync(Event(HospitalWorkEvents.Returned, 77, new HospitalDispenseReturnedPayload(502, "RX-77", 1m, at.AddHours(1)), ph.ID, at.AddHours(1)));

			var rows = f.TasksFor(Co).OrderBy(x => x.ID).ToList();
			Assert.Equal(2, rows.Count);
			Assert.All(rows, x => { Assert.Equal(TaskStatuses.Done, x.Status); Assert.Equal(ph.ID, x.AssigneeEmployeeId); Assert.Equal(TaskTypeCatalogue.PharmacyReturn, x.TaskTypeCode); Assert.Equal(77, x.EntityId); });
			Assert.Equal(at, rows[0].CompletedAt);
		}

		[Fact]
		public async Task A_posted_stock_document_is_work_done_for_the_poster_once_and_its_timeline_arm_exists()
		{
			using var f = Fixture();
			var keeper = f.AddEmployee(Co, "storekeeper");
			var at = new DateTime(2026, 12, 7, 8, 30, 0, DateTimeKind.Utc);
			var ev = Event(StockWorkEvents.CountPosted, 12, new StockDocumentPostedPayload("CNT-0012", 40, -125.5m, keeper.ID, at), null, at);
			await f.Orchestration.ProjectAsync(ev);
			await f.Orchestration.ProjectAsync(ev);
			await f.Orchestration.ProjectAsync(Event(StockWorkEvents.TransferPosted, 13, new StockDocumentPostedPayload("TR-0013", 3, null, null, at), null, at));   // nobody to credit

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(keeper.ID, t.AssigneeEmployeeId);
			Assert.Equal(TaskTypeCatalogue.InventoryCount, t.TaskTypeCode);
			Assert.Equal(EntityRegistry.StockCount, t.EntityType);
			Assert.Equal("جرد مخزني: CNT-0012", t.Title);
			Assert.Equal(at, t.CompletedAt);

			foreach (var type in StockWorkEvents.All)
			{
				Assert.True(TimelineEventPresenter.TryPresent(type, 1,
					JsonSerializer.Serialize(new StockDocumentPostedPayload("X-1", 2, 1m, 5, at), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
					out var shown, out var error), error);
				Assert.False(string.IsNullOrWhiteSpace(shown!.TitleAr));
			}
		}

		[Fact]
		public async Task The_producers_event_types_pass_the_platform_contract_for_the_registered_entities()
		{
			using var f = Fixture();
			var events = new BusinessEventService(f.Db, new EntityRegistry(f.Db),
				new StubContextAccessor(new BusinessContext { CompanyId = Co, EmployeeId = 10, UserId = "u10", Source = BusinessContextSource.System }),
				NullLogger<BusinessEventService>.Instance);
			var now = DateTime.UtcNow;

			await using var tx = await f.Db.Database.BeginTransactionAsync();
			long a = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalEncounter, 1, HospitalWorkEvents.EncounterSigned, new HospitalEncounterSignedPayload(10, now, now), Co, "signed", now, default);
			long b = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalConsultRequest, 2, HospitalWorkEvents.ConsultRequested, new HospitalConsultRequestPayload("CR-2", null, now, now, "Routine"), Co, "x", now, default);
			long c = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalDispense, 3, HospitalWorkEvents.Dispensed, new HospitalDispensedPayload("RX-3", now, now), Co, "fill:1", now, default);
			long d = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalReferral, 4, HospitalWorkEvents.ReferralSent, new HospitalReferralPayload("REF-4", "Internal", null, now, now, "Routine"), Co, "x", now, default);
			long r = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalDispense, 3, HospitalWorkEvents.Returned, new HospitalDispenseReturnedPayload(9, "RX-3", 1m, now), Co, "return:9", now, default);
			long again = await HospitalWorkEvents.RecordAsync(events, EntityRegistry.HospitalEncounter, 1, HospitalWorkEvents.EncounterSigned, new HospitalEncounterSignedPayload(10, now, now), Co, "signed", now, default);
			await tx.CommitAsync();

			Assert.True(a > 0 && b > 0 && c > 0 && d > 0 && r > 0);
			Assert.Equal(a, again);                                  // a redelivered call is one fact
			Assert.Equal(0L, await HospitalWorkEvents.RecordAsync(null, EntityRegistry.HospitalEncounter, 1, HospitalWorkEvents.EncounterSigned, new { }, Co, "x", now, default));
		}
	}
}
