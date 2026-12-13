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
	// Tasks hub §10.10: SKILL-BASED ROUTING. Who fits a task type (experience, a linked course, the manager's word; the
	// appraisal only breaks ties), whom the «حسب المهارة» mode picks, and that every path uses that one rule: a manual
	// hand-to-team, and a task the system raises straight into a team.
	public class TasksHubSkillTests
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

		private static async Task<TaskTeam> TeamAsync(OrchestrationFixture f, string mode, params int[] members)
		{
			var team = new TaskTeam { CompanyId = Co, NameAr = "المختبر", NameEn = "Lab", AutoAssignMode = mode, CreatedAt = DateTime.UtcNow };
			f.Db.TaskTeams.Add(team);
			await f.Db.SaveChangesAsync();
			foreach (var m in members) f.Db.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = Co, TeamId = team.ID, EmployeeId = m, CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();
			return team;
		}

		private static async Task TypeAsync(OrchestrationFixture f, string code, int? teamId)
		{
			f.Db.TaskTypes.Add(new TaskType { CompanyId = Co, Code = code, NameAr = "نتيجة مختبر", NameEn = "Lab result", Module = "Lab", DefaultTeamId = teamId, CreatedAt = DateTime.UtcNow });
			await f.Db.SaveChangesAsync();
		}

		/// n finished tasks of the type for a person; `late` of them finished after their due time.
		private static void Done(OrchestrationFixture f, int emp, int n, int late = 0, string type = Type)
		{
			for (int i = 0; i < n; i++)
			{
				var due = DateTime.Now.Date.AddDays(-10 - i).AddHours(23).AddMinutes(59);
				var done = i < late ? due.AddDays(2) : due.AddHours(-5);
				f.Db.TaskItems.Add(new TaskItem { CompanyId = Co, Title = "done", AssigneeEmployeeId = emp, CreatedByEmployeeId = 0, Status = "Done",
					TaskTypeCode = type, DueDate = due, CompletedAt = done.ToUniversalTime(), CreatedAt = DateTime.UtcNow.AddDays(-20) });
			}
		}

		private static void Open(OrchestrationFixture f, int emp, int n)
		{
			for (int i = 0; i < n; i++)
				f.Db.TaskItems.Add(new TaskItem { CompanyId = Co, Title = "open", AssigneeEmployeeId = emp, CreatedByEmployeeId = 0, Status = "New", CreatedAt = DateTime.UtcNow });
		}

		private static void Mark(OrchestrationFixture f, int emp, string stance) =>
			f.Db.TaskSkills.Add(new TaskSkill { CompanyId = Co, EmployeeId = emp, TaskTypeCode = Type, Stance = stance, SetByEmployeeId = 1, SetAt = DateTime.UtcNow });

		[Fact]
		public async Task Fit_reads_experience_courses_and_the_managers_word_and_the_appraisal_never_qualifies()
		{
			using var f = new OrchestrationFixture();
			var veteran = f.AddEmployee(Co, "veteran"); var trained = f.AddEmployee(Co, "trained"); var marked = f.AddEmployee(Co, "marked");
			var banned = f.AddEmployee(Co, "banned"); var rated = f.AddEmployee(Co, "rated");
			await TypeAsync(f, Type, null);
			Done(f, veteran.ID, 4, late: 1);
			Done(f, banned.ID, 9);
			Done(f, rated.ID, 3, type: TaskTypeCatalogue.LabVerify);     // another type's work does not count here
			var course = new TrainingCourse { CompanyID = Co, Code = "LAB-1", Title = "سلامة المختبر", IsActive = true };
			f.Db.TrainingCourses.Add(course);
			await f.Db.SaveChangesAsync();
			f.Db.TaskTypeCourses.Add(new TaskTypeCourse { CompanyId = Co, TaskTypeCode = Type, CourseId = course.ID, CreatedByEmployeeId = 1, CreatedAt = DateTime.UtcNow });
			f.Db.TrainingEnrollments.AddRange(
				new TrainingEnrollment { CompanyID = Co, CourseId = course.ID, EmployeeID = trained.ID, Status = "Completed" },
				new TrainingEnrollment { CompanyID = Co, CourseId = course.ID, EmployeeID = rated.ID, Status = "Planned" });   // planned is not completed
			f.Db.Appraisals.Add(new Appraisal { CompanyID = Co, CycleId = 1, TemplateId = 1, EmployeeID = rated.ID, ManagerEmployeeID = 1, Status = 1, TotalScore = 97 });
			Mark(f, marked.ID, TaskSkillStances.Qualified);
			Mark(f, banned.ID, TaskSkillStances.Excluded);
			await f.Db.SaveChangesAsync();

			var fit = await TaskSkillRouting.FitAsync(f.Db, Co, Type, new[] { veteran.ID, trained.ID, marked.ID, banned.ID, rated.ID });

			Assert.Equal((4, 3, 75, true), (fit[veteran.ID].Done, fit[veteran.ID].OnTime, fit[veteran.ID].OnTimePct!.Value, fit[veteran.ID].Qualified));
			Assert.Equal(("سلامة المختبر", true), (fit[trained.ID].CourseTitle, fit[trained.ID].Qualified));
			Assert.True(fit[marked.ID].Qualified);
			Assert.Equal((9, false, 0.0), (fit[banned.ID].Done, fit[banned.ID].Qualified, fit[banned.ID].Score));   // the word beats nine finished tasks
			Assert.Equal((0, (decimal?)97, false), (fit[rated.ID].Done, fit[rated.ID].Appraisal, fit[rated.ID].Qualified));
			Assert.True(fit[veteran.ID].Score > fit[trained.ID].Score);
		}

		[Fact]
		public async Task The_skill_pick_prefers_the_qualified_then_the_least_busy_then_experience_and_never_an_excluded_member()
		{
			using var f = new OrchestrationFixture();
			var a = f.AddEmployee(Co, "a"); var b = f.AddEmployee(Co, "b"); var c = f.AddEmployee(Co, "c"); var d = f.AddEmployee(Co, "d");
			await TypeAsync(f, Type, null);
			var members = new[] { a.ID, b.ID, c.ID, d.ID }.OrderBy(x => x).ToList();
			Done(f, a.ID, 4); Done(f, d.ID, 1); Done(f, c.ID, 20);
			Mark(f, c.ID, TaskSkillStances.Excluded);
			Open(f, a.ID, 1); Open(f, d.ID, 1);                     // b (no record) is the least busy of all
			await f.Db.SaveChangesAsync();
			Task<int?> Pick(string? type = Type, Func<int, bool>? online = null) => TaskSkillRouting.PickAsync(f.Db, Co, type, members, online ?? (_ => false));

			Assert.Equal(a.ID, await Pick());                      // qualified a and d tie on load; a has more experience; idle b is not qualified
			Open(f, a.ID, 1); await f.Db.SaveChangesAsync();
			Assert.Equal(d.ID, await Pick());                      // now d is the less busy of the qualified
			Assert.Equal(a.ID, await Pick(online: id => id == a.ID));   // online first among the qualified
			Assert.Equal(b.ID, await Pick(type: null));            // no type: plain least load
			Mark(f, a.ID, TaskSkillStances.Excluded); Mark(f, d.ID, TaskSkillStances.Excluded); await f.Db.SaveChangesAsync();
			Assert.Equal(b.ID, await Pick());                      // nobody qualified is left: someone not excluded starts the record
			Mark(f, b.ID, TaskSkillStances.Excluded); await f.Db.SaveChangesAsync();
			Assert.Null(await Pick());                             // everyone excluded: nobody is guessed
		}

		[Fact]
		public async Task Hand_to_team_in_skill_mode_routes_by_the_tasks_type_and_records_the_mode()
		{
			using var f = new OrchestrationFixture();
			var expert = f.AddEmployee(Co, "expert"); var idle = f.AddEmployee(Co, "idle");
			await TypeAsync(f, Type, null);
			var team = await TeamAsync(f, TaskTeamAssignModes.Skill, expert.ID, idle.ID);
			Done(f, expert.ID, 3); Open(f, expert.ID, 2);
			var task = new TaskItem { CompanyId = Co, Title = "نتيجة تحليل", AssigneeEmployeeId = 0, CreatedByEmployeeId = 0, Status = "New", TaskTypeCode = Type, CreatedAt = DateTime.UtcNow };
			f.Db.TaskItems.Add(task);
			await f.Db.SaveChangesAsync();
			var ev = new RecordingEvents();

			var r = await new TaskAssignmentService(f.Db, ev, null, _ => false).AssignToTeamAsync(Co, task.ID, team.ID, actorEmployeeId: 1);

			Assert.Equal((true, expert.ID, TaskTeamAssignModes.Skill), (r.Ok, r.AssigneeEmployeeId, r.Mode));   // busier, but the only one who fits
			Assert.Equal(expert.ID, f.Db.TaskItems.AsNoTracking().Single(t => t.ID == task.ID).AssigneeEmployeeId);
			Assert.Contains(ev.Recorded, e => e.EventType == TaskEvents.Assigned);
		}

		[Fact]
		public async Task A_system_task_raised_into_a_skill_team_goes_straight_to_the_best_fit_and_a_queue_team_still_queues()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new TaskRecurrenceRule() });
			var expert = f.AddEmployee(Co, "expert"); var idle = f.AddEmployee(Co, "idle");
			var skillTeam = await TeamAsync(f, TaskTeamAssignModes.Skill, expert.ID, idle.ID);
			var queueTeam = await TeamAsync(f, TaskTeamAssignModes.None, expert.ID, idle.ID);
			await TypeAsync(f, Type, skillTeam.ID);
			await TypeAsync(f, TaskTypeCatalogue.LabVerify, queueTeam.ID);
			Done(f, expert.ID, 2);
			Done(f, expert.ID, 2, type: TaskTypeCatalogue.LabVerify);
			var start = new DateTime(2026, 12, 1);
			f.Db.TaskRecurrences.AddRange(
				new TaskRecurrence { CompanyId = Co, Title = "مراجعة النتائج", TaskTypeCode = Type, Frequency = "Daily", IntervalCount = 1, StartDate = start, IsActive = true, CreatedAt = start },
				new TaskRecurrence { CompanyId = Co, Title = "اعتماد النتائج", TaskTypeCode = TaskTypeCatalogue.LabVerify, Frequency = "Daily", IntervalCount = 1, StartDate = start, IsActive = true, CreatedAt = start });
			await f.Db.SaveChangesAsync();

			Assert.Equal(2, (await TaskRecurrenceReconcile.RunAsync(f.Db, f.Orchestration, Co, () => new DateTime(2026, 12, 13, 10, 0, 0))).Raised);

			var raised = f.TasksFor(Co).Where(t => t.EntityType == EntityRegistry.TaskRecurrence).ToList();
			var routed = raised.Single(t => t.TaskTypeCode == Type);
			var queued = raised.Single(t => t.TaskTypeCode == TaskTypeCatalogue.LabVerify);
			Assert.Equal((expert.ID, (int?)skillTeam.ID), (routed.AssigneeEmployeeId, routed.AssigneeTeamId));
			Assert.Equal((0, (int?)queueTeam.ID), (queued.AssigneeEmployeeId, queued.AssigneeTeamId));
		}

		[Fact]
		public async Task The_managers_word_and_course_links_are_validated_against_the_same_company()
		{
			using var f = new OrchestrationFixture();
			var person = f.AddEmployee(Co, "person");
			var foreign = f.AddEmployee(OrchestrationFixture.CompanyB, "foreign");
			await TypeAsync(f, Type, null);
			var course = new TrainingCourse { CompanyID = Co, Code = "C1", Title = "دورة", IsActive = true };
			f.Db.TrainingCourses.Add(course);
			await f.Db.SaveChangesAsync();
			var svc = new TaskSkillService(f.Db);

			Assert.Equal(new[] { "employeeId" }, (await svc.SetStanceAsync(Co, Type, foreign.ID, TaskSkillStances.Qualified, null, 1)).Errors.Keys);
			Assert.Equal(new[] { "type" }, (await svc.SetStanceAsync(Co, "No.Such", person.ID, TaskSkillStances.Qualified, null, 1)).Errors.Keys);
			Assert.Equal(new[] { "stance" }, (await svc.SetStanceAsync(Co, Type, person.ID, "Maybe", null, 1)).Errors.Keys);
			Assert.Equal(new[] { "note" }, (await svc.SetStanceAsync(Co, Type, person.ID, TaskSkillStances.Qualified, new string('x', 301), 1)).Errors.Keys);
			Assert.Equal(new[] { "type" }, (await svc.SetStanceAsync(OrchestrationFixture.CompanyB, Type, person.ID, TaskSkillStances.Qualified, null, 1)).Errors.Keys);

			Assert.True((await svc.SetStanceAsync(Co, Type, person.ID, TaskSkillStances.Qualified, " يعرف الجهاز ", 1)).Ok);
			Assert.True((await svc.SetStanceAsync(Co, Type, person.ID, TaskSkillStances.Excluded, null, 1)).Ok);   // the same row, changed
			Assert.Equal((TaskSkillStances.Excluded, (string?)null), f.Db.TaskSkills.AsNoTracking().Select(s => new { s.Stance, s.Note }).AsEnumerable().Select(s => (s.Stance, s.Note)).Single());
			Assert.True((await svc.SetStanceAsync(Co, Type, person.ID, null, null, 1)).Ok);
			Assert.Equal(0, f.Db.TaskSkills.Count());

			Assert.Equal(new[] { "courseId" }, (await svc.SetCourseAsync(Co, Type, 999999, true, 1)).Errors.Keys);
			Assert.True((await svc.SetCourseAsync(Co, Type, course.ID, true, 1)).Ok);
			Assert.True((await svc.SetCourseAsync(Co, Type, course.ID, true, 1)).Ok);    // twice: one link
			Assert.Equal(1, f.Db.TaskTypeCourses.Count());
			Assert.True((await svc.CoursesAsync(Co, Type)).Single(c => c.CourseId == course.ID).Linked);
			Assert.True((await svc.SetCourseAsync(Co, Type, course.ID, false, 1)).Ok);
			Assert.Equal(0, f.Db.TaskTypeCourses.Count());
		}
	}
}
