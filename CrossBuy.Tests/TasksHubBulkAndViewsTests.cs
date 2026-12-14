using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.13 (owner 2026-12-13 «موافق», item 4 of the market-gap order): bulk actions and saved views on
	// the task list.
	//   · bulk: every task is authorised on its own row with the right the change needs; a refused task is listed
	//     and left untouched while the others change; status goes through the one status path; assignee and due
	//     date record the same events as the edit form, under one correlation id for the run;
	//   · saved views: personal (pinned to company + employee), validated against the list's own vocabulary,
	//     one default per list, soft removal.
	public class TasksHubBulkAndViewsTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		private static TaskBulkService Bulk(OrchestrationFixture f)
		{
			var accessor = new StubContextAccessor(new BusinessContext { CompanyId = Co, EmployeeId = 10, UserId = "u10", Source = BusinessContextSource.System });
			var publisher = new TaskCalendarEventPublisher(new BusinessEventService(f.Db, new EntityRegistry(f.Db), accessor, NullLogger<BusinessEventService>.Instance));
			var notify = new TaskNotificationService(f.Db, new UatRecordingNotificationService(f.Db));
			return new TaskBulkService(f.Db, f.Tasks, publisher, notify);
		}

		private static TaskItem Add(OrchestrationFixture f, int assignee, string status = "New", string priority = "Normal", int company = Co)
		{
			var t = new TaskItem { CompanyId = company, Title = "مهمة " + Guid.NewGuid().ToString("N")[..4], AssigneeEmployeeId = assignee, CreatedByEmployeeId = 0,
				Status = status, Priority = priority, CreatedAt = DateTime.UtcNow, CompletedAt = status == "Done" ? DateTime.UtcNow : null };
			f.Db.TaskItems.Add(t); f.Db.SaveChanges();
			return t;
		}

		private static TaskItem Read(OrchestrationFixture f, int id) => f.Db.TaskItems.AsNoTracking().Single(t => t.ID == id);
		private static Func<int, string, Task<bool>> Allow(params int[] refused) => (id, _) => Task.FromResult(!refused.Contains(id));

		[Fact]
		public async Task The_required_right_follows_the_change_like_the_row_menu()
		{
			Assert.Equal(TasksActions.Reassign, TaskBulkService.RequiredAction(TaskBulkOps.Assignee, "5", "New"));
			Assert.Equal(TasksActions.Complete, TaskBulkService.RequiredAction(TaskBulkOps.Status, "Done", "InProgress"));
			Assert.Equal(TasksActions.Reopen, TaskBulkService.RequiredAction(TaskBulkOps.Status, "InProgress", "Done"));
			Assert.Equal(TasksActions.Edit, TaskBulkService.RequiredAction(TaskBulkOps.Status, "InProgress", "New"));
			Assert.Equal(TasksActions.Edit, TaskBulkService.RequiredAction(TaskBulkOps.Priority, "High", "Done"));
			Assert.Equal(TasksActions.Edit, TaskBulkService.RequiredAction(TaskBulkOps.Due, "", "New"));

			// The check the controller supplies is asked with exactly that right, per task.
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a");
			var t1 = Add(f, a.ID, "Done"); var t2 = Add(f, a.ID, "New");
			var asked = new List<(int, string)>();
			await Bulk(f).ApplyAsync(Co, new TaskBulkInput { Ids = new() { t1.ID, t2.ID }, Op = "status", Value = "InProgress" }, 1,
				(id, act) => { asked.Add((id, act)); return Task.FromResult(true); });
			Assert.Equal(new[] { (t1.ID, TasksActions.Reopen), (t2.ID, TasksActions.Edit) }, asked);
		}

		[Fact]
		public async Task A_refused_task_is_listed_and_untouched_while_the_others_change()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a");
			var t1 = Add(f, a.ID); var t2 = Add(f, a.ID); var t3 = Add(f, a.ID, priority: "High");
			var other = Add(f, a.ID, company: OrchestrationFixture.CompanyB);

			var r = await Bulk(f).ApplyAsync(Co, new TaskBulkInput { Ids = new() { t1.ID, t2.ID, t3.ID, other.ID }, Op = "priority", Value = "High" }, 1, Allow(t2.ID));

			Assert.True(r.Ok);
			Assert.Equal((1, 1, 2), (r.Changed, r.Unchanged, r.Refused));
			Assert.Equal("High", Read(f, t1.ID).Priority);
			Assert.Equal("Normal", Read(f, t2.ID).Priority);                      // refused: untouched
			Assert.Equal("Normal", f.Db.TaskItems.AsNoTracking().Single(t => t.ID == other.ID).Priority);   // another company: not found
			Assert.Equal(new[] { t2.ID, other.ID }, r.Items.Where(i => !i.Ok).Select(i => i.TaskId));
			Assert.All(r.Items.Where(i => !i.Ok), i => Assert.False(string.IsNullOrEmpty(i.ErrorAr)));
		}

		[Fact]
		public async Task Status_goes_through_the_one_status_path_and_a_bad_transition_is_reported_per_task()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a");
			var fresh = Add(f, a.ID); var done = Add(f, a.ID, "Done");

			var r = await Bulk(f).ApplyAsync(Co, new TaskBulkInput { Ids = new() { fresh.ID, done.ID }, Op = "status", Value = "New" }, 1, Allow());
			Assert.Equal((0, 1, 1), (r.Changed, r.Unchanged, r.Refused));        // Done → New is not a transition
			Assert.Contains("مكتملة", r.Items.Single(i => !i.Ok).ErrorAr);

			r = await Bulk(f).ApplyAsync(Co, new TaskBulkInput { Ids = new() { fresh.ID }, Op = "status", Value = "Done" }, 1, Allow());
			var t = Read(f, fresh.ID);
			Assert.Equal(("Done", 100), (t.Status, t.ProgressPct));
			Assert.NotNull(t.CompletedAt);
			Assert.Contains(f.Db.BusinessEvents.AsNoTracking().Where(e => e.EntityId == fresh.ID).Select(e => e.EventType).ToList(), e => e == TaskEvents.Completed);
		}

		[Fact]
		public async Task Assignee_and_due_record_the_edit_forms_events_under_one_correlation()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a"); var b = f.AddEmployee(Co, "b");
			var t1 = Add(f, a.ID); var t2 = Add(f, a.ID);
			var svc = Bulk(f);

			var r = await svc.ApplyAsync(Co, new TaskBulkInput { Ids = new() { t1.ID, t2.ID }, Op = "assignee", Value = b.ID.ToString() }, 1, Allow());
			Assert.Equal(2, r.Changed);
			Assert.All(new[] { t1.ID, t2.ID }, id => Assert.Equal(b.ID, Read(f, id).AssigneeEmployeeId));
			var moved = f.Db.BusinessEvents.AsNoTracking().Where(e => e.EventType == TaskEvents.Reassigned).ToList();
			Assert.Equal(2, moved.Count);
			Assert.Single(moved.Select(e => e.CorrelationId).Distinct());
			Assert.Equal(r.CorrelationId, moved[0].CorrelationId);

			var day = DateTime.Today.AddDays(5);
			r = await svc.ApplyAsync(Co, new TaskBulkInput { Ids = new() { t1.ID }, Op = "due", Value = day.ToString("yyyy-MM-dd") }, 1, Allow());
			Assert.Equal(1, r.Changed);
			Assert.Equal(day, Read(f, t1.ID).DueDate);
			Assert.Single(f.Db.BusinessEvents.AsNoTracking().Where(e => e.EventType == TaskEvents.DueDateChanged && e.EntityId == t1.ID));

			// Empty clears the date.
			r = await svc.ApplyAsync(Co, new TaskBulkInput { Ids = new() { t1.ID }, Op = "due", Value = "" }, 1, Allow());
			Assert.Null(Read(f, t1.ID).DueDate);
		}

		[Fact]
		public async Task A_bad_request_changes_nothing_and_names_its_field()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a");
			var outsider = f.AddEmployee(OrchestrationFixture.CompanyB, "x");
			var t = Add(f, a.ID);
			var svc = Bulk(f);
			async Task<string[]> Keys(TaskBulkInput i) => (await svc.ApplyAsync(Co, i, 1, Allow())).Errors.Keys.ToArray();

			Assert.Equal(new[] { "ids" }, await Keys(new TaskBulkInput { Ids = new(), Op = "priority", Value = "High" }));
			Assert.Equal(new[] { "ids" }, await Keys(new TaskBulkInput { Ids = Enumerable.Range(1, TaskBulkService.MaxTasks + 1).ToList(), Op = "priority", Value = "High" }));
			Assert.Equal(new[] { "op" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "delete" }));
			Assert.Equal(new[] { "value" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "priority", Value = "Huge" }));
			Assert.Equal(new[] { "value" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "status", Value = "Cancelled" }));
			Assert.Equal(new[] { "value" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "assignee", Value = outsider.ID.ToString() }));
			Assert.Equal(new[] { "value" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "due", Value = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd") }));
			Assert.Equal(new[] { "value" }, await Keys(new TaskBulkInput { Ids = new() { t.ID }, Op = "due", Value = "13/12/2026" }));
			var row = Read(f, t.ID);
			Assert.Equal(("Normal", a.ID, (DateTime?)null), (row.Priority, row.AssigneeEmployeeId, row.DueDate));
		}

		// ---- saved views ------------------------------------------------------------------------------------

		[Fact]
		public async Task A_saved_view_is_personal_validated_and_updated_by_name()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "me"); var peer = f.AddEmployee(Co, "peer");
			var svc = new TaskSavedViewService(f.Db);

			Assert.Equal(new[] { "name" }, (await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = " ", View = "urgent" })).Errors.Keys);
			Assert.Equal(new[] { "form" }, (await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "فارغ" })).Errors.Keys);           // nothing to save
			Assert.Equal(new[] { "form" }, (await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "x", Status = "Lost" })).Errors.Keys);
			Assert.Equal(new[] { "form" }, (await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "x", Sort = "salary" })).Errors.Keys);

			Assert.True((await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "عاجلتي", Scope = "mine", View = "urgent", Sort = "due_desc" })).Ok);
			Assert.True((await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "عاجلتي", Scope = "mine", Priority = "High" })).Ok);   // same name = update
			var mine = await svc.ListAsync(Co, me.ID, "mine");
			var v = Assert.Single(mine);
			Assert.Equal(((string?)null, "High", (string?)null), (v.View, v.Priority, v.Sort));
			Assert.StartsWith("/Tasks/Index?priority=High&sv=", v.Href());

			// Nobody else lists, changes or removes it; the other list does not show it.
			Assert.Empty(await svc.ListAsync(Co, peer.ID, "mine"));
			Assert.Empty(await svc.ListAsync(Co, me.ID, "all"));
			Assert.Empty(await svc.ListAsync(OrchestrationFixture.CompanyB, me.ID, "mine"));
			Assert.False((await svc.DeleteAsync(Co, peer.ID, v.Id)).Ok);
			Assert.False((await svc.SetDefaultAsync(Co, peer.ID, v.Id, true)).Ok);

			Assert.True((await svc.DeleteAsync(Co, me.ID, v.Id)).Ok);
			Assert.Empty(await svc.ListAsync(Co, me.ID, "mine"));
			Assert.NotNull(f.Db.TaskSavedViews.AsNoTracking().Single(x => x.ID == v.Id).DeletedAt);        // soft removal
		}

		[Fact]
		public async Task One_default_per_list_and_it_is_what_a_bare_list_opens()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "me");
			var svc = new TaskSavedViewService(f.Db);
			Assert.True((await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "أ", View = "overdue", IsDefault = true })).Ok);
			Assert.True((await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "ب", View = "done", IsDefault = true })).Ok);
			Assert.True((await svc.SaveAsync(Co, me.ID, new TaskSavedViewInput { Name = "ج", Scope = "all", View = "urgent", IsDefault = true })).Ok);

			Assert.Equal("ب", (await svc.DefaultAsync(Co, me.ID, "mine"))!.Name);
			Assert.Equal("ج", (await svc.DefaultAsync(Co, me.ID, "all"))!.Name);
			Assert.Single((await svc.ListAsync(Co, me.ID, "mine")).Where(x => x.IsDefault));

			var a = (await svc.ListAsync(Co, me.ID, "mine")).Single(x => x.Name == "أ");
			Assert.True((await svc.SetDefaultAsync(Co, me.ID, a.Id, true)).Ok);
			Assert.Equal("أ", (await svc.DefaultAsync(Co, me.ID, "mine"))!.Name);
			Assert.True((await svc.SetDefaultAsync(Co, me.ID, a.Id, false)).Ok);
			Assert.Null(await svc.DefaultAsync(Co, me.ID, "mine"));
			Assert.StartsWith("/Tasks/All?view=urgent&sv=", (await svc.DefaultAsync(Co, me.ID, "all"))!.Href());
		}
	}
}
