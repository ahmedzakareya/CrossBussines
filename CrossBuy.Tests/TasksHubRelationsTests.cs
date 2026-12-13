using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.3: SUB-TASKS (one level, ordinary tasks linked by ParentTaskId) and FOLLOWERS (told about
	// outcome events only, company-checked, idempotent).
	public class TasksHubRelationsTests
	{
		private const int Co = OrchestrationFixture.CompanyA;

		[Fact]
		public async Task Sub_tasks_are_ordinary_tasks_one_level_deep_defaulting_to_the_parents_assignee()
		{
			using var f = new OrchestrationFixture();
			var owner = f.AddEmployee(Co, "owner");
			var helper = f.AddEmployee(Co, "helper");
			var svc = new TaskRelationsService(f.Db, f.Tasks);
			var (ok, _, parentId) = await f.Tasks.SaveAsync(Co, new CrossBuy.BL.TaskSaveInput { Title = "افتتاح الفرع", AssigneeEmployeeId = owner.ID }, owner.ID);
			Assert.True(ok);

			var a = await svc.AddSubTaskAsync(Co, parentId, new SubTaskInput { Title = " تجهيز الرفوف ", Priority = "High" }, owner.ID);
			var b = await svc.AddSubTaskAsync(Co, parentId, new SubTaskInput { Title = "تدريب الكاشير", AssigneeEmployeeId = helper.ID, DueDate = new DateTime(2026, 12, 20) }, owner.ID);
			Assert.True(a.Ok && b.Ok);
			var subs = await svc.SubTasksAsync(Co, parentId);
			Assert.Equal(new[] { ("تجهيز الرفوف", owner.ID, "High"), ("تدريب الكاشير", helper.ID, "Normal") },
				subs.Select(s => (s.Title, s.Assignee!.Id, s.Priority)));
			Assert.Equal(parentId, (await svc.ParentOfAsync(Co, a.Id))!.Id);
			Assert.Null(await svc.ParentOfAsync(Co, parentId));

			// One level only; a blank title and a foreign assignee land under their own fields.
			var deep = await svc.AddSubTaskAsync(Co, a.Id, new SubTaskInput { Title = "x" }, owner.ID);
			Assert.Equal(new[] { "title" }, deep.Errors.Keys);
			var bad = await svc.AddSubTaskAsync(Co, parentId, new SubTaskInput { Title = " ", AssigneeEmployeeId = 999999 }, owner.ID);
			Assert.Equal(new[] { "assigneeEmployeeId", "title" }, bad.Errors.Keys.OrderBy(k => k, StringComparer.Ordinal));
			// Another company cannot hang a sub-task on this task.
			Assert.False((await svc.AddSubTaskAsync(OrchestrationFixture.CompanyB, parentId, new SubTaskInput { Title = "y" }, owner.ID)).Ok);
			Assert.Equal(2, f.Db.TaskItems.Count(t => t.ParentTaskId == parentId));

			// A closed parent takes no new sub-task.
			Assert.True((await f.Tasks.ChangeStatusAsync(Co, parentId, "InProgress", owner.ID)).ok);
			Assert.True((await f.Tasks.ChangeStatusAsync(Co, parentId, "Done", owner.ID)).ok);
			Assert.Equal(new[] { "title" }, (await svc.AddSubTaskAsync(Co, parentId, new SubTaskInput { Title = "z" }, owner.ID)).Errors.Keys);
		}

		[Fact]
		public async Task A_follower_hears_outcomes_only_and_following_is_idempotent_and_company_checked()
		{
			using var f = new OrchestrationFixture();
			var owner = f.AddEmployee(Co, "owner");
			var doer = f.AddEmployee(Co, "doer");
			var watcher = f.AddEmployee(Co, "watcher");
			var svc = new TaskRelationsService(f.Db, f.Tasks);
			var (_, _, id) = await f.Tasks.SaveAsync(Co, new CrossBuy.BL.TaskSaveInput { Title = "مراجعة العقد", AssigneeEmployeeId = doer.ID }, owner.ID);

			Assert.True(await svc.FollowAsync(Co, id, watcher.ID, watcher.ID));
			Assert.True(await svc.FollowAsync(Co, id, watcher.ID, watcher.ID));   // twice: still one row
			Assert.False(await svc.FollowAsync(OrchestrationFixture.CompanyB, id, watcher.ID, watcher.ID));
			Assert.False(await svc.FollowAsync(Co, id, 999999, owner.ID));
			Assert.Equal(new[] { watcher.ID }, (await svc.FollowersAsync(Co, id)).Select(p => p.Id));
			int Told(string kind) => f.Db.Notifications.AsNoTracking().Count(n => n.RecipientEmployeeID == watcher.ID && n.Type == kind);

			Assert.Equal(0, Told(TaskNotificationKinds.Assigned));                 // not the assignee's working notice
			await f.Tasks.ChangeStatusAsync(Co, id, "InProgress", doer.ID);
			await f.Tasks.ChangeStatusAsync(Co, id, "Done", doer.ID);
			Assert.Equal(1, Told(TaskNotificationKinds.Completed));

			Assert.True(await svc.UnfollowAsync(Co, id, watcher.ID));
			await f.Tasks.ChangeStatusAsync(Co, id, "InProgress", owner.ID);       // reopened: no longer following
			Assert.Equal(0, Told(TaskNotificationKinds.Reopened));
			Assert.Empty(await svc.FollowersAsync(Co, id));
		}
	}
}
