using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: an HR renewal task (opened by the HrExpiryFollowUp scan) closes when the document is renewed,
	// credited to whoever renewed it; a correction or a deletion closes it as not-work.
	public class TasksHubHrRenewalTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Old = new(2026, 12, 31);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[] { new HrRenewalCloseRule() });

		private static TaskItem OpenRenewal(OrchestrationFixture f, string kind, int refId, int employeeId)
		{
			var t = new TaskItem
			{
				CompanyId = Co, Title = "تجديد جواز السفر — x", TitleEn = "Renew Passport — x", AssigneeEmployeeId = 0, CreatedByEmployeeId = 0,
				Priority = "Normal", DueDate = Old, Status = "New", EntityType = EntityRegistry.Employee, EntityId = employeeId,
				CreatedAt = At.AddDays(-20), TaskTypeCode = HrExpiryFollowUp.TypeFor(kind), Origin = TaskOrigins.Rule,
			};
			f.Db.TaskItems.Add(t); f.Db.SaveChanges();
			f.Db.TaskAutoLogs.Add(new TaskAutoLog { CompanyId = Co, RuleKey = HrExpiryFollowUp.Key(kind, refId, Old), TaskId = t.ID, CreatedAt = At });
			f.Db.SaveChanges();
			return t;
		}

		private static BusinessEventEnvelope Event(int employeeId, HrExpiryChangedPayload p, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = HrRenewalEvents.ExpiryChanged,
			Entity = new BusinessEventEntity { Code = EntityRegistry.Employee, Id = employeeId },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Confidential, OccurredAt = At,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(p, Web)),
		};

		private TaskItem Reload(OrchestrationFixture f, int id) => f.TasksFor(Co).Single(t => t.ID == id);

		[Fact]
		public async Task A_renewal_closes_the_old_dates_task_and_credits_the_person_who_renewed()
		{
			using var f = Fixture();
			var emp = f.AddEmployee(Co, "driver"); var hr = f.AddEmployee(Co, "hr-officer");
			var t = OpenRenewal(f, "Document", 8, emp.ID);

			await f.Orchestration.ProjectAsync(Event(emp.ID, new() { Kind = "Document", RefId = 8, PreviousExpiry = Old, NewExpiry = Old }, hr.ID));   // same date
			Assert.NotEqual(TaskStatuses.Done, Reload(f, t.ID).Status);

			await f.Orchestration.ProjectAsync(Event(emp.ID, new() { Kind = "Document", RefId = 8, Label = "Passport", PreviousExpiry = Old, NewExpiry = Old.AddYears(5) }, hr.ID));
			var done = Reload(f, t.ID);
			Assert.Equal(TaskStatuses.Done, done.Status);
			Assert.Equal(hr.ID, done.AssigneeEmployeeId);
			Assert.NotEqual(false, done.CountsForProductivity);   // null = counts (legacy default)
		}

		[Fact]
		public async Task A_deleted_or_shortened_instrument_closes_its_task_as_not_work_and_other_instruments_are_untouched()
		{
			using var f = Fixture();
			var emp = f.AddEmployee(Co, "clerk"); var hr = f.AddEmployee(Co, "hr");
			var contract = OpenRenewal(f, "Contract", 5, emp.ID);
			var other = OpenRenewal(f, "Document", 5, emp.ID);    // same id, other kind: must stay open

			await f.Orchestration.ProjectAsync(Event(emp.ID, new() { Kind = "Contract", RefId = 5, PreviousExpiry = Old, Removed = true }, hr.ID));
			var c = Reload(f, contract.ID);
			Assert.Equal(TaskStatuses.Done, c.Status);
			Assert.False(c.CountsForProductivity);
			Assert.Equal(0, c.AssigneeEmployeeId);
			Assert.NotEqual(TaskStatuses.Done, Reload(f, other.ID).Status);

			await f.Orchestration.ProjectAsync(Event(emp.ID, new() { Kind = "Document", RefId = 5, PreviousExpiry = Old, NewExpiry = Old.AddDays(-10) }, hr.ID));
			Assert.False(Reload(f, other.ID).CountsForProductivity);
		}

		[Fact]
		public async Task Saving_a_document_records_the_change_inside_a_transaction_only_when_the_expiry_moves()
		{
			using var f = Fixture();
			var emp = f.AddEmployee(Co, "doc-owner");
			var doc = new EmployeeDocument { CompanyID = Co, EmployeeID = emp.ID, DocType = "Passport", DocNumber = "P1", ExpiryDate = Old, CreatedAt = At };
			f.Db.EmployeeDocuments.Add(doc); f.Db.SaveChanges();
			f.Db.ChangeTracker.Clear();
			var events = new Recording(f.Db);
			var svc = new HrDocumentService(f.Db, null!, events: events);

			await svc.SaveDocumentAsync(new EmployeeDocument { ID = doc.ID, CompanyID = Co, EmployeeID = emp.ID, DocType = "Passport", DocNumber = "P1", ExpiryDate = Old, Notes = "typo" }, null, null);
			Assert.Empty(events.Records);   // nothing moved

			await svc.SaveDocumentAsync(new EmployeeDocument { ID = doc.ID, CompanyID = Co, EmployeeID = emp.ID, DocType = "Passport", DocNumber = "P2", ExpiryDate = Old.AddYears(5) }, null, null);
			var r = Assert.Single(events.Records);
			Assert.Equal(HrRenewalEvents.ExpiryChanged, r.EventType);
			Assert.Equal(emp.ID, r.EntityId);
			Assert.True(Assert.Single(events.Inside));
			var p = Assert.IsType<HrExpiryChangedPayload>(r.Payload);
			Assert.Equal(("Document", doc.ID, Old, Old.AddYears(5)), (p.Kind, p.RefId, p.PreviousExpiry!.Value, p.NewExpiry!.Value));

			await svc.DeleteDocumentAsync(Co, doc.ID);
			Assert.True(((HrExpiryChangedPayload)events.Records[1].Payload!).Removed);
		}

		private sealed class Recording : IBusinessEventService
		{
			private readonly Models.Context.CrossDbContext _db;
			public readonly List<BusinessEventRecord> Records = new();
			public readonly List<bool> Inside = new();
			public Recording(Models.Context.CrossDbContext db) => _db = db;
			public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken ct = default)
			{
				Inside.Add(_db.Database.CurrentTransaction != null);
				BusinessEventTypes.Validate(record.EventType, record.EntityCode);
				Records.Add(record);
				return Task.FromResult((long)Records.Count);
			}
			public BusinessEventEnvelope BuildEnvelope(Models.Context.Platform.BusinessEvent stored) => throw new NotSupportedException();
		}
	}
}
