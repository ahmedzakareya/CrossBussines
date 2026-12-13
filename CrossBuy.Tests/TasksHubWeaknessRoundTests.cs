using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.12 (owner 2026-12-13 «اشتغل علي نقاط الضعف»): the three weaknesses of the evaluation.
	//   1. a team's cap on each member's open work, on every hand-out path;
	//   2. skill LEVELS (derived or the manager's), an expiry on the manager's word, a validity on a course, and a
	//      type's minimum level that never hands work to someone below it;
	//   3. a task type's own stages: a move follows NextCodes, moves the status through the one status path, and is
	//      recorded as Task.StageChanged.
	public class TasksHubWeaknessRoundTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private const string Type = TaskTypeCatalogue.LabResult;

		private sealed class RecordingEvents : IBusinessEventService
		{
			public readonly List<BusinessEventRecord> Recorded = new();
			public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
			{ Recorded.Add(record); return Task.FromResult((long)Recorded.Count); }
			public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored) => throw new InvalidOperationException("not used");
		}

		private static async Task<TaskTeam> TeamAsync(OrchestrationFixture f, string mode, int? cap, params int[] members)
		{
			var team = new TaskTeam { CompanyId = Co, NameAr = "المختبر", NameEn = "Lab", AutoAssignMode = mode, MaxOpenPerMember = cap, CreatedAt = DateTime.UtcNow };
			f.Db.TaskTeams.Add(team);
			await f.Db.SaveChangesAsync();
			foreach (var m in members) f.Db.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = m, CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();
			return team;
		}

		private static async Task<TaskType> TypeAsync(OrchestrationFixture f, int? teamId, byte? minLevel = null)
		{
			var t = new TaskType { CompanyId = Co, Code = Type, NameAr = "نتيجة مختبر", NameEn = "Lab result", Module = "Lab", DefaultTeamId = teamId, MinSkillLevel = minLevel, CreatedAt = DateTime.UtcNow };
			f.Db.TaskTypes.Add(t);
			await f.Db.SaveChangesAsync();
			return t;
		}

		private static void Done(OrchestrationFixture f, int emp, int n, int late = 0)
		{
			for (int i = 0; i < n; i++)
			{
				var due = DateTime.Now.Date.AddDays(-10 - i).AddHours(23);
				var done = i < late ? due.AddDays(2) : due.AddHours(-5);
				f.Db.TaskItems.Add(new TaskItem { CompanyId = Co, Title = "done", AssigneeEmployeeId = emp, CreatedByEmployeeId = 0, Status = "Done",
					TaskTypeCode = Type, DueDate = due, CompletedAt = done.ToUniversalTime(), CreatedAt = DateTime.UtcNow.AddDays(-30) });
			}
		}

		private static void Open(OrchestrationFixture f, int emp, int n)
		{
			for (int i = 0; i < n; i++)
				f.Db.TaskItems.Add(new TaskItem { CompanyId = Co, Title = "open", AssigneeEmployeeId = emp, CreatedByEmployeeId = 0, Status = "New", CreatedAt = DateTime.UtcNow });
		}

		private static TaskItem Queued(OrchestrationFixture f)
		{
			var t = new TaskItem { CompanyId = Co, Title = "نتيجة تحليل", AssigneeEmployeeId = 0, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = Type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(t);
			return t;
		}

		// ---- 1. capacity ----------------------------------------------------------------------------------

		[Fact]
		public async Task A_member_at_the_cap_is_skipped_and_a_full_team_keeps_the_task_in_its_queue()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a"); var b = f.AddEmployee(Co, "b");
			await TypeAsync(f, null);
			var team = await TeamAsync(f, TaskTeamAssignModes.LeastLoad, 2, a.ID, b.ID);
			Open(f, a.ID, 1); Open(f, b.ID, 2);                     // b is at the cap of 2
			var first = Queued(f); var second = Queued(f);
			await f.Db.SaveChangesAsync();
			var svc = new TaskAssignmentService(f.Db, new RecordingEvents(), null, _ => false);

			var r1 = await svc.AssignToTeamAsync(Co, first.ID, team.ID, actorEmployeeId: 1);
			Assert.Equal((true, a.ID), (r1.Ok, r1.AssigneeEmployeeId));       // a now holds 2 = full
			var r2 = await svc.AssignToTeamAsync(Co, second.ID, team.ID, actorEmployeeId: 1);
			Assert.Equal((true, 0), (r2.Ok, r2.AssigneeEmployeeId));          // everyone full: it waits in the queue
			Assert.Equal(((int?)team.ID, 0), f.Db.TaskItems.AsNoTracking().Where(t => t.ID == second.ID).Select(t => new { t.AssigneeTeamId, t.AssigneeEmployeeId }).AsEnumerable().Select(x => (x.AssigneeTeamId, x.AssigneeEmployeeId)).Single());

			// Done work does not count against the cap.
			var open = f.Db.TaskItems.First(t => t.AssigneeEmployeeId == b.ID && t.Status == "New");
			open.Status = "Done"; open.CompletedAt = DateTime.UtcNow; await f.Db.SaveChangesAsync();
			Assert.Equal(new[] { b.ID }, await TaskTeamCapacity.FreeMembersAsync(f.Db, Co, 2, new List<int> { a.ID, b.ID }, default));
			Assert.Equal(new[] { a.ID, b.ID }, await TaskTeamCapacity.FreeMembersAsync(f.Db, Co, null, new List<int> { a.ID, b.ID }, default));   // no cap
		}

		[Fact]
		public async Task A_system_task_routed_by_skill_respects_the_cap_too()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new TaskRecurrenceRule() });
			var expert = f.AddEmployee(Co, "expert"); var idle = f.AddEmployee(Co, "idle");
			var team = await TeamAsync(f, TaskTeamAssignModes.Skill, 1, expert.ID, idle.ID);
			await TypeAsync(f, team.ID);
			Done(f, expert.ID, 3); Open(f, expert.ID, 1);             // the best fit is full (cap 1)
			var start = new DateTime(2026, 12, 1);
			f.Db.TaskRecurrences.Add(new TaskRecurrence { CompanyId = Co, Title = "مراجعة النتائج", TaskTypeCode = Type, Frequency = "Daily", IntervalCount = 1, StartDate = start, IsActive = true, CreatedAt = start });
			await f.Db.SaveChangesAsync();

			Assert.Equal(1, (await TaskRecurrenceReconcile.RunAsync(f.Db, f.Orchestration, Co, () => new DateTime(2026, 12, 13, 10, 0, 0))).Raised);

			var raised = f.TasksFor(Co).Single(t => t.EntityType == EntityRegistry.TaskRecurrence);
			// Nobody else is qualified, so the routing falls to the not-excluded idle member rather than the full expert.
			Assert.Equal((idle.ID, (int?)team.ID), (raised.AssigneeEmployeeId, raised.AssigneeTeamId));
		}

		[Fact]
		public async Task The_team_screen_saves_the_cap_and_refuses_a_bad_one_under_its_field()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a");
			var admin = new TaskTeamAdminService(f.Db, _ => false);
			TaskTeamSaveInput Input(string? cap) => new() { NameAr = "فريق السعة", Mode = TaskTeamAssignModes.LeastLoad, MemberIds = new() { a.ID }, MaxOpenPerMember = cap };

			foreach (var bad in new[] { "0", "501", "2.5", "abc", "-3" })
				Assert.Equal(new[] { "maxOpenPerMember" }, (await admin.SaveAsync(Co, Input(bad))).Errors.Keys);
			var ok = await admin.SaveAsync(Co, Input(" 7 "));
			Assert.True(ok.Ok);
			Assert.Equal(7, f.Db.TaskTeams.AsNoTracking().Single(t => t.NameAr == "فريق السعة").MaxOpenPerMember);
			var id = f.Db.TaskTeams.AsNoTracking().Single(t => t.NameAr == "فريق السعة").ID;
			var cleared = Input("");
			cleared.Id = id;
			Assert.True((await admin.SaveAsync(Co, cleared)).Ok);
			Assert.Null(f.Db.TaskTeams.AsNoTracking().Single(t => t.ID == id).MaxOpenPerMember);   // empty = no cap
		}

		// ---- 2. levels and expiry ------------------------------------------------------------------------

		[Fact]
		public async Task Levels_are_derived_from_the_record_and_the_managers_level_wins()
		{
			Assert.Equal(0, TaskSkillRouting.DerivedLevel(false, 50, 50));
			Assert.Equal(TaskSkillLevels.Beginner, TaskSkillRouting.DerivedLevel(true, 0, 0));
			Assert.Equal(TaskSkillLevels.Beginner, TaskSkillRouting.DerivedLevel(true, 4, 4));
			Assert.Equal(TaskSkillLevels.Proficient, TaskSkillRouting.DerivedLevel(true, 5, 0));
			Assert.Equal(TaskSkillLevels.Proficient, TaskSkillRouting.DerivedLevel(true, 20, 15));   // 75% on time is not expert
			Assert.Equal(TaskSkillLevels.Expert, TaskSkillRouting.DerivedLevel(true, 20, 16));       // 80%

			using var f = new OrchestrationFixture();
			var vet = f.AddEmployee(Co, "vet"); var told = f.AddEmployee(Co, "told");
			await TypeAsync(f, null);
			Done(f, vet.ID, 6);
			f.Db.TaskSkills.Add(new TaskSkill { CompanyId = Co, EmployeeId = told.ID, TaskTypeCode = Type, Stance = TaskSkillStances.Qualified, Level = TaskSkillLevels.Expert, SetByEmployeeId = 1, SetAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();

			var fit = await TaskSkillRouting.FitAsync(f.Db, Co, Type, new[] { vet.ID, told.ID });
			Assert.Equal(((int)TaskSkillLevels.Proficient, false), (fit[vet.ID].Level, fit[vet.ID].LevelByManager));
			Assert.Equal(((int)TaskSkillLevels.Expert, true), (fit[told.ID].Level, fit[told.ID].LevelByManager));
		}

		[Fact]
		public async Task An_expired_word_is_ignored_and_a_lapsed_course_no_longer_qualifies()
		{
			using var f = new OrchestrationFixture();
			var lapsedQ = f.AddEmployee(Co, "lapsedQ"); var lapsedX = f.AddEmployee(Co, "lapsedX"); var fresh = f.AddEmployee(Co, "fresh"); var old = f.AddEmployee(Co, "old"); var undated = f.AddEmployee(Co, "undated");
			await TypeAsync(f, null);
			Done(f, lapsedX.ID, 2);
			f.Db.TaskSkills.AddRange(
				new TaskSkill { CompanyId = Co, EmployeeId = lapsedQ.ID, TaskTypeCode = Type, Stance = TaskSkillStances.Qualified, ValidUntil = DateTime.Now.Date.AddDays(-1), SetByEmployeeId = 1, SetAt = DateTime.UtcNow },
				new TaskSkill { CompanyId = Co, EmployeeId = lapsedX.ID, TaskTypeCode = Type, Stance = TaskSkillStances.Excluded, ValidUntil = DateTime.Now.Date.AddDays(-1), SetByEmployeeId = 1, SetAt = DateTime.UtcNow });
			var course = new TrainingCourse { CompanyID = Co, Code = "LIC", Title = "ترخيص الجهاز", IsActive = true };
			f.Db.TrainingCourses.Add(course);
			await f.Db.SaveChangesAsync();
			f.Db.TaskTypeCourses.Add(new TaskTypeCourse { CompanyId = Co, TaskTypeCode = Type, CourseId = course.ID, ValidMonths = 12, CreatedByEmployeeId = 1, CreatedAt = DateTime.UtcNow });
			f.Db.TrainingEnrollments.AddRange(
				new TrainingEnrollment { CompanyID = Co, CourseId = course.ID, EmployeeID = fresh.ID, Status = "Completed", CompletedAt = DateTime.UtcNow.AddMonths(-3) },
				new TrainingEnrollment { CompanyID = Co, CourseId = course.ID, EmployeeID = old.ID, Status = "Completed", CompletedAt = DateTime.UtcNow.AddMonths(-13) },
				new TrainingEnrollment { CompanyID = Co, CourseId = course.ID, EmployeeID = undated.ID, Status = "Completed" });
			await f.Db.SaveChangesAsync();

			var fit = await TaskSkillRouting.FitAsync(f.Db, Co, Type, new[] { lapsedQ.ID, lapsedX.ID, fresh.ID, old.ID, undated.ID });
			Assert.Equal((false, true), (fit[lapsedQ.ID].Qualified, fit[lapsedQ.ID].StanceExpired));   // the lapsed «qualified» no longer qualifies
			Assert.Equal((true, true), (fit[lapsedX.ID].Qualified, fit[lapsedX.ID].StanceExpired));    // the lapsed «excluded» no longer excludes
			Assert.Equal(((string?)"ترخيص الجهاز", true), (fit[fresh.ID].CourseTitle, fit[fresh.ID].Qualified));
			Assert.Equal(((string?)null, false, (string?)"ترخيص الجهاز"), (fit[old.ID].CourseTitle, fit[old.ID].Qualified, fit[old.ID].LapsedCourseTitle));
			Assert.False(fit[undated.ID].Qualified);                                                     // no completion date cannot prove it is recent

			// …and the pick treats the lapsed exclusion as no exclusion.
			Assert.Equal(lapsedX.ID, await TaskSkillRouting.PickAsync(f.Db, Co, Type, new[] { lapsedX.ID }, _ => false));
		}

		[Fact]
		public async Task A_minimum_level_never_hands_work_below_it_and_the_higher_level_wins_a_tie()
		{
			using var f = new OrchestrationFixture();
			var beginner = f.AddEmployee(Co, "beginner"); var pro = f.AddEmployee(Co, "pro"); var expert = f.AddEmployee(Co, "expert");
			var type = await TypeAsync(f, null, minLevel: TaskSkillLevels.Proficient);
			Done(f, beginner.ID, 1); Done(f, pro.ID, 6);
			f.Db.TaskSkills.Add(new TaskSkill { CompanyId = Co, EmployeeId = expert.ID, TaskTypeCode = Type, Stance = TaskSkillStances.Qualified, Level = TaskSkillLevels.Expert, SetByEmployeeId = 1, SetAt = DateTime.UtcNow });
			Open(f, pro.ID, 1); Open(f, expert.ID, 1);              // the beginner is the least busy
			await f.Db.SaveChangesAsync();
			Task<int?> Pick(params int[] m) => TaskSkillRouting.PickAsync(f.Db, Co, Type, m.OrderBy(x => x).ToList(), _ => false);

			Assert.Equal(expert.ID, await Pick(beginner.ID, pro.ID, expert.ID));   // same load: the higher level goes first; the beginner is below the minimum
			Assert.Null(await Pick(beginner.ID));                                   // nobody reaches the minimum: it waits for the manager
			type.MinSkillLevel = null; await f.Db.SaveChangesAsync();
			Assert.Equal(beginner.ID, await Pick(beginner.ID, pro.ID, expert.ID)); // without a minimum, least load leads again
		}

		[Fact]
		public async Task The_skill_screen_validates_level_expiry_course_months_and_the_minimum()
		{
			using var f = new OrchestrationFixture();
			var p = f.AddEmployee(Co, "p");
			await TypeAsync(f, null);
			var course = new TrainingCourse { CompanyID = Co, Code = "C9", Title = "دورة", IsActive = true };
			f.Db.TrainingCourses.Add(course);
			await f.Db.SaveChangesAsync();
			var svc = new TaskSkillService(f.Db);

			Assert.Equal(new[] { "level" }, (await svc.SetStanceAsync(Co, Type, p.ID, TaskSkillStances.Qualified, null, 1, level: 4)).Errors.Keys);
			Assert.Equal(new[] { "level" }, (await svc.SetStanceAsync(Co, Type, p.ID, TaskSkillStances.Excluded, null, 1, level: 2)).Errors.Keys);
			Assert.Equal(new[] { "validUntil" }, (await svc.SetStanceAsync(Co, Type, p.ID, TaskSkillStances.Qualified, null, 1, validUntil: DateTime.Now.Date.AddDays(-1))).Errors.Keys);
			Assert.True((await svc.SetStanceAsync(Co, Type, p.ID, TaskSkillStances.Qualified, null, 1, level: 3, validUntil: DateTime.Now.Date.AddDays(30))).Ok);
			var row = f.Db.TaskSkills.AsNoTracking().Single(s => s.EmployeeId == p.ID);
			Assert.Equal(((byte?)3, (DateTime?)DateTime.Now.Date.AddDays(30)), (row.Level, row.ValidUntil));

			Assert.Equal(new[] { "validMonths" }, (await svc.SetCourseAsync(Co, Type, course.ID, true, 1, validMonths: 0)).Errors.Keys);
			Assert.Equal(new[] { "validMonths" }, (await svc.SetCourseAsync(Co, Type, course.ID, true, 1, validMonths: 121)).Errors.Keys);
			Assert.True((await svc.SetCourseAsync(Co, Type, course.ID, true, 1, validMonths: 24)).Ok);
			Assert.True((await svc.SetCourseAsync(Co, Type, course.ID, true, 1, validMonths: 6)).Ok);     // the same link, its validity changed
			Assert.Equal(6, f.Db.TaskTypeCourses.AsNoTracking().Single(c => c.CourseId == course.ID).ValidMonths);

			Assert.Equal(new[] { "minLevel" }, (await svc.SetMinLevelAsync(Co, Type, 0)).Errors.Keys);
			Assert.Equal(new[] { "type" }, (await svc.SetMinLevelAsync(OrchestrationFixture.CompanyB, Type, 2)).Errors.Keys);
			Assert.True((await svc.SetMinLevelAsync(Co, Type, 2)).Ok);
			Assert.Equal((byte?)2, f.Db.TaskTypes.AsNoTracking().Single(t => t.CompanyId == Co && t.Code == Type).MinSkillLevel);
			Assert.Equal(2, (await svc.TypesAsync(Co)).Single(t => t.Code == Type).MinSkillLevel);
		}

		// ---- 3. stages --------------------------------------------------------------------------------------

		private static async Task<(TaskStageService Svc, RecordingEvents Ev)> StagesAsync(OrchestrationFixture f)
		{
			await TypeAsync(f, null);
			var ev = new RecordingEvents();
			var svc = new TaskStageService(f.Db, f.Tasks, ev);
			async Task Add(string code, string ar, string cat, int order, params string[] next)
			{
				var r = await svc.SaveStageAsync(Co, new TaskStageInput { TypeCode = Type, Code = code, NameAr = ar, Category = cat, SortOrder = order, NextCodes = next.ToList() }, 1);
				Assert.True(r.Ok, string.Join(" | ", r.Errors.Values.Select(v => v.En)));
			}
			await Add("received", "استلام", TaskStatuses.New, 10);
			await Add("inspect", "فحص", TaskStatuses.InProgress, 20);
			await Add("repair", "إصلاح", TaskStatuses.InProgress, 30);
			await Add("handback", "تسليم", TaskStatuses.Done, 40);
			// Next stages can only name stages that exist, so the flow is wired after they all exist.
			foreach (var (code, next) in new[] { ("received", new[] { "inspect" }), ("inspect", new[] { "repair", "handback" }), ("repair", new[] { "handback" }) })
			{
				var s = f.Db.TaskTypeStages.AsNoTracking().Single(x => x.Code == code);
				var r = await svc.SaveStageAsync(Co, new TaskStageInput { Id = s.ID, TypeCode = Type, NameAr = s.NameAr, Category = s.Category, SortOrder = s.SortOrder, NextCodes = next.ToList() }, 1);
				Assert.True(r.Ok);
			}
			return (svc, ev);
		}

		[Fact]
		public async Task A_stage_move_follows_the_flow_and_moves_the_status_through_the_one_status_path()
		{
			using var f = new OrchestrationFixture();
			var (svc, ev) = await StagesAsync(f);
			var emp = f.AddEmployee(Co, "tech");
			var task = new TaskItem { CompanyId = Co, Title = "إصلاح جهاز", AssigneeEmployeeId = emp.ID, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = Type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(task); await f.Db.SaveChangesAsync();
			TaskItem Read() => f.Db.TaskItems.AsNoTracking().Single(t => t.ID == task.ID);

			var start = await svc.ForTaskAsync(Co, task.ID);
			Assert.Null(start!.Current);                                       // no stage chosen yet: any stage
			Assert.Equal(4, start.Next.Count);

			Assert.True((await svc.MoveAsync(Co, task.ID, "received", 1)).Ok);
			Assert.Equal(("received", "New"), (Read().StageCode!, Read().Status));
			Assert.Equal(new[] { "inspect" }, (await svc.ForTaskAsync(Co, task.ID))!.Next.Select(s => s.Code));

			Assert.Equal(new[] { "stage" }, (await svc.MoveAsync(Co, task.ID, "handback", 1)).Errors.Keys);   // not next from «استلام»
			Assert.Equal("received", Read().StageCode);

			Assert.True((await svc.MoveAsync(Co, task.ID, "inspect", 1)).Ok);
			Assert.Equal(("inspect", "InProgress"), (Read().StageCode!, Read().Status));
			Assert.NotNull(Read().StartedAt);                                  // the status path stamped the start
			Assert.True((await svc.MoveAsync(Co, task.ID, "handback", 1)).Ok);
			var done = Read();
			Assert.Equal(("handback", "Done", 100), (done.StageCode!, done.Status, done.ProgressPct));
			Assert.NotNull(done.CompletedAt);

			var moves = ev.Recorded.Where(e => e.EventType == TaskEvents.StageChanged).ToList();
			Assert.Equal(3, moves.Count);
			Assert.All(moves, m => Assert.Equal((task.ID, 1), (m.EntityId, m.ActorEmployeeIdOverride ?? 0)));
			Assert.Equal(3, moves.Select(m => m.DedupKey).Distinct().Count());
			BusinessEventTypes.Validate(TaskEvents.StageChanged, CrossBuy.BL.TasksCalendar.TaskCalendarEntityCodes.Task);   // the platform accepts the type
			Assert.True(TimelineEventPresenter.TryPresent(TaskEvents.StageChanged, 1,
				"{\"previousStageName\":\"فحص\",\"newStageName\":\"تسليم\"}", out var p, out var err), err);
			Assert.Contains("فحص → تسليم", p!.DescriptionAr);
		}

		[Fact]
		public async Task A_status_changed_elsewhere_drops_the_stale_stage_and_a_done_task_cannot_jump_to_a_new_stage()
		{
			using var f = new OrchestrationFixture();
			var (svc, _) = await StagesAsync(f);
			var task = new TaskItem { CompanyId = Co, Title = "t", AssigneeEmployeeId = 1, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = Type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(task); await f.Db.SaveChangesAsync();
			Assert.True((await svc.MoveAsync(Co, task.ID, "received", 1)).Ok);

			// The list's status dropdown moves it to Done: «استلام» (New) no longer agrees, so no current stage shows.
			Assert.True((await f.Tasks.ChangeStatusAsync(Co, task.ID, "Done", 1)).ok);
			var state = await svc.ForTaskAsync(Co, task.ID);
			Assert.Null(state!.Current);
			Assert.Equal(new[] { "stage" }, (await svc.MoveAsync(Co, task.ID, "received", 1)).Errors.Keys);   // Done → New is refused up front
			Assert.True((await svc.MoveAsync(Co, task.ID, "repair", 1)).Ok);                                   // reopen into an in-progress stage
			Assert.Equal("InProgress", f.Db.TaskItems.AsNoTracking().Single(t => t.ID == task.ID).Status);
		}

		[Fact]
		public async Task Stage_definitions_are_validated_per_type_and_company_and_a_stage_with_open_work_stays_on()
		{
			using var f = new OrchestrationFixture();
			var (svc, _) = await StagesAsync(f);
			TaskStageInput New(string code, string? nameAr = "س", string cat = "InProgress", params string[] next) =>
				new() { TypeCode = Type, Code = code, NameAr = nameAr, Category = cat, NextCodes = next.ToList() };

			Assert.Equal(new[] { "code" }, (await svc.SaveStageAsync(Co, New("inspect"), 1)).Errors.Keys);        // duplicate in the type
			Assert.Equal(new[] { "code" }, (await svc.SaveStageAsync(Co, New("فحص"), 1)).Errors.Keys);            // not a code
			Assert.Equal(new[] { "nameAr" }, (await svc.SaveStageAsync(Co, New("x1", nameAr: " "), 1)).Errors.Keys);
			Assert.Equal(new[] { "category" }, (await svc.SaveStageAsync(Co, New("x2", cat: "Cancelled"), 1)).Errors.Keys);
			Assert.Equal(new[] { "nextCodes" }, (await svc.SaveStageAsync(Co, New("x3", "س", "InProgress", "nowhere"), 1)).Errors.Keys);
			Assert.Equal(new[] { "nextCodes" }, (await svc.SaveStageAsync(Co, New("x4", "س", "InProgress", "x4"), 1)).Errors.Keys);
			Assert.Equal(new[] { "typeCode" }, (await svc.SaveStageAsync(OrchestrationFixture.CompanyB, New("x5"), 1)).Errors.Keys);
			Assert.Empty(await svc.StagesAsync(OrchestrationFixture.CompanyB, Type));

			var task = new TaskItem { CompanyId = Co, Title = "t", AssigneeEmployeeId = 1, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = Type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(task); await f.Db.SaveChangesAsync();
			Assert.True((await svc.MoveAsync(Co, task.ID, "inspect", 1)).Ok);
			var inspect = f.Db.TaskTypeStages.AsNoTracking().Single(s => s.Code == "inspect");
			var off = new TaskStageInput { Id = inspect.ID, TypeCode = Type, NameAr = inspect.NameAr, Category = inspect.Category, IsActive = false };
			Assert.Equal(new[] { "isActive" }, (await svc.SaveStageAsync(Co, off, 1)).Errors.Keys);
			Assert.Equal(1, (await svc.StagesAsync(Co, Type)).Single(s => s.Code == "inspect").OpenTasks);
			Assert.Equal(4, (await svc.CountsAsync(Co))[Type]);

			// A type with no stages shows no stage card.
			var plain = new TaskItem { CompanyId = Co, Title = "p", AssigneeEmployeeId = 1, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = TaskTypeCatalogue.LabVerify, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(plain); await f.Db.SaveChangesAsync();
			Assert.Null(await svc.ForTaskAsync(Co, plain.ID));
		}
	}
}
