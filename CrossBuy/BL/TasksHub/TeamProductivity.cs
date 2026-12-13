using CrossBuy.Models.Context.Tasks;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// TEAM PRODUCTIVITY  «إنتاجية الفرق»  (Tasks hub, owner's vision: who did what, per team, per week)
	//
	// The per-employee report answers "how much did each person do". This one answers it per GROUP, two ways:
	//   - by WORK AREA: the module of the task's type (Manufacturing, Crm, Accounting, Hr...). Every auto-task
	//     the orchestration rules raise carries a type, so this is where the whole system's work shows up.
	//     A task with no type is "General".
	//   - by TEAM: the TaskTeams a company defines. A task that BELONGS to a team (AssigneeTeamId) counts
	//     for that team only, whoever holds it now. A task with no team counts for the teams of the person
	//     holding it. One person can sit in several teams; a team's task must not show up in all of them.
	//
	// The numbers, over a period [from, to]:
	//   Done       - completed in the period AND counted for productivity (a not-work close is excluded).
	//   PrevDone   - the same for the equally long period just before, so a week reads against last week.
	//   OnTimePct  - of the Done tasks that HAD a deadline, the share finished on or before it (null: none had one).
	//   AvgHours   - mean hours from start (or creation) to completion, over Done tasks that were OPEN for a while:
	//                a WorkDone task is recorded already finished, so its zero duration says nothing about speed
	//                (null when only WorkDone tasks were done).
	//   Open / Overdue / Unclaimed - a snapshot NOW of tasks not yet done; Unclaimed = nobody holds it (the queue).
	//   Claimed / AutoHanded - queue tasks a member TOOK in the period (Task.Claimed) versus tasks the queue
	//                sweep had to HAND OUT after a day with no taker (Task.Assigned, assignMode QueueTimeout*).
	//                A team that claims its own work shows high Claimed; one that waits shows high AutoHanded.
	// Pure: the service hands in rows already narrowed by the task read authorizer, so a total can never
	// include work the reader may not see.
	// =============================================================================================
	public sealed record TeamProductivityTask(
		string? TaskTypeCode, int AssigneeEmployeeId, int? AssigneeTeamId, string Status,
		DateTime? DueDate, DateTime CreatedAt, DateTime? StartedAt, DateTime? CompletedAt, bool? CountsForProductivity,
		string? Origin = null, DateTime? ClaimedAt = null, DateTime? AutoHandedAt = null);

	public sealed class TeamProductivityRow
	{
		public string Key { get; init; } = "";
		public string NameAr { get; init; } = "";
		public string NameEn { get; init; } = "";
		public int Members { get; init; }
		public int Done { get; set; }
		public int PrevDone { get; set; }
		public int? OnTimePct { get; set; }
		public decimal? AvgHours { get; set; }
		public int Open { get; set; }
		public int Overdue { get; set; }
		public int Unclaimed { get; set; }
		public int Claimed { get; set; }
		public int AutoHanded { get; set; }
		public int DeltaDone => Done - PrevDone;
	}

	public sealed record TeamProductivityTeam(int Id, string NameAr, string? NameEn, IReadOnlyCollection<int> MemberIds);

	public static class TeamProductivity
	{
		public const string GeneralArea = "General";

		/// The area names a module code shows as. An unknown module shows its code.
		public static (string Ar, string En) AreaName(string module) => module switch
		{
			"Accounting" => ("المحاسبة", "Accounting"),
			"Sales" => ("المبيعات", "Sales"),
			"Purchasing" => ("المشتريات", "Purchasing"),
			"Inventory" => ("المخازن", "Inventory"),
			"Manufacturing" => ("التصنيع", "Manufacturing"),
			"Crm" => ("إدارة العملاء", "CRM"),
			"Hr" => ("الموارد البشرية", "HR"),
			"Hospital" => ("المستشفى", "Hospital"),
			"Pos" => ("نقاط البيع والمطبخ", "POS & kitchen"),
			"Projects" => ("المشاريع", "Projects"),
			"Construction" => ("المقاولات", "Construction"),
			GeneralArea => ("مهام عامة", "General tasks"),
			_ => (module, module),
		};

		public static List<TeamProductivityRow> ByArea(IEnumerable<TeamProductivityTask> tasks,
			Func<string?, string?> moduleOf, DateTime from, DateTime to, DateTime now)
		{
			var groups = tasks.GroupBy(t => moduleOf(t.TaskTypeCode) is { Length: > 0 } m ? m : GeneralArea);
			var rows = new List<TeamProductivityRow>();
			foreach (var g in groups)
			{
				var (ar, en) = AreaName(g.Key);
				var row = new TeamProductivityRow { Key = g.Key, NameAr = ar, NameEn = en };
				Fill(row, g, from, to, now);
				rows.Add(row);
			}
			return Order(rows);
		}

		public static List<TeamProductivityRow> ByTeam(IEnumerable<TeamProductivityTask> tasks,
			IEnumerable<TeamProductivityTeam> teams, DateTime from, DateTime to, DateTime now)
		{
			var all = tasks as IReadOnlyCollection<TeamProductivityTask> ?? tasks.ToList();
			var rows = new List<TeamProductivityRow>();
			foreach (var team in teams)
			{
				var members = team.MemberIds.ToHashSet();
				var mine = all.Where(t => t.AssigneeTeamId == team.Id
					|| (t.AssigneeTeamId == null && t.AssigneeEmployeeId > 0 && members.Contains(t.AssigneeEmployeeId)));
				var row = new TeamProductivityRow
				{
					Key = "team:" + team.Id, NameAr = team.NameAr,
					NameEn = string.IsNullOrWhiteSpace(team.NameEn) ? team.NameAr : team.NameEn!,
					Members = members.Count,
				};
				Fill(row, mine, from, to, now);
				rows.Add(row);
			}
			return Order(rows);
		}

		/// The comparison period: as long as [from, to], ending the day before from.
		public static (DateTime From, DateTime To) PreviousPeriod(DateTime from, DateTime to)
		{
			int days = (int)(to.Date - from.Date).TotalDays + 1;
			return (from.Date.AddDays(-days), from.Date.AddDays(-1));
		}

		private static void Fill(TeamProductivityRow row, IEnumerable<TeamProductivityTask> tasks, DateTime from, DateTime to, DateTime now)
		{
			var (pf, pt) = PreviousPeriod(from, to);
			var done = new List<TeamProductivityTask>();
			foreach (var t in tasks)
			{
				bool isDone = t.Status == TaskStatuses.Done;
				bool counted = t.CountsForProductivity != false;
				if (isDone && counted && t.CompletedAt is DateTime c)
				{
					if (In(c, from, to)) done.Add(t);
					else if (In(c, pf, pt)) row.PrevDone++;
				}
				if (t.ClaimedAt is DateTime ca && In(ca, from, to)) row.Claimed++;
				if (t.AutoHandedAt is DateTime ha && In(ha, from, to)) row.AutoHanded++;
				if (!isDone)
				{
					row.Open++;
					if (TaskStatuses.IsOverdue(t.DueDate, t.Status, now)) row.Overdue++;
					if (t.AssigneeEmployeeId <= 0) row.Unclaimed++;
				}
			}
			row.Done = done.Count;
			var withDue = done.Where(t => t.DueDate != null).ToList();
			row.OnTimePct = withDue.Count == 0 ? null
				: (int)Math.Round(100m * withDue.Count(t => t.CompletedAt!.Value.Date <= t.DueDate!.Value.Date) / withDue.Count, MidpointRounding.AwayFromZero);
			var timed = done.Where(t => t.Origin != TaskOrigins.WorkDone).ToList();
			row.AvgHours = timed.Count == 0 ? null
				: Math.Round((decimal)timed.Average(t => Math.Max(0, (t.CompletedAt!.Value - (t.StartedAt ?? t.CreatedAt)).TotalHours)), 1, MidpointRounding.AwayFromZero);
		}

		private static bool In(DateTime at, DateTime from, DateTime to) => at >= from.Date && at < to.Date.AddDays(1);

		// Most work first; an idle group with a backlog still shows, below the busy ones.
		private static List<TeamProductivityRow> Order(List<TeamProductivityRow> rows) =>
			rows.Where(r => r.Done + r.PrevDone + r.Open > 0 || r.Key.StartsWith("team:"))
				.OrderByDescending(r => r.Done).ThenByDescending(r => r.Open).ThenBy(r => r.NameEn).ToList();
	}
}
