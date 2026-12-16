using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// DELETING A TASK KEEPS THE TASK (SYSTEM-GAPS-MASTER §15 0.1).
	//
	// TaskService.DeleteAsync used to call _db.TaskItems.Remove(t). Three things followed from that:
	//   * a task with subtasks or handovers threw DbUpdateException (FK_TaskItems_Parent and
	//     FK_TaskHandovers_Task do not cascade), so the user got an HTTP 500;
	//   * checklist items and dependencies, which carry no foreign key, were left pointing at nothing;
	//   * nothing recorded who deleted what, so the who-did-what history had a hole exactly where it
	//     matters most.
	//
	// NOW: the row stays and its Status becomes "Deleted". A model-level query filter hides it from
	// every read in the product (there are 64 "not Done = still open" predicates; a status they did not
	// know would have turned each of them into a bug, and hiding the row answers all 64 at once). WHO
	// and WHEN are recorded in the Task.Deleted business event, which is where this repository already
	// keeps the history of a task (the hold decision is recorded the same way: no new columns, no SQL).
	//
	// "Deleted" is NOT a lifecycle status. It is absent from TaskStatuses.All and from the transition
	// matrix, so ChangeStatusAsync can never set it and nothing can move a task out of it.
	// =============================================================================================
	public static class TaskDeletion
	{
		public const string Status = "Deleted";

		// Subtasks of subtasks are followed this deep. The hierarchy is shallow in practice; the cap only
		// guarantees the walk ends even if a cycle ever slipped past CK_TaskItems_ParentNotSelf.
		public const int MaxDepth = 32;

		/// The refusals decided before anything is read. An unidentified actor is refused here because a
		/// deletion nobody can be named for is exactly the gap this change closes.
		public static string? Refusal(int companyId, int taskId, int actorEmployeeId)
		{
			if (companyId <= 0 || taskId <= 0) return "Task not found";
			if (actorEmployeeId <= 0) return "The person deleting the task could not be identified";
			return null;
		}

		/// Hides deleted tasks from every query on TaskItems. The value is a constant, so EF inlines it:
		/// nothing request-scoped is captured in the cached model.
		public static void ApplyQueryFilter(ModelBuilder builder) =>
			builder.Entity<TaskItem>().HasQueryFilter(t => t.Status != Status);

		/// Marks the row. Every other column is left as it was: the row is the record of what the task was.
		public static void Mark(TaskItem t) => t.Status = Status;
	}

	// =============================================================================================
	// WHICH FIELDS AN EDIT CHANGED (§15 0.2).
	//
	// SaveAsync already records Task.Reassigned and Task.DueDateChanged. A change of title, description,
	// priority, category, estimate, progress, link, billing or schedule left no trace. The NAMES of the
	// changed fields go into Task.Updated; the values never do: a payload is read by everyone who can see
	// the timeline, and a description is free text (the publisher's "title only, never Description" rule).
	// Priority has its own event, Task.PriorityChanged, because it is a value people act on.
	// =============================================================================================
	public sealed record TaskEditSnapshot(
		string Title, string? TitleEn, string? Description, string Priority, string? Category,
		decimal? EstimatedHours, int ProgressPct, string? EntityType, int? EntityId,
		bool IsBillable, decimal? BillRate, int? CustomerId,
		bool IsScheduled, string? ExpectedEntityType, int? ExpectedPartyId, DateTime? ExpectedFrom, DateTime? ExpectedTo)
	{
		public static TaskEditSnapshot Of(TaskItem t) => new(
			t.Title, t.TitleEn, t.Description, t.Priority, t.Category,
			t.EstimatedHours, t.ProgressPct, t.EntityType, t.EntityId,
			t.IsBillable, t.BillRate, t.CustomerId,
			t.IsScheduled, t.ExpectedEntityType, t.ExpectedPartyId, t.ExpectedFrom, t.ExpectedTo);
	}

	public static class TaskEditAudit
	{
		public const string Title = "title";
		public const string Description = "description";
		public const string Category = "category";
		public const string Estimate = "estimate";
		public const string Progress = "progress";
		public const string Link = "link";
		public const string Billing = "billing";
		public const string Schedule = "schedule";

		/// The changed field NAMES, in a fixed order. Assignee, due date and priority are not listed:
		/// each has an event of its own.
		public static IReadOnlyList<string> ChangedFields(TaskEditSnapshot before, TaskEditSnapshot after)
		{
			var changed = new List<string>();
			if (before.Title != after.Title || before.TitleEn != after.TitleEn) changed.Add(Title);
			if (before.Description != after.Description) changed.Add(Description);
			if (before.Category != after.Category) changed.Add(Category);
			if (before.EstimatedHours != after.EstimatedHours) changed.Add(Estimate);
			if (before.ProgressPct != after.ProgressPct) changed.Add(Progress);
			if (before.EntityType != after.EntityType || before.EntityId != after.EntityId) changed.Add(Link);
			if (before.IsBillable != after.IsBillable || before.BillRate != after.BillRate || before.CustomerId != after.CustomerId)
				changed.Add(Billing);
			if (before.IsScheduled != after.IsScheduled || before.ExpectedEntityType != after.ExpectedEntityType
				|| before.ExpectedPartyId != after.ExpectedPartyId || before.ExpectedFrom != after.ExpectedFrom
				|| before.ExpectedTo != after.ExpectedTo)
				changed.Add(Schedule);
			return changed;
		}
	}
}
