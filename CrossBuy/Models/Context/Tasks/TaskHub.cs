namespace CrossBuy.Models.Context.Tasks
{
	// ==========================================================================================
	// TASKS HUB — task types, teams, and how a task came to exist.
	// Design: docs/CrossBuy_Tasks_Hub_Design.md. Schema: deploy/sql/tasks_hub_slice_001.sql.
	//
	// Every table carries CompanyId and every read names it. There is no company default anywhere:
	// an unresolved company reads nothing and writes nothing (same discipline as TaskEcosystem).
	// Assignment HISTORY is not stored here: it is BusinessEvents (Task.Assigned and friends).
	// ==========================================================================================

	/// نوع المهمة — one entry in a company's task-type catalogue, e.g. Hospital.Consultation.
	/// The type is what duration statistics group by: tasks without one have no baseline.
	public class TaskType
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public string Module { get; set; } = "";
		public int? DefaultTeamId { get; set; }
		public bool CountsForProductivity { get; set; } = true;
		// A manager's target, used ONLY while history is too thin to quote (Baseline = ManualTarget).
		public int? ManualTargetMinutes { get; set; }
		// Slice 006: the least skill level (TaskSkillLevels) this type's tasks need when a team routes by skill. Null = any.
		public byte? MinSkillLevel { get; set; }
		// Slice 009 (§10.15): may a person ask for this kind of work through the request form? Internal = any employee who
		// uses Tasks; Portal = a customer through the client portal as well. Both off = the type is only raised by rules.
		public bool IsRequestable { get; set; }
		public bool IsPortalRequestable { get; set; }
		// The line shown under the type on the request form («اكتب رقم الجهاز ومكانه»).
		public string? RequestHintAr { get; set; }
		public string? RequestHintEn { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime CreatedAt { get; set; }
	}

	/// فريق عمل — a group a task can be assigned to instead of one person. It may span several org
	/// units, so HierarchicalId is an optional anchor, not an owner.
	public class TaskTeam
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public int? LeadEmployeeId { get; set; }
		public int? HierarchicalId { get; set; }
		public string AutoAssignMode { get; set; } = TaskTeamAssignModes.None;
		public int? LastAssignedEmployeeId { get; set; }   // RoundRobin cursor
		// Slice 006: a member holding this many open tasks is skipped by every hand-out; all full = the task waits. Null = no cap.
		public int? MaxOpenPerMember { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime CreatedAt { get; set; }
	}

	public class TaskTeamMember
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int TeamId { get; set; }
		public int EmployeeId { get; set; }
		public bool IsLead { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// تسليم مهمة طويلة — the OPEN state of a handover (docs/CrossBuy_Tasks_Hub_Design.md 4b, slice 002).
	/// What happened is in BusinessEvents (Task.Handover*); this row holds what is still waiting and the note.
	public class TaskHandover
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int TaskId { get; set; }
		public int FromEmployeeId { get; set; }
		public int ToEmployeeId { get; set; }
		public int RequestedByEmployeeId { get; set; }
		public string Note { get; set; } = "";
		public int? RemainingMinutes { get; set; }
		public string Status { get; set; } = TaskHandoverStatuses.Pending;
		public DateTime RequestedAt { get; set; }
		public DateTime? DecidedAt { get; set; }
		public int? DecidedByEmployeeId { get; set; }
		public string? DecisionReason { get; set; }
	}

	public static class TaskHandoverStatuses
	{
		public const string Pending = "Pending";
		public const string Accepted = "Accepted";
		public const string Declined = "Declined";
		public const string Withdrawn = "Withdrawn";
	}

	/// How a team hands out work. None = a queue members claim from; the other two pick a member at
	/// once, trying members who are online first.
	public static class TaskTeamAssignModes
	{
		public const string None = "None";
		public const string RoundRobin = "RoundRobin";
		public const string LeastLoad = "LeastLoad";
		/// «حسب المهارة» (slice 004): each new task goes at once to the member who fits its type best
		/// (TaskSkillService): qualified first, online first, least load, then experience.
		public const string Skill = "Skill";
		public static readonly IReadOnlyList<string> All = new[] { None, RoundRobin, LeastLoad, Skill };
		public static bool IsKnown(string? m) => m != null && All.Contains(m, StringComparer.Ordinal);
	}

	/// How a task came to exist. Null on a row means a legacy task, read as Manual.
	///   Projection — mirrors a request elsewhere that somebody must still ACT on (an approval, a consult
	///                request, a referral); its life follows the source.
	///   WorkDone   — credits work that ALREADY happened (a signed consultation, a dispense, a return);
	///                created Done with the source's own times; nobody acts on it.
	public static class TaskOrigins
	{
		public const string Manual = "Manual";
		public const string Rule = "Rule";
		public const string Projection = "Projection";
		public const string WorkDone = "WorkDone";
		public static readonly IReadOnlyList<string> All = new[] { Manual, Rule, Projection, WorkDone };
		public static bool IsKnown(string? o) => o != null && All.Contains(o, StringComparer.Ordinal);
	}
}

namespace CrossBuy.Models.Context.Tasks
{
	/// مهمة متكررة: a task that repeats on a calendar (Tasks hub §10, slice 003). The row is the DEFINITION; each
	/// occurrence is an ordinary TaskItem raised by the generator, linked back as (EntityType "TaskRecurrence", EntityId = ID)
	/// and deduped per day by the orchestration ledger. A missed day is not back-filled.
	public class TaskRecurrence
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Title { get; set; } = "";
		public string? TitleEn { get; set; }
		public string? Description { get; set; }
		public string Priority { get; set; } = "Normal";
		public int? AssigneeEmployeeId { get; set; }
		public string? TaskTypeCode { get; set; }
		/// Daily | Weekly | Monthly (TaskRecurrenceFrequencies).
		public string Frequency { get; set; } = TaskRecurrenceFrequencies.Weekly;
		public int IntervalCount { get; set; } = 1;
		/// Weekly: comma list of 0..6 (0 = Sunday). Null = the start date's weekday.
		public string? WeekDays { get; set; }
		/// Monthly: 1..31, clamped to the month's last day. Null = the start date's day.
		public int? MonthDay { get; set; }
		public int DueAfterDays { get; set; }
		public DateTime StartDate { get; set; }
		public DateTime? EndDate { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime? LastRunDate { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// The manager's word on one person for one task type (slice 004): «مؤهل» Qualified overrides the absence of
	/// experience; «مستبعد» Excluded keeps the type away from them whatever their record says. No row = the
	/// record decides (finished tasks of the type, a linked course).
	public class TaskSkill
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EmployeeId { get; set; }
		public string TaskTypeCode { get; set; } = "";
		/// Qualified | Excluded (TaskSkillStances).
		public string Stance { get; set; } = TaskSkillStances.Qualified;
		public string? Note { get; set; }
		// Slice 006: the manager's level (TaskSkillLevels), null = derived from the work; and the day a «qualified» lapses.
		public byte? Level { get; set; }
		public DateTime? ValidUntil { get; set; }
		public int SetByEmployeeId { get; set; }
		public DateTime SetAt { get; set; }
	}

	/// Slice 006: 1 مبتدئ Beginner · 2 متمكّن Proficient · 3 خبير Expert.
	public static class TaskSkillLevels
	{
		public const byte Beginner = 1, Proficient = 2, Expert = 3;
		public static bool IsKnown(int? l) => l is >= 1 and <= 3;
		public static string Ar(int l) => l switch { 3 => "خبير", 2 => "متمكّن", _ => "مبتدئ" };
		public static string En(int l) => l switch { 3 => "Expert", 2 => "Proficient", _ => "Beginner" };
	}

	public static class TaskSkillStances
	{
		public const string Qualified = "Qualified", Excluded = "Excluded";
		public static bool IsKnown(string? s) => s is Qualified or Excluded;
	}

	/// A training course that qualifies for a task type (slice 004). HR's TrainingCourses is not touched.
	public class TaskTypeCourse
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string TaskTypeCode { get; set; } = "";
		public int CourseId { get; set; }
		// Slice 006: a completion qualifies only this many months; null = for good.
		public int? ValidMonths { get; set; }
		public int CreatedByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// Slice 006: a company's own stage of one task type (Zoho Blueprint-like). Category maps it onto the three
	/// load-bearing statuses (New | InProgress | Done), so moving a task to a stage moves its status with it and every
	/// Done-based screen, rule and report keeps working. NextCodes: the stages a task may move to (CSV); null = any.
	public class TaskTypeStage
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string TaskTypeCode { get; set; } = "";
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public string Category { get; set; } = TaskStatuses.InProgress;
		public int SortOrder { get; set; }
		public string? NextCodes { get; set; }
		public bool IsActive { get; set; } = true;
		public int CreatedByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// Slice 007: one employee's named filter set on the task list («مهامي العاجلة هذا الأسبوع»). Personal: only its
	/// owner sees, applies or removes it. At most one per owner is the DEFAULT, opened when the list is opened bare.
	public class TaskSavedView
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EmployeeId { get; set; }
		public string Name { get; set; } = "";
		public string Scope { get; set; } = "mine";   // mine | all — which list it belongs to
		public string? ViewKey { get; set; }           // all | urgent | overdue | inprogress | done
		public string? Q { get; set; }
		public int? AssigneeId { get; set; }
		public string? Status { get; set; }
		public string? Priority { get; set; }
		public string? Sort { get; set; }
		public bool IsDefault { get; set; }
		public DateTime CreatedAt { get; set; }
		public DateTime? DeletedAt { get; set; }
	}

	/// Slice 008: a company's WORKING TIME for task deadlines and escalation (§10.14). Only the HOURS and the zone live
	/// here; the weekly rest days come from the company's HR rule pack (HrRules.Weekend) and the holidays from
	/// OfficialHolidays — read, never copied. No row, or IsEnabled = false, = plain calendar time (the behaviour before).
	public class TaskWorkCalendarSetting
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public bool IsEnabled { get; set; }
		public TimeSpan DayStart { get; set; } = new(8, 0, 0);
		public TimeSpan DayEnd { get; set; } = new(16, 0, 0);
		public string TimeZoneId { get; set; } = "Arab Standard Time";
		public int? UpdatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	/// Slice 009 (§10.15): one request made through the request form. The request is the SOURCE of the task it raised
	/// (TaskItems.EntityType = "TaskRequest"), so the requester and the channel are kept even after the task is reassigned.
	/// Internal: RequesterEmployeeId is set. Portal: CustomerId + PortalUserId are set, and the customer reads the
	/// request's progress through this row, never the task itself.
	public class TaskRequest
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string TaskTypeCode { get; set; } = "";
		public string Channel { get; set; } = TaskRequestChannels.Internal;
		public string Subject { get; set; } = "";
		public string? Details { get; set; }
		public int? RequesterEmployeeId { get; set; }
		public int? CustomerId { get; set; }
		public int? PortalUserId { get; set; }
		public int? TaskId { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	public static class TaskRequestChannels
	{
		public const string Internal = "Internal", Portal = "Portal";
	}

	public static class TaskRecurrenceFrequencies
	{
		public const string Daily = "Daily", Weekly = "Weekly", Monthly = "Monthly";
		public static bool IsKnown(string? f) => f is Daily or Weekly or Monthly;
	}

	/// Slice 012: one action the phone queued while it had no connection (§10.21). Written BEFORE the action runs; the
	/// unique (CompanyId, EmployeeId, ClientActionId) refuses a second copy, so an action sent twice is done once.
	[Microsoft.EntityFrameworkCore.Index(nameof(CompanyId), nameof(EmployeeId), nameof(ClientActionId), IsUnique = true, Name = "UX_TaskSyncReceipts_Action")]
	public class TaskSyncReceipt
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EmployeeId { get; set; }
		public Guid ClientActionId { get; set; }
		public string Kind { get; set; } = "";
		public int? TaskId { get; set; }
		public string Outcome { get; set; } = TaskSyncOutcomes.Pending;   // Pending | Done | Failed
		public long? ResultId { get; set; }
		public DateTime? DeviceAt { get; set; }                         // when it happened on the phone (UTC, clamped)
		public DateTime CreatedAt { get; set; }
	}

	public static class TaskSyncOutcomes
	{
		public const string Pending = "Pending", Done = "Done", Failed = "Failed";
	}
}
