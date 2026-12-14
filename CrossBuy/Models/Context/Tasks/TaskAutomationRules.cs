namespace CrossBuy.Models.Context.Tasks
{
	// ==========================================================================================
	// NO-CODE AUTOMATION RULES (docs/CrossBuy_Tasks_Hub_Design.md §10.17; market gap #1, owner 2026-12-13
	// «موافق» to the order 4 → 3 → 2 → 1). «When this happens to a task, and it matches these conditions,
	// do these actions» — built from a form, no code.
	//
	// The rule is a FIXED SHAPE on purpose: one trigger, up to four conditions, up to five actions, each in
	// its own column. Every value can be validated (company, catalogue, status table) before the rule is
	// saved, and the screen can say in plain words what the rule will do. Free-form JSON could do neither.
	// ==========================================================================================
	public class TaskAutomationRule
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public bool IsActive { get; set; }

		/// TaskAutomationTriggers value.
		public string TriggerEvent { get; set; } = TaskAutomationTriggers.Created;

		// Conditions — all optional, ALL must match (AND). Read from the task row at the time the rule runs.
		public string? CondTaskTypeCode { get; set; }
		public string? CondPriority { get; set; }
		public int? CondTeamId { get; set; }
		/// Only for TriggerEvent = StatusChanged: the status the task moved TO.
		public string? CondStatus { get; set; }

		// Actions — at least one. Run in this order: status, priority, assignee, due date, notice.
		public string? ActStatus { get; set; }
		public string? ActPriority { get; set; }
		public int? ActAssigneeEmployeeId { get; set; }
		/// The due date becomes today + N WORKING days (the company's working-hours calendar, §10.14).
		public int? ActDueWorkingDays { get; set; }
		public int? ActNotifyEmployeeId { get; set; }

		public int CreatedByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		/// Soft delete: the run log keeps pointing at the rule that acted.
		public DateTime? DeletedAt { get; set; }
	}

	/// One rule meeting one event. UNIQUE (RuleId, EventUid): a redelivered event never acts twice.
	public class TaskAutomationRun
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RuleId { get; set; }
		public int TaskId { get; set; }
		public Guid EventUid { get; set; }
		public string EventType { get; set; } = "";
		/// TaskAutomationOutcomes value.
		public string Outcome { get; set; } = TaskAutomationOutcomes.Applied;
		public string? DetailAr { get; set; }
		public string? DetailEn { get; set; }
		public DateTime At { get; set; }
	}

	public static class TaskAutomationTriggers
	{
		public const string Created = "Created", StatusChanged = "StatusChanged", Completed = "Completed",
			BecameOverdue = "BecameOverdue", Assigned = "Assigned";

		public static readonly string[] All = { Created, StatusChanged, Completed, BecameOverdue, Assigned };
		public static bool IsKnown(string? t) => t != null && All.Contains(t);
	}

	public static class TaskAutomationOutcomes
	{
		/// Applied: at least one action changed something. Unchanged: every action was already true.
		/// NotMatched is never written — a rule whose conditions fail leaves no row, or the log would be noise.
		public const string Applied = "Applied", Unchanged = "Unchanged", Refused = "Refused", LoopGuard = "LoopGuard";
	}
}
