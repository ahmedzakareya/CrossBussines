using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub step 5: the read rows the AI tab phrases. Authority is the task read authorizer, once.
	public class TasksHubReadRowsTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

		/// Sees only the tasks assigned to one employee - enough to prove both row sets obey it.
		private sealed class OnlyAssigneeAuthorizer : ITaskReadAuthorizer
		{
			private readonly int _employee; private readonly int _company;
			public OnlyAssigneeAuthorizer(int employee, int company = Co) { _employee = employee; _company = company; }
			public Task<TaskReadAuthorization?> ForListAsync(CancellationToken cancellationToken = default) =>
				Task.FromResult<TaskReadAuthorization?>(new TaskReadAuthorization
				{
					Context = BusinessContext.ForSystem(_company), Scope = AccessScope.Own(_company), CallerEmployeeId = _employee,
				});
			public Task<IQueryable<TaskItem>> ApplyAsync(IQueryable<TaskItem> source, TaskReadAuthorization authorization, CancellationToken cancellationToken = default) =>
				Task.FromResult(source.Where(t => t.AssigneeEmployeeId == _employee));
		}

		private static TaskHubReadService Service(OrchestrationFixture f, int visibleEmployee, int company = Co) =>
			new(f.Db, new OnlyAssigneeAuthorizer(visibleEmployee, company), new TaskDurationStats(f.Db), new EntityRegistry(f.Db), () => Now);

		private static TaskItem AddTask(OrchestrationFixture f, int assignee, string title, string status, DateTime created,
			DateTime? started = null, DateTime? completed = null, string? entityType = null, int? entityId = null, int? team = null, string? type = null)
		{
			var t = new TaskItem
			{
				CompanyId = Co, Title = title, TitleEn = title + " (en)", AssigneeEmployeeId = assignee, Status = status, Priority = "Normal",
				CreatedAt = created, StartedAt = started, CompletedAt = completed, EntityType = entityType, EntityId = entityId,
				AssigneeTeamId = team, TaskTypeCode = type, Origin = TaskOrigins.WorkDone, ActualHours = 0m,
			};
			f.Db.TaskItems.Add(t); f.Db.SaveChanges();
			return t;
		}

		private static void AddEvent(OrchestrationFixture f, string entityType, int entityId, string eventType, int actor, DateTime at)
		{
			f.Db.BusinessEvents.Add(new BusinessEvent
			{
				EventUid = Guid.NewGuid(), CompanyID = Co, EntityType = entityType, EntityId = entityId, EventType = eventType,
				ActorEmployeeId = actor, PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, CreatedAt = at,
			});
			f.Db.SaveChanges();
		}

		[Fact]
		public async Task Work_rows_are_the_visible_tasks_only_with_both_name_halves_measured_from_their_own_times()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "me");
			var other = f.AddEmployee(Co, "other");
			var team = new TaskTeam { CompanyId = Co, NameAr = "الصيدلية", NameEn = "Pharmacy", IsActive = true, CreatedAt = Now };
			f.Db.TaskTeams.Add(team); f.Db.SaveChanges();

			var done = AddTask(f, me.ID, "كشف طبي: زيارة #900", TaskStatuses.Done, Now.AddDays(-2), Now.AddDays(-2), Now.AddDays(-2).AddMinutes(20),
				EntityRegistry.HospitalEncounter, 900, team.ID, TaskTypeCatalogue.HospitalConsultation);
			var open = AddTask(f, me.ID, "مهمة مفتوحة", TaskStatuses.New, Now.AddDays(-90));              // open: always current work
			AddTask(f, other.ID, "مهمة غيري", TaskStatuses.New, Now.AddDays(-1));                          // not visible
			AddTask(f, me.ID, "مهمة قديمة منتهية", TaskStatuses.Done, Now.AddDays(-80), null, Now.AddDays(-79)); // outside the window

			var env = await Service(f, me.ID).WorkAsync(new AskScope { CompanyId = Co }, null, null);

			Assert.Equal(new[] { open.ID, done.ID }, env.Rows.Select(r => r.TaskId).ToArray());   // open first
			Assert.Equal(Now.AddDays(-30), env.ServedFrom);
			Assert.Equal(Now, env.ServedTo);
			Assert.False(env.WindowClamped);
			Assert.False(env.Truncated);
			Assert.Equal("ExcludingHold", env.DurationBasis);

			var d = env.Rows.Single(r => r.TaskId == done.ID);
			Assert.Equal(20, d.ElapsedMinutes);
			Assert.Equal(me.FullName, d.AssigneeNameAr);
			Assert.Equal(me.FullNameEn, d.AssigneeNameEn);
			Assert.Equal("الصيدلية", d.TeamNameAr);
			Assert.Equal("Pharmacy", d.TeamNameEn);
			Assert.Equal(TaskOrigins.WorkDone, d.Origin);
			Assert.Equal(EntityRegistry.HospitalEncounter, d.SourceType);
			Assert.Equal("زيارة #900", d.SourceLabelAr);
			Assert.Equal("Visit #900", d.SourceLabelEn);
			Assert.Equal("Hospital", d.Module);
			Assert.Equal(TaskBaselines.None, d.Baseline);                                              // one sample is not a baseline
		}

		[Fact]
		public async Task The_window_is_clamped_to_a_year_and_says_so_and_a_foreign_company_reads_nothing()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "me");
			AddTask(f, me.ID, "x", TaskStatuses.New, Now.AddDays(-1));

			var env = await Service(f, me.ID).WorkAsync(new AskScope { CompanyId = Co }, Now.AddDays(-500), Now);
			Assert.True(env.WindowClamped);
			Assert.Equal(Now.AddDays(-366), env.ServedFrom);

			var reversed = TaskHubReadService.Window(Now, Now.AddDays(-3), Now);
			Assert.Equal(Now.AddDays(-3), reversed.From);

			// The scope names another company than the caller's context: nothing, not a cross-tenant read.
			var foreign = await Service(f, me.ID).WorkAsync(new AskScope { CompanyId = OrchestrationFixture.CompanyB }, null, null);
			Assert.Empty(foreign.Rows);
			Assert.Empty((await Service(f, me.ID).ActivityAsync(new AskScope { CompanyId = OrchestrationFixture.CompanyB }, null, null)).Rows);
		}

		[Fact]
		public async Task Activity_counts_who_did_what_on_visible_work_and_its_source_records_only()
		{
			using var f = new OrchestrationFixture();
			var me = f.AddEmployee(Co, "me");
			var other = f.AddEmployee(Co, "other");
			var mine = AddTask(f, me.ID, "صرف وصفة: RX-77", TaskStatuses.Done, Now.AddDays(-1), null, Now.AddDays(-1), EntityRegistry.HospitalDispense, 77);
			var theirs = AddTask(f, other.ID, "مهمة غيري", TaskStatuses.New, Now.AddDays(-1));

			var day = Now.AddDays(-1).Date.AddHours(9);
			AddEvent(f, EntityRegistry.HospitalDispense, 77, HospitalWorkEvents.Dispensed, me.ID, day);
			AddEvent(f, EntityRegistry.HospitalDispense, 77, HospitalWorkEvents.Dispensed, me.ID, day.AddHours(2));   // same day -> counted
			AddEvent(f, EntityRegistry.HospitalDispense, 78, HospitalWorkEvents.Dispensed, me.ID, day);               // no visible task points at it
			AddEvent(f, EntityRegistry.Task, mine.ID, "Task.Completed", me.ID, day);
			AddEvent(f, EntityRegistry.Task, theirs.ID, "Task.Completed", other.ID, day);                            // not visible
			AddEvent(f, EntityRegistry.HospitalDispense, 77, HospitalWorkEvents.Returned, other.ID, Now.AddDays(-60)); // outside the window

			var env = await Service(f, me.ID).ActivityAsync(new AskScope { CompanyId = Co }, null, null);

			Assert.Equal(2, env.Rows.Count);
			var dispensed = env.Rows.Single(r => r.EventType == HospitalWorkEvents.Dispensed);
			Assert.Equal(2, dispensed.Count);
			Assert.Equal(day.Date, dispensed.Day);
			Assert.Equal("صرف وصفة", dispensed.EventLabelAr);
			Assert.Equal("وصفة صيدلية #77", dispensed.SubjectLabelAr);
			Assert.Equal(me.FullName, dispensed.ActorNameAr);
			Assert.Null(dispensed.Quantity);
			var completed = env.Rows.Single(r => r.EventType == "Task.Completed");
			Assert.Equal("صرف وصفة: RX-77", completed.SubjectLabelAr);
			Assert.Equal("Completed", completed.EventLabelEn);
		}
	}
}
