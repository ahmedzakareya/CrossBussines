using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.TasksCalendar;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
    /// SYSTEM-GAPS-MASTER §15 0.1 and 0.2, without a database.
    ///
    /// 0.1: deleting a task used to Remove() the row (HTTP 500 with subtasks or handovers, orphaned checklist
    /// items and dependencies, no record of who did it). Now the row is marked Deleted, a model filter hides it
    /// from every read, and Task.Deleted names the actor.
    /// 0.2: an edit of anything but the assignee or due date left no trace. Now Task.Updated names the changed
    /// fields (never their values) and Task.PriorityChanged records the priority move.
    ///
    /// The database is never reached: the context points at none.invalid and a spy throws on any connection
    /// opening. The link between DeleteAsync/SaveAsync and the pure pieces tested here (TaskDeletion,
    /// TaskEditAudit) is lexical; the query filter and the refusals are behavioural.
    public sealed class TaskDeletionAndEditAuditTests
    {
        private sealed class NoOpenInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
        {
            public int Opens;
            public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult ConnectionOpening(System.Data.Common.DbConnection c,
                Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r)
            { Opens++; throw new InvalidOperationException("the database was reached"); }
            public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult> ConnectionOpeningAsync(System.Data.Common.DbConnection c,
                Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r, CancellationToken ct = default)
            { Opens++; throw new InvalidOperationException("the database was reached"); }
        }

        private static CrossBuy.Models.Context.CrossDbContext NoDb(NoOpenInterceptor? spy = null)
        {
            var b = new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
                .UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true");
            if (spy != null) b.AddInterceptors(spy);
            return new CrossBuy.Models.Context.CrossDbContext(b.Options);
        }

        private sealed class CapturingEvents : IBusinessEventService
        {
            public readonly List<BusinessEventRecord> Records = new();
            public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
            { Records.Add(record); return Task.FromResult((long)Records.Count); }
            public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored) => throw new NotSupportedException();
        }

        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        // ------------------------------------------------------------------ 0.1 the row is hidden, not removed

        [Fact]
        public void Every_read_of_TaskItems_excludes_deleted_tasks()
        {
            using var db = NoDb();
            var sql = db.TaskItems.Where(t => t.ID == 1).ToQueryString();
            Assert.Contains("N'" + TaskDeletion.Status + "'", sql);
            Assert.Contains("<>", sql);
        }

        [Fact]
        public void Deleted_is_not_a_lifecycle_status_so_no_transition_can_reach_or_leave_it()
        {
            Assert.DoesNotContain(TaskDeletion.Status, TaskStatuses.All);
            Assert.False(TaskStatuses.IsKnown(TaskDeletion.Status));
        }

        [Fact]
        public void Marking_changes_the_status_and_keeps_everything_else()
        {
            var t = new TaskItem { ID = 5, CompanyId = 7, Title = "Count shelf 4", Status = TaskStatuses.InProgress,
                AssigneeEmployeeId = 12, CreatedByEmployeeId = 11, Priority = "High", ParentTaskId = 3 };
            TaskDeletion.Mark(t);
            Assert.Equal(TaskDeletion.Status, t.Status);
            Assert.Equal("Count shelf 4", t.Title);
            Assert.Equal(12, t.AssigneeEmployeeId);
            Assert.Equal(11, t.CreatedByEmployeeId);
            Assert.Equal(3, t.ParentTaskId);
        }

        [Theory]
        [InlineData(7, 5, 0)]     // nobody to name for the deletion
        [InlineData(7, 5, -1)]
        [InlineData(0, 5, 11)]    // no company
        [InlineData(7, 0, 11)]    // no task
        public async Task An_unattributable_deletion_is_refused_before_anything_is_read_or_written(int company, int task, int actor)
        {
            var spy = new NoOpenInterceptor();
            using var db = NoDb(spy);
            var svc = new TaskService(db, null!, null!);
            var (ok, error) = await svc.DeleteAsync(company, task, actor);
            Assert.False(ok);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Equal(0, spy.Opens);
            Assert.Empty(db.ChangeTracker.Entries());
        }

        [Fact]
        public async Task The_two_argument_delete_no_longer_deletes_anything()
        {
            var spy = new NoOpenInterceptor();
            using var db = NoDb(spy);
            var svc = new TaskService(db, null!, null!);
            var (ok, _) = await svc.DeleteAsync(7, 5);
            Assert.False(ok);
            Assert.Equal(0, spy.Opens);
            Assert.Empty(db.ChangeTracker.Entries());
        }

        [Fact]
        public async Task An_identified_deletion_goes_on_to_read_the_task()
        {
            // The positive side of the refusal above: with an actor the method proceeds to the database (here,
            // the spy), so the refusals are not simply refusing everything.
            var spy = new NoOpenInterceptor();
            using var db = NoDb(spy);
            var svc = new TaskService(db, null!, null!);
            await Assert.ThrowsAnyAsync<Exception>(() => svc.DeleteAsync(7, 5, 11));
            Assert.Equal(1, spy.Opens);
        }

        [Fact]
        public async Task The_deleted_event_names_the_actor_and_the_parent_it_went_with()
        {
            var events = new CapturingEvents();
            var publisher = new TaskCalendarEventPublisher(events);
            var t = new TaskItem { ID = 9, CompanyId = 7, Title = "Subtask", Status = TaskDeletion.Status, Description = "private note" };

            await publisher.TaskDeletedAsync(t, TaskStatuses.New, deletedWithTaskId: 5, actorId: 11, Guid.NewGuid());

            var r = Assert.Single(events.Records);
            Assert.Equal(TaskEvents.Deleted, r.EventType);
            Assert.Equal(11, r.ActorEmployeeIdOverride);
            Assert.Equal(7, r.CompanyIdOverride);
            var json = JsonSerializer.Serialize(r.Payload, Web);
            Assert.DoesNotContain("private note", json);
            var p = JsonSerializer.Deserialize<TaskEventPayload>(json, Web)!;
            Assert.Equal(5, p.DeletedWithTaskId);
            Assert.Equal(TaskStatuses.New, p.PreviousStatus);

            Assert.True(TimelineEventPresenter.TryPresent(r.EventType, r.PayloadVersion, json, out var shown, out var err), err);
            Assert.Equal("Task deleted", shown!.TitleEn);
            Assert.Contains("parent", shown.DescriptionEn);
        }

        // ------------------------------------------------------------------ 0.1 who may delete

        [Fact]
        public void Delete_is_an_action_of_the_tasks_module()
        {
            Assert.Contains(TasksActions.Delete, TasksActions.All);
        }

        [Theory]
        [InlineData(true, false, true)]    // the creator
        [InlineData(false, true, true)]    // a manager of the assignee
        [InlineData(false, false, false)]  // anyone else, the assignee included
        public void Only_the_creator_or_the_assignees_manager_may_delete_a_task(bool isCreator, bool managesAssignee, bool expected)
        {
            Assert.Equal(expected, TasksAccessService.MayDeleteRecord(isCreator, managesAssignee));
        }

        // ------------------------------------------------------------------ 0.2 edits leave a trace

        private static TaskItem Sample() => new()
        {
            ID = 5, CompanyId = 7, Title = "Count shelf 4", TitleEn = "Count shelf 4", Description = "a", Priority = "Normal",
            Category = "Stock", EstimatedHours = 2m, ProgressPct = 10, EntityType = "Item", EntityId = 3,
            IsBillable = false, IsScheduled = false,
        };

        public static IEnumerable<object[]> OneFieldChanges() => new[]
        {
            new object[] { (Action<TaskItem>)(t => t.Title = "Count shelf 5"), TaskEditAudit.Title },
            new object[] { (Action<TaskItem>)(t => t.TitleEn = "Shelf 5"), TaskEditAudit.Title },
            new object[] { (Action<TaskItem>)(t => t.Description = "b"), TaskEditAudit.Description },
            new object[] { (Action<TaskItem>)(t => t.Category = null), TaskEditAudit.Category },
            new object[] { (Action<TaskItem>)(t => t.EstimatedHours = 3m), TaskEditAudit.Estimate },
            new object[] { (Action<TaskItem>)(t => t.ProgressPct = 50), TaskEditAudit.Progress },
            new object[] { (Action<TaskItem>)(t => t.EntityId = 4), TaskEditAudit.Link },
            new object[] { (Action<TaskItem>)(t => t.IsBillable = true), TaskEditAudit.Billing },
            new object[] { (Action<TaskItem>)(t => t.BillRate = 5m), TaskEditAudit.Billing },
            new object[] { (Action<TaskItem>)(t => t.ExpectedPartyId = 8), TaskEditAudit.Schedule },
        };

        [Theory]
        [MemberData(nameof(OneFieldChanges))]
        public void Each_edited_field_is_named_once(Action<TaskItem> change, string expected)
        {
            var t = Sample();
            var before = TaskEditSnapshot.Of(t);
            change(t);
            Assert.Equal(new[] { expected }, TaskEditAudit.ChangedFields(before, TaskEditSnapshot.Of(t)));
        }

        [Fact]
        public void An_unchanged_save_names_nothing_and_priority_assignee_due_have_events_of_their_own()
        {
            var t = Sample();
            var before = TaskEditSnapshot.Of(t);
            t.Priority = "Urgent"; t.AssigneeEmployeeId = 99; t.DueDate = new DateTime(2026, 12, 31);
            Assert.Empty(TaskEditAudit.ChangedFields(before, TaskEditSnapshot.Of(t)));
            Assert.NotEqual(before.Priority, TaskEditSnapshot.Of(t).Priority);   // what SaveAsync turns into Task.PriorityChanged
        }

        [Fact]
        public async Task The_updated_event_carries_field_names_and_never_values()
        {
            var events = new CapturingEvents();
            var publisher = new TaskCalendarEventPublisher(events);
            var t = Sample(); t.Description = "salary of the new cashier";

            await publisher.TaskUpdatedAsync(t, new[] { TaskEditAudit.Description, TaskEditAudit.Progress }, 11, Guid.NewGuid());

            var r = Assert.Single(events.Records);
            Assert.Equal(TaskEvents.Updated, r.EventType);
            Assert.Equal(11, r.ActorEmployeeIdOverride);
            var json = JsonSerializer.Serialize(r.Payload, Web);
            Assert.DoesNotContain("salary", json);
            var p = JsonSerializer.Deserialize<TaskEventPayload>(json, Web)!;
            Assert.Equal(new[] { TaskEditAudit.Description, TaskEditAudit.Progress }, p.ChangedFields);

            Assert.True(TimelineEventPresenter.TryPresent(r.EventType, r.PayloadVersion, json, out var shown, out var err), err);
            Assert.Equal("Fields changed: description, progress", shown!.DescriptionEn);
            Assert.Contains("الوصف", shown.DescriptionAr);
        }

        [Fact]
        public async Task Two_identical_edits_are_two_events_not_one()
        {
            var events = new CapturingEvents();
            var publisher = new TaskCalendarEventPublisher(events);
            var t = Sample();
            await publisher.TaskUpdatedAsync(t, new[] { TaskEditAudit.Title }, 11, Guid.NewGuid());
            await publisher.TaskUpdatedAsync(t, new[] { TaskEditAudit.Title }, 11, Guid.NewGuid());
            Assert.NotEqual(events.Records[0].DedupKey, events.Records[1].DedupKey);
        }

        [Fact]
        public async Task The_priority_event_records_both_values()
        {
            var events = new CapturingEvents();
            var publisher = new TaskCalendarEventPublisher(events);
            var t = Sample(); t.Priority = "Urgent";

            await publisher.TaskPriorityChangedAsync(t, "Normal", 11, Guid.NewGuid());

            var r = Assert.Single(events.Records);
            Assert.Equal(TaskEvents.PriorityChanged, r.EventType);
            var json = JsonSerializer.Serialize(r.Payload, Web);
            var p = JsonSerializer.Deserialize<TaskEventPayload>(json, Web)!;
            Assert.Equal("Normal", p.PreviousPriority);
            Assert.Equal("Urgent", p.Priority);

            Assert.True(TimelineEventPresenter.TryPresent(r.EventType, r.PayloadVersion, json, out var shown, out var err), err);
            Assert.Equal("Priority: Normal → Urgent", shown!.DescriptionEn);
            Assert.Contains("عاجلة", shown.DescriptionAr);
        }
    }
}
