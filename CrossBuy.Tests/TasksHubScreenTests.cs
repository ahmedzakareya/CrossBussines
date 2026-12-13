using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests;

// Tasks Hub step 6: the hub screen's shaping. Pure over authorised rows, so these pin the arithmetic
// the page shows: filters, KPIs, the queue, productivity (count, median, pace, late rate) and search.
public class TasksHubScreenTests
{
	private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
	private static readonly DateTime From = Now.AddDays(-30);

	private static TaskHubEnvelope<TaskWorkRow> Env(params TaskWorkRow[] rows) => new(rows, From, Now, false, false, "WallClock");

	private static TaskWorkRow Done(int id, int emp, int elapsed, int? median, DateTime? due = null, DateTime? completed = null, string type = "Pharmacy.Dispense", bool counts = true, string origin = TaskOrigins.WorkDone) => new()
	{
		TaskId = id, TitleAr = "صرف دواء: RX-" + id, Status = TaskStatuses.Done, AssigneeEmployeeId = emp, AssigneeNameAr = "صيدلي " + emp,
		TaskTypeCode = type, TaskTypeNameAr = "صرف دواء", Module = "Pharmacy", Origin = origin, CreatedAt = Now.AddDays(-2),
		CompletedAt = completed ?? Now.AddDays(-1), DueDate = due, ElapsedMinutes = elapsed, MedianMinutes = median, CountsForProductivity = counts,
	};

	private static TaskWorkRow Open(int id, int? emp, int? team, bool overdue = false, bool overrun = false) => new()
	{
		TaskId = id, TitleAr = "طلب استشارة: CR-" + id, Status = TaskStatuses.New, AssigneeEmployeeId = emp, AssigneeTeamId = team, TeamNameAr = team != null ? "فريق القلب" : null,
		TaskTypeCode = "Hospital.ConsultRequest", Module = "Hospital", Origin = TaskOrigins.Rule, CreatedAt = Now.AddHours(-3), IsOverdue = overdue, IsOverrun = overrun,
	};

	[Fact]
	public void Kpis_count_open_flags_queue_and_done_in_window()
	{
		var m = TaskHubScreen.Build(Env(
			Open(1, 7, null, overdue: true), Open(2, null, 3), Open(3, null, 3, overrun: true),
			Done(10, 7, 20, 30), Done(11, 8, 40, 30, origin: TaskOrigins.Manual),
			Done(12, 8, 40, 30, completed: From.AddDays(-1))), // finished before the window: not "done in the period"
			new TaskHubFilters(), Now);

		Assert.Equal(new TaskHubKpis(Open: 3, Overdue: 1, Overrun: 1, Queued: 2, DoneInWindow: 2, AutoDone: 1), m.Kpis);
		Assert.Equal(new[] { 1, 2, 3 }, m.Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(new[] { 2, 3 }, m.Queue.Select(r => r.TaskId).OrderBy(i => i));
	}

	[Fact]
	public void Productivity_reports_median_pace_and_late_rate_from_counted_work_only()
	{
		var m = TaskHubScreen.Build(Env(
			Done(1, 7, 10, 20, due: Now.AddDays(-3)),          // late: finished a day after a due date two days earlier
			Done(2, 7, 30, 20, due: Now),                       // on time
			Done(3, 7, 20, 20),
			Done(4, 7, 999, 20, counts: false),                 // not counted: a cancelled request
			Open(5, 7, null, overdue: true)),
			new TaskHubFilters(), Now);

		var p = Assert.Single(m.People);
		Assert.Equal(3, p.Done);
		Assert.Equal(20, p.MedianMinutes);
		Assert.Equal(1.00m, p.Pace);         // paces 0.5, 1.5, 1.0 → median 1.0
		Assert.Equal(0.5m, p.LateRate);      // one of the two with a due date
		Assert.Equal(1, p.Open);
		Assert.Equal(1, p.Overdue);
	}

	[Fact]
	public void Filters_narrow_the_list_but_facets_keep_every_alternative()
	{
		var rows = new[] { Done(1, 7, 10, 20), Done(2, 8, 10, 20, type: "Inventory.Transfer"), Open(3, 7, null) };
		var m = TaskHubScreen.Build(Env(rows), new TaskHubFilters { Person = 7, Status = "all" }, Now);

		Assert.Equal(new[] { 1, 3 }, m.Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(2, m.Persons.Count);
		Assert.Equal(3, m.Types.Count);   // dispense, transfer, consult request
		Assert.Single(m.People);
	}

	[Fact]
	public void Status_and_flag_choose_the_list()
	{
		var rows = new[] { Done(1, 7, 10, 20), Open(2, 7, null, overdue: true), Open(3, 7, null) };
		Assert.Equal(new[] { 1 }, TaskHubScreen.Build(Env(rows), new TaskHubFilters { Status = "done" }, Now).Rows.Select(r => r.TaskId));
		Assert.Equal(new[] { 2 }, TaskHubScreen.Build(Env(rows), new TaskHubFilters { Flag = "overdue" }, Now).Rows.Select(r => r.TaskId));
		Assert.Equal(3, TaskHubScreen.Build(Env(rows), new TaskHubFilters { Status = "all" }, Now).Total);
	}

	[Fact]
	public void Unknown_filter_values_fall_back_instead_of_hiding_everything()
	{
		var f = new TaskHubFilters { Status = "x", Flag = "y", Origin = "z", Days = 13, Page = -2, Q = "  " }.Normalised();
		Assert.Equal(("open", (string?)null, (string?)null, 30, 1, (string?)null), (f.Status, f.Flag, f.Origin, f.Days, f.Page, f.Q));
	}

	[Fact]
	public void Search_ignores_the_arabic_article_and_finds_by_number()
	{
		var r = Open(42, 7, 3);
		Assert.True(TaskHubScreen.Matches(r, "الاستشارة"));   // the title says «استشارة»
		Assert.True(TaskHubScreen.Matches(r, "القلب"));
		Assert.True(TaskHubScreen.Matches(r, "#42"));
		Assert.False(TaskHubScreen.Matches(r, "صرف"));
	}

	[Fact]
	public void Pages_hold_twenty_five_and_a_page_past_the_end_shows_the_last()
	{
		var rows = Enumerable.Range(1, 60).Select(i => Open(i, 7, null)).ToArray();
		var m = TaskHubScreen.Build(Env(rows), new TaskHubFilters { Page = 9 }, Now);
		Assert.Equal(3, m.Pages);
		Assert.Equal(3, m.Page);
		Assert.Equal(10, m.Rows.Count);
	}

	[Fact]
	public void Branch_and_department_filter_by_the_assignee_and_offer_their_facets()
	{
		var a = Done(1, 7, 10, 20) with { BranchId = 17, BranchNameAr = "فرع الشرق", DepartmentId = 4, DepartmentNameAr = "الصيدلية" };
		var b = Done(2, 8, 10, 20) with { BranchId = 18, BranchNameAr = "فرع الغرب", DepartmentId = 4, DepartmentNameAr = "الصيدلية" };
		var c = Open(3, 9, null) with { BranchId = 17, BranchNameAr = "فرع الشرق", DepartmentId = 5, DepartmentNameAr = "الاستقبال" };

		var byBranch = TaskHubScreen.Build(Env(a, b, c), new TaskHubFilters { Branch = 17, Status = "all" }, Now);
		Assert.Equal(new[] { 1, 3 }, byBranch.Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(2, byBranch.Branches.Count);
		Assert.Equal(2, byBranch.Departments.Count);

		var byDept = TaskHubScreen.Build(Env(a, b, c), new TaskHubFilters { Dept = 4, Status = "all" }, Now);
		Assert.Equal(new[] { 1, 2 }, byDept.Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(new[] { 7, 8 }, byDept.People.Select(p => p.EmployeeId).OrderBy(i => i));
	}

	[Fact]
	public void Who_did_what_follows_the_person_and_module_filters_newest_first()
	{
		TaskActivityRow Act(int actor, string module, int day, int count) => new()
		{
			ActorEmployeeId = actor, Module = module, Day = Now.Date.AddDays(-day), Count = count, EventType = "HospitalDispense.Dispensed",
			EventLabelAr = "صرف وصفة", EventLabelEn = "Dispensed a prescription", SourceType = "HospitalDispense",
		};
		var acts = new TaskHubEnvelope<TaskActivityRow>(new[] { Act(7, "Pharmacy", 2, 3), Act(8, "Pharmacy", 1, 1), Act(7, "Inventory", 0, 2) }, From, Now, false, false, "WallClock");

		var mine = TaskHubScreen.Build(Env(), new TaskHubFilters { Person = 7 }, Now, acts);
		Assert.Equal(new[] { "Inventory", "Pharmacy" }, mine.Activity.Select(a => a.Module));
		var pharmacy = TaskHubScreen.Build(Env(), new TaskHubFilters { Module = "Pharmacy" }, Now, acts);
		Assert.Equal(new[] { 8, 7 }, pharmacy.Activity.Select(a => a.ActorEmployeeId));
		Assert.False(pharmacy.ActivityTruncated);
	}

	[Fact]
	public void Every_action_in_the_event_log_reads_in_arabic()
	{
		// The action words BusinessEvents held on 2026-12-10; none may reach the Arabic screen in English.
		foreach (var a in new[] { "Created", "Updated", "Assigned", "StatusChanged", "Completed", "Cancelled", "Submitted", "Approved", "Rejected",
			"Requested", "Accepted", "Posted", "Reversed", "Released", "Produced", "StageChanged", "FollowUpScheduled", "HandoverRequested", "HandoverWithdrawn" })
			Assert.Matches("[\u0600-\u06FF]", TaskHubReadService.ActionLabel(a).Ar);
		Assert.Equal(("طلب تسليم المهمة", "Asked to hand over"), TaskHubReadService.EventLabel("Task.HandoverRequested"));
		Assert.Equal("Something new", TaskHubReadService.ActionLabel("SomethingNew").En);
	}

	[Fact]
	public void Module_names_never_show_a_raw_code()
	{
		foreach (var m in new[] { "Hospital", "Pharmacy", "Inventory", "Tasks", "Hr", "Accounting", "Crm", "Projects", "Sales", "Purchasing", "Manufacturing", "Pos" })
		{
			Assert.Matches("[\\u0600-\\u06FF]", TaskHubScreen.ModuleAr(m));
			Assert.NotEqual("Hr", TaskHubScreen.ModuleEn(m)); Assert.NotEqual("Crm", TaskHubScreen.ModuleEn(m)); Assert.NotEqual("Pos", TaskHubScreen.ModuleEn(m));
		}
	}
	// §10 #2: a task's platform tags filter the hub, are searchable by name, count as a facet over the whole served set,
	// and come back per listed row for its chips. A task without tags is not lost from the unfiltered list.
	[Fact]
	public void Tags_filter_search_facet_and_chips()
	{
		var urgent = new TaskHubTag(5, "عاجل"); var branch = new TaskHubTag(6, "فرع المعادي");
		var tags = new Dictionary<int, IReadOnlyList<TaskHubTag>> { [1] = new[] { urgent, branch }, [2] = new[] { urgent } };
		var env = Env(Open(1, 7, null), Open(2, 8, null), Open(3, 9, null));

		var all = TaskHubScreen.Build(env, new TaskHubFilters(), Now, null, tags);
		Assert.Equal(new[] { 1, 2, 3 }, all.Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(new[] { ("5", 2), ("6", 1) }, all.Tags.Select(o => (o.Value, o.Count)));
		Assert.Equal(new[] { 5, 6 }, all.TagsByTask[1].Select(t => t.Id));
		Assert.Empty(all.TagsByTask[3]);

		Assert.Equal(new[] { 1, 2 }, TaskHubScreen.Build(env, new TaskHubFilters { Tag = 5 }, Now, null, tags).Rows.Select(r => r.TaskId).OrderBy(i => i));
		Assert.Equal(new[] { 1 }, TaskHubScreen.Build(env, new TaskHubFilters { Q = "المعادي" }, Now, null, tags).Rows.Select(r => r.TaskId));
		Assert.Empty(TaskHubScreen.Build(env, new TaskHubFilters { Tag = 99 }, Now, null, tags).Rows);
	}
}
