using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.Portal;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.15 (owner 2026-12-13 «موافق», item 2): request forms. A type a manager opened is asked for by an
	// employee (internal) or a customer (portal); the request raises ONE task through orchestration into the type's team
	// queue, linked (TaskRequest, id). A closed type, an empty subject or a missing required field saves NOTHING.
	public class TasksHubRequestTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private sealed record Env(OrchestrationFixture F, TaskRequestService Svc, TaskTeam Team) : IDisposable
		{
			public void Dispose() => F.Dispose();
		}

		private static async Task<Env> SetupAsync(bool internalOpen = true, bool portalOpen = false)
		{
			var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new TaskRequestRule() });
			var team = new TaskTeam { CompanyId = Co, NameAr = "الدعم الفني", AutoAssignMode = TaskTeamAssignModes.None, IsActive = true, CreatedAt = DateTime.UtcNow };
			f.Db.TaskTeams.Add(team); await f.Db.SaveChangesAsync();
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Requests.ItSupport", NameAr = "دعم فني", NameEn = "IT support", Module = "Requests",
				DefaultTeamId = team.ID, IsRequestable = internalOpen, IsPortalRequestable = portalOpen, RequestHintAr = "اذكر رقم الجهاز", IsActive = true, CreatedAt = DateTime.UtcNow });
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Requests.Closed", NameAr = "مغلق", Module = "Requests", IsActive = true, CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();
			var crm = new CrmCustomFieldService(f.Db);
			return new Env(f, new TaskRequestService(f.Db, f.Orchestration, new TaskFieldService(f.Db, crm), crm), team);
		}

		[Fact]
		public async Task An_internal_request_raises_one_task_in_the_types_team_queue_with_the_requester_as_creator()
		{
			using var e = await SetupAsync();
			var me = e.F.AddEmployee(Co, "asker");
			Assert.Equal(new[] { "Requests.ItSupport" }, (await e.Svc.TypesAsync(Co, portal: false)).Select(t => t.Code));

			var r = await e.Svc.SubmitInternalAsync(Co, me.ID, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "الطابعة لا تعمل", Details = "الدور الثاني" });
			Assert.True(r.Ok, string.Join(",", r.Errors.Keys));

			var t = e.F.TasksFor(Co).Single();
			Assert.Equal((EntityRegistry.TaskRequest, (int?)r.RequestId, "Requests.ItSupport", (int?)e.Team.ID, 0, me.ID),
				(t.EntityType!, t.EntityId, t.TaskTypeCode, t.AssigneeTeamId, t.AssigneeEmployeeId, t.CreatedByEmployeeId));
			Assert.Equal("الطابعة لا تعمل", t.Title);
			Assert.Contains("الدور الثاني", t.Description);
			Assert.NotNull(t.DueDate);   // the platform's deadline policy, not «no date»

			var row = e.F.Db.TaskRequests.AsNoTracking().Single();
			Assert.Equal((TaskRequestChannels.Internal, (int?)me.ID, (int?)t.ID), (row.Channel, row.RequesterEmployeeId, row.TaskId));
			var mine = await e.Svc.MineAsync(Co, me.ID, null, null, 1, 10);
			Assert.Equal((1, TaskStatuses.New), (mine.Total, mine.Rows.Single().Status));
		}

		[Fact]
		public async Task A_closed_type_an_empty_subject_or_a_missing_required_field_saves_nothing()
		{
			using var e = await SetupAsync();
			var me = e.F.AddEmployee(Co, "asker2");
			var field = new CrmCustomField { CompanyID = Co, EntityType = TaskFieldService.Entity, Label = "رقم الجهاز", FieldKey = "device", FieldType = "Text", Required = true, IsActive = true, Scope = "Requests.ItSupport" };
			e.F.Db.CrmCustomFields.Add(field); await e.F.Db.SaveChangesAsync();

			var closed = await e.Svc.SubmitInternalAsync(Co, me.ID, new TaskRequestInput { TypeCode = "Requests.Closed", Subject = "x" });
			Assert.Equal(new[] { "type" }, closed.Errors.Keys);
			var empty = await e.Svc.SubmitInternalAsync(Co, me.ID, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "  " });
			Assert.Equal(new[] { "subject", "f" + field.ID }.OrderBy(k => k), empty.Errors.Keys.OrderBy(k => k));
			Assert.Empty(e.F.TasksFor(Co));
			Assert.Empty(e.F.Db.TaskRequests.AsNoTracking());

			// The same field, filled: the value lands on the task the request raised.
			var ok = await e.Svc.SubmitInternalAsync(Co, me.ID, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "x", Fields = new() { [field.ID] = "PC-17" } });
			Assert.True(ok.Ok);
			Assert.Equal("PC-17", e.F.Db.CrmCustomFieldValues.AsNoTracking().Single(v => v.EntityType == TaskFieldService.Entity && v.EntityId == ok.TaskId && v.FieldId == field.ID).Value);
		}

		[Fact]
		public async Task A_portal_request_needs_a_type_opened_to_customers_and_only_its_customer_reads_it()
		{
			using var e = await SetupAsync(internalOpen: true, portalOpen: false);
			e.F.Db.Customers.Add(new Customer { ID = 9101, CompanyID = Co, Name = "شركة الأفق" });
			e.F.Db.Customers.Add(new Customer { ID = 9102, CompanyID = Co, Name = "Other" });
			await e.F.Db.SaveChangesAsync();
			var horizon = new PortalContext(Co, 9101, 501, Array.Empty<string>(), null, "أحمد");

			Assert.Empty(await e.Svc.TypesAsync(Co, portal: true));
			Assert.Equal(new[] { "type" }, (await e.Svc.SubmitPortalAsync(horizon, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "x" })).Errors.Keys);

			Assert.True((await e.Svc.SaveSettingAsync(Co, "Requests.ItSupport", true, true, "اذكر رقم الجهاز", null)).Ok);
			var r = await e.Svc.SubmitPortalAsync(horizon, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "صيانة المكيف", Details = "مكتب 3" });
			Assert.True(r.Ok, string.Join(",", r.Errors.Keys));

			var t = e.F.TasksFor(Co).Single();
			Assert.Equal((0, (int?)e.Team.ID), (t.CreatedByEmployeeId, t.AssigneeTeamId));   // nobody in the company pressed it
			Assert.Contains("شركة الأفق", t.Description);
			var row = e.F.Db.TaskRequests.AsNoTracking().Single();
			Assert.Equal((TaskRequestChannels.Portal, (int?)9101, (int?)501, (int?)null), (row.Channel, row.CustomerId, row.PortalUserId, row.RequesterEmployeeId));

			Assert.Equal(1, (await e.Svc.MineAsync(Co, null, 9101, null, 1, 10)).Total);
			Assert.Equal(0, (await e.Svc.MineAsync(Co, null, 9102, null, 1, 10)).Total);   // another customer reads nothing
			Assert.Equal(0, (await e.Svc.MineAsync(Co + 1, null, 9101, null, 1, 10)).Total); // another company reads nothing
			Assert.Equal(0, (await e.Svc.MineAsync(Co, 5, 9101, null, 1, 10)).Total);       // never both owners at once
		}

		[Fact]
		public async Task Settings_refuse_portal_without_internal_and_a_switched_off_type()
		{
			using var e = await SetupAsync(internalOpen: false);
			Assert.Equal(new[] { "isRequestable" }, (await e.Svc.SaveSettingAsync(Co, "Requests.ItSupport", false, true, null, null)).Errors.Keys);
			Assert.Equal(new[] { "hintAr" }, (await e.Svc.SaveSettingAsync(Co, "Requests.ItSupport", true, false, new string('x', 401), null)).Errors.Keys);
			Assert.Equal(new[] { "form" }, (await e.Svc.SaveSettingAsync(Co, "Nope", true, false, null, null)).Errors.Keys);
			var off = e.F.Db.TaskTypes.Single(t => t.Code == "Requests.Closed"); off.IsActive = false; await e.F.Db.SaveChangesAsync();
			Assert.Equal(new[] { "isRequestable" }, (await e.Svc.SaveSettingAsync(Co, "Requests.Closed", true, false, null, null)).Errors.Keys);
			Assert.False(e.F.Db.TaskTypes.AsNoTracking().Single(t => t.Code == "Requests.ItSupport").IsPortalRequestable);

			Assert.True((await e.Svc.SaveSettingAsync(Co, "Requests.ItSupport", true, false, " اذكر المكان ", null)).Ok);
			var saved = e.F.Db.TaskTypes.AsNoTracking().Single(t => t.Code == "Requests.ItSupport");
			Assert.Equal((true, false, "اذكر المكان"), (saved.IsRequestable, saved.IsPortalRequestable, saved.RequestHintAr));
			var (rows, total) = await e.Svc.SettingsAsync(Co, null, 1, 20);
			Assert.Equal((2, "Requests.ItSupport"), (total, rows.First().Code));   // open types first
		}

		[Fact]
		public async Task The_daily_limit_stops_a_flood_and_another_companys_employee_is_refused()
		{
			using var e = await SetupAsync();
			var me = e.F.AddEmployee(Co, "flood");
			for (int i = 0; i < TaskRequestService.MaxPerDayEmployee; i++)
				e.F.Db.TaskRequests.Add(new TaskRequest { CompanyId = Co, TaskTypeCode = "Requests.ItSupport", Channel = TaskRequestChannels.Internal, Subject = "s" + i, RequesterEmployeeId = me.ID, CreatedAt = DateTime.UtcNow });
			await e.F.Db.SaveChangesAsync();
			Assert.Equal(new[] { "form" }, (await e.Svc.SubmitInternalAsync(Co, me.ID, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "x" })).Errors.Keys);

			var stranger = e.F.AddEmployee(OrchestrationFixture.CompanyB, "stranger");
			Assert.Equal(new[] { "form" }, (await e.Svc.SubmitInternalAsync(Co, stranger.ID, new TaskRequestInput { TypeCode = "Requests.ItSupport", Subject = "x" })).Errors.Keys);
			Assert.Empty(e.F.TasksFor(Co));
		}

		[Fact]
		public void A_request_and_a_recurrence_are_the_Tasks_modules_own_entities_and_the_rule_ignores_other_facts()
		{
			Assert.True(EntityRegistry.IsTasksOwnEntity(EntityRegistry.TaskRequest));
			Assert.True(EntityRegistry.IsTasksOwnEntity(EntityRegistry.TaskRecurrence));
			Assert.False(EntityRegistry.IsTasksOwnEntity(EntityRegistry.SalesInvoice));
			Assert.False(EntityRegistry.IsTasksOwnEntity(null));
			var rule = new TaskRequestRule();
			var other = StateReconcileKit.Envelope(Co, EntityRegistry.TaskRequest, 1, TaskRecurrenceFacts.Due, null, DateTime.UtcNow, new { subject = "x", taskTypeCode = "T" });
			Assert.Equal(TaskProjectionAction.Ignore, rule.Decide(other).Action);
			var noType = StateReconcileKit.Envelope(Co, EntityRegistry.TaskRequest, 1, TaskRequestFacts.Submitted, null, DateTime.UtcNow, new { subject = "x" });
			Assert.Equal(TaskProjectionAction.Ignore, rule.Decide(noType).Action);
		}
	}
}
