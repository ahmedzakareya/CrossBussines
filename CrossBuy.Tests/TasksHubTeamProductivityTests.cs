using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Xunit;

namespace CrossBuy.Tests
{
	// «إنتاجية الفرق»: the weekly per-area / per-team numbers are counted exactly as the report header promises.
	public class TasksHubTeamProductivityTests
	{
		private static readonly DateTime From = new(2026, 12, 5), To = new(2026, 12, 11);
		private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0);

		private static string? Module(string? code) => code switch
		{
			"Manufacturing.WorkOrderProduction" => "Manufacturing",
			"Crm.Ticket" => "Crm",
			_ => null,
		};

		private static TeamProductivityTask Done(string? type, int who, DateTime created, DateTime completed, DateTime? due = null, bool? counts = null, int? team = null) =>
			new(type, who, team, TaskStatuses.Done, due, created, null, completed, counts);

		private static TeamProductivityTask Open(string? type, int who, DateTime? due = null, int? team = null) =>
			new(type, who, team, TaskStatuses.New, due, new DateTime(2026, 12, 1), null, null, null);

		[Fact]
		public void The_previous_period_is_the_same_length_and_ends_the_day_before()
		{
			Assert.Equal((new DateTime(2026, 11, 28), new DateTime(2026, 12, 4)), TeamProductivity.PreviousPeriod(From, To));
		}

		[Fact]
		public void Areas_count_done_against_last_week_on_time_avg_hours_and_the_open_snapshot()
		{
			const string wo = "Manufacturing.WorkOrderProduction", tk = "Crm.Ticket";
			var tasks = new[]
			{
				Done(tk, 5, new DateTime(2026, 12, 6, 8, 0, 0), new DateTime(2026, 12, 6, 12, 0, 0), due: new DateTime(2026, 12, 7)),   // on time, 4h
				Done(tk, 5, new DateTime(2026, 12, 8, 8, 0, 0), new DateTime(2026, 12, 10, 8, 0, 0), due: new DateTime(2026, 12, 9)),   // late, 48h
				Done(tk, 6, new DateTime(2026, 12, 9), new DateTime(2026, 12, 11, 23, 0, 0)),                                         // no deadline, last day counts
				Done(tk, 6, new DateTime(2026, 12, 9), new DateTime(2026, 12, 10), counts: false),                                    // not-work close: excluded
				Done(tk, 5, new DateTime(2026, 11, 29), new DateTime(2026, 12, 1)),                                                   // previous period
				Done(tk, 5, new DateTime(2026, 11, 1), new DateTime(2026, 11, 20)),                                                   // older: neither
				Open(tk, 0, due: new DateTime(2026, 12, 10)),                                                                          // queue, overdue
				Open(wo, 7, due: new DateTime(2026, 12, 20)),
				Open(null, 7),
			};

			var rows = TeamProductivity.ByArea(tasks, Module, From, To, Now);
			Assert.Equal(new[] { "Crm", "General", "Manufacturing" }, rows.Select(r => r.Key));

			var crm = rows[0];
			Assert.Equal(("إدارة العملاء", "CRM"), (crm.NameAr, crm.NameEn));
			Assert.Equal((3, 1, 2), (crm.Done, crm.PrevDone, crm.DeltaDone));
			Assert.Equal(50, crm.OnTimePct);                       // 1 of the 2 that had a deadline
			Assert.Equal(1, crm.Open);
			Assert.Equal(1, crm.Overdue);
			Assert.Equal(1, crm.Unclaimed);

			var mfg = rows.Single(r => r.Key == "Manufacturing");
			Assert.Equal((0, null, null, 1, 0, 0), (mfg.Done, mfg.OnTimePct, mfg.AvgHours, mfg.Open, mfg.Overdue, mfg.Unclaimed));
			Assert.Equal("General tasks", rows.Single(r => r.Key == TeamProductivity.GeneralArea).NameEn);
		}

		[Fact]
		public void Average_hours_measure_start_or_creation_to_completion()
		{
			var t1 = new TeamProductivityTask("Crm.Ticket", 5, null, TaskStatuses.Done, null,
				new DateTime(2026, 12, 6, 8, 0, 0), new DateTime(2026, 12, 6, 10, 0, 0), new DateTime(2026, 12, 6, 13, 0, 0), null);   // 3h from start
			var t2 = Done("Crm.Ticket", 5, new DateTime(2026, 12, 7, 8, 0, 0), new DateTime(2026, 12, 7, 12, 0, 0));                 // 4h from creation
			Assert.Equal(3.5m, TeamProductivity.ByArea(new[] { t1, t2 }, Module, From, To, Now).Single().AvgHours);
		}

		[Fact]
		public void Work_recorded_already_done_counts_as_done_but_not_in_the_average_time()
		{
			var instant = Done("Crm.Ticket", 5, new DateTime(2026, 12, 7, 9, 0, 0), new DateTime(2026, 12, 7, 9, 0, 0)) with { Origin = TaskOrigins.WorkDone };
			var row = TeamProductivity.ByArea(new[] { instant }, Module, From, To, Now).Single();
			Assert.Equal((1, (decimal?)null), (row.Done, row.AvgHours));

			var timed = Done("Crm.Ticket", 5, new DateTime(2026, 12, 7, 8, 0, 0), new DateTime(2026, 12, 7, 10, 0, 0));
			Assert.Equal(2m, TeamProductivity.ByArea(new[] { instant, timed }, Module, From, To, Now).Single().AvgHours);
		}

		[Fact]
		public void A_team_owns_its_members_work_and_its_unclaimed_queue_and_shows_even_when_idle()
		{
			var teams = new[]
			{
				new TeamProductivityTeam(2, "فريق الاستقبال", "Reception", new[] { 5, 6 }),
				new TeamProductivityTeam(3, "فريق خامل", null, new[] { 9 }),
			};
			var tasks = new[]
			{
				Done("Crm.Ticket", 5, new DateTime(2026, 12, 6), new DateTime(2026, 12, 7)),
				Done("Crm.Ticket", 8, new DateTime(2026, 12, 6), new DateTime(2026, 12, 7)),        // not a member
				Open("Crm.Ticket", 0, team: 2),                                                    // the team's queue
				Open("Crm.Ticket", 0, team: 4),                                                    // another team's queue
				Open("Crm.Ticket", 6, team: 4),                                                    // team 4's task: not here, even held by a member
				Open("Crm.Ticket", 9, team: 2),                                                    // team 2's task held by an outsider: here
			};
			var rows = TeamProductivity.ByTeam(tasks, teams, From, To, Now);
			Assert.Equal(2, rows.Count);
			var r = rows[0];
			Assert.Equal(("team:2", 2, 1, 2, 1), (r.Key, r.Members, r.Done, r.Open, r.Unclaimed));
			Assert.Equal(0, rows[1].Open);   // member 9's team-2 task is team 2's, not the idle team's
			Assert.Equal(("فريق خامل", "فريق خامل", 0, 0), (rows[1].NameAr, rows[1].NameEn, rows[1].Done, rows[1].Open));
		}

		[Fact]
		public void A_team_shows_what_its_members_claimed_and_what_the_sweep_had_to_hand_out_in_the_period()
		{
			var teams = new[] { new TeamProductivityTeam(2, "فريق", "Team", new[] { 5, 6 }) };
			var inside = new DateTime(2026, 12, 8, 9, 0, 0);
			var before = From.AddDays(-2);
			var tasks = new[]
			{
				new TeamProductivityTask("Crm.Ticket", 5, 2, TaskStatuses.New, null, before, null, null, null, ClaimedAt: inside),
				new TeamProductivityTask("Crm.Ticket", 6, 2, TaskStatuses.New, null, before, null, null, null, ClaimedAt: before),       // claimed earlier
				new TeamProductivityTask("Crm.Ticket", 6, 2, TaskStatuses.New, null, before, null, null, null, AutoHandedAt: inside),
			};
			var r = TeamProductivity.ByTeam(tasks, teams, From, To, Now).Single();
			Assert.Equal((1, 1), (r.Claimed, r.AutoHanded));
		}
	}
}
