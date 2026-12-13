using CrossBuy.Models.Context.Tasks;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// THE HUB SCREEN'S SHAPING  (Tasks Hub step 6, design §8)
	//
	// Pure: it takes the rows WorkAsync already authorised and bounded, and the filters as typed, and
	// returns what the page shows. No query, no authority of its own - so the screen can never see a
	// task the Ask surfaces could not, and the numbers on it are the same numbers the assistant says.
	//
	// PRODUCTIVITY IS COMPUTED ON DEMAND from finished work that counts (CountsForProductivity), in
	// the served window: how many, the median time, how that time compares with the usual time for
	// the same kind of work (pace), and how often it finished after its due date. Managers see their
	// team because the authorizer shows them their team's tasks; nothing here widens that.
	// =============================================================================================
	public sealed record TaskHubFilters
	{
		public string? Q { get; init; }
		public string? Module { get; init; }
		public string? Type { get; init; }
		public int? Team { get; init; }
		public int? Person { get; init; }
		/// The assignee's branch and department (Employee.BranchID / DepartmentID).
		public int? Branch { get; init; }
		public int? Dept { get; init; }
		/// A platform tag id (§10 #2): only tasks carrying it.
		public int? Tag { get; init; }
		/// open | done | all (default open).
		public string Status { get; init; } = "open";
		/// overdue | overrun | null.
		public string? Flag { get; init; }
		public string? Origin { get; init; }
		/// 7 | 30 | 90 | 365 (default 30).
		public int Days { get; init; } = 30;
		public int Page { get; init; } = 1;

		public static readonly int[] AllowedDays = { 7, 30, 90, 365 };
		public TaskHubFilters Normalised() => this with
		{
			Status = Status is "done" or "all" ? Status : "open",
			Flag = Flag is "overdue" or "overrun" ? Flag : null,
			Origin = TaskOrigins.IsKnown(Origin) ? Origin : null,
			Days = AllowedDays.Contains(Days) ? Days : 30,
			Page = Page < 1 ? 1 : Page,
			Q = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim(),
		};
	}

	public sealed record TaskHubOption(string Value, string LabelAr, string LabelEn, int Count);

	/// One tag on one task, as the hub shows it. A tag name is the company's own value: never translated.
	public sealed record TaskHubTag(int Id, string Name);

	public sealed record TaskHubPersonRow(int EmployeeId, string? NameAr, string? NameEn, int Done, int? MedianMinutes, decimal? Pace,
		decimal? LateRate, int Open, int Overdue, int Overrun);

	public sealed record TaskHubKpis(int Open, int Overdue, int Overrun, int Queued, int DoneInWindow, int AutoDone);

	public sealed record TaskHubScreenModel(
		TaskHubFilters Filters, TaskHubKpis Kpis, IReadOnlyList<TaskWorkRow> Rows, int Total, int Page, int Pages,
		IReadOnlyList<TaskHubPersonRow> People, IReadOnlyList<TaskWorkRow> Queue,
		IReadOnlyList<TaskHubOption> Modules, IReadOnlyList<TaskHubOption> Types, IReadOnlyList<TaskHubOption> Teams, IReadOnlyList<TaskHubOption> Persons,
		DateTime ServedFrom, DateTime ServedTo, bool Truncated, bool WindowClamped)
	{
		public IReadOnlyList<TaskHubOption> Branches { get; init; } = Array.Empty<TaskHubOption>();
		public IReadOnlyList<TaskHubOption> Departments { get; init; } = Array.Empty<TaskHubOption>();
		/// The tags present on the served set (a facet), and each listed row's tags (its chips).
		public IReadOnlyList<TaskHubOption> Tags { get; init; } = Array.Empty<TaskHubOption>();
		public IReadOnlyDictionary<int, IReadOnlyList<TaskHubTag>> TagsByTask { get; init; } = new Dictionary<int, IReadOnlyList<TaskHubTag>>();
		/// Who did what: the events on visible tasks and their records, narrowed by person and module.
		public IReadOnlyList<TaskActivityRow> Activity { get; init; } = Array.Empty<TaskActivityRow>();
		public bool ActivityTruncated { get; init; }
	}

	public static class TaskHubScreen
	{
		public const int PageSize = 25;

		public const int ActivityShown = 30;

		public static TaskHubScreenModel Build(TaskHubEnvelope<TaskWorkRow> env, TaskHubFilters filters, DateTime now, TaskHubEnvelope<TaskActivityRow>? activity = null,
			IReadOnlyDictionary<int, IReadOnlyList<TaskHubTag>>? tagsByTask = null)
		{
			var f = filters.Normalised();
			var all = env.Rows;
			var noTags = (IReadOnlyList<TaskHubTag>)Array.Empty<TaskHubTag>();
			IReadOnlyList<TaskHubTag> TagsOf(int taskId) => tagsByTask != null && tagsByTask.TryGetValue(taskId, out var t) ? t : noTags;
			var tagFacet = all.SelectMany(r => TagsOf(r.TaskId)).GroupBy(t => t.Id)
				.Select(g => new TaskHubOption(g.Key.ToString(), g.First().Name, g.First().Name, g.Count())).OrderByDescending(o => o.Count).ThenBy(o => o.LabelAr).ToList();

			// The facets come from the whole served set, so a filter never hides its own alternatives.
			var modules = all.Where(r => r.Module != null).GroupBy(r => r.Module!)
				.Select(g => new TaskHubOption(g.Key, ModuleAr(g.Key), ModuleEn(g.Key), g.Count())).OrderByDescending(o => o.Count).ToList();
			var types = all.Where(r => r.TaskTypeCode != null).GroupBy(r => r.TaskTypeCode!)
				.Select(g => new TaskHubOption(g.Key, g.First().TaskTypeNameAr ?? g.Key, g.First().TaskTypeNameEn ?? g.Key, g.Count())).OrderByDescending(o => o.Count).ToList();
			var teams = all.Where(r => r.AssigneeTeamId != null).GroupBy(r => r.AssigneeTeamId!.Value)
				.Select(g => new TaskHubOption(g.Key.ToString(), g.First().TeamNameAr ?? "", g.First().TeamNameEn ?? g.First().TeamNameAr ?? "", g.Count())).OrderByDescending(o => o.Count).ToList();
			var persons = all.Where(r => r.AssigneeEmployeeId != null).GroupBy(r => r.AssigneeEmployeeId!.Value)
				.Select(g => new TaskHubOption(g.Key.ToString(), g.First().AssigneeNameAr ?? "", g.First().AssigneeNameEn ?? g.First().AssigneeNameAr ?? "", g.Count())).OrderByDescending(o => o.Count).ToList();

			var branches = all.Where(r => r.BranchId != null).GroupBy(r => r.BranchId!.Value)
				.Select(g => new TaskHubOption(g.Key.ToString(), g.First().BranchNameAr ?? "", g.First().BranchNameEn ?? g.First().BranchNameAr ?? "", g.Count())).OrderByDescending(o => o.Count).ToList();
			var departments = all.Where(r => r.DepartmentId != null).GroupBy(r => r.DepartmentId!.Value)
				.Select(g => new TaskHubOption(g.Key.ToString(), g.First().DepartmentNameAr ?? "", g.First().DepartmentNameEn ?? g.First().DepartmentNameAr ?? "", g.Count())).OrderByDescending(o => o.Count).ToList();

			// Every filter except status applies to the KPIs, the people and the queue too.
			IEnumerable<TaskWorkRow> scoped = all;
			if (f.Module != null) scoped = scoped.Where(r => r.Module == f.Module);
			if (f.Type != null) scoped = scoped.Where(r => r.TaskTypeCode == f.Type);
			if (f.Team is int tm) scoped = scoped.Where(r => r.AssigneeTeamId == tm);
			if (f.Person is int pr) scoped = scoped.Where(r => r.AssigneeEmployeeId == pr);
			if (f.Branch is int bf) scoped = scoped.Where(r => r.BranchId == bf);
			if (f.Dept is int df) scoped = scoped.Where(r => r.DepartmentId == df);
			if (f.Origin != null) scoped = scoped.Where(r => r.Origin == f.Origin);
			if (f.Tag is int tg) scoped = scoped.Where(r => TagsOf(r.TaskId).Any(t => t.Id == tg));
			if (f.Q != null) scoped = scoped.Where(r => Matches(r, f.Q) || TagsOf(r.TaskId).Any(t => Fold(t.Name).Contains(Fold(f.Q), StringComparison.OrdinalIgnoreCase)));
			var scopedList = scoped.ToList();

			bool InWindow(DateTime? d) => d >= env.ServedFrom && d < env.ServedTo;
			var openRows = scopedList.Where(r => r.Status != TaskStatuses.Done).ToList();
			var doneRows = scopedList.Where(r => r.Status == TaskStatuses.Done && InWindow(r.CompletedAt)).ToList();
			var queue = openRows.Where(r => r.AssigneeEmployeeId == null && r.AssigneeTeamId != null)
				.OrderBy(r => r.DueDate ?? DateTime.MaxValue).ThenBy(r => r.CreatedAt).ToList();
			var kpis = new TaskHubKpis(openRows.Count, openRows.Count(r => r.IsOverdue), openRows.Count(r => r.IsOverrun), queue.Count,
				doneRows.Count, doneRows.Count(r => r.Origin == TaskOrigins.WorkDone));

			IEnumerable<TaskWorkRow> list = f.Status switch { "done" => doneRows, "all" => scopedList, _ => openRows };
			if (f.Flag == "overdue") list = list.Where(r => r.IsOverdue);
			if (f.Flag == "overrun") list = list.Where(r => r.IsOverrun);
			var listed = list.ToList();
			int pages = Math.Max(1, (int)Math.Ceiling(listed.Count / (double)PageSize));
			int page = Math.Min(f.Page, pages);
			var rows = listed.Skip((page - 1) * PageSize).Take(PageSize).ToList();

			var people = scopedList.Where(r => r.AssigneeEmployeeId != null).GroupBy(r => r.AssigneeEmployeeId!.Value).Select(g =>
			{
				var done = g.Where(r => r.Status == TaskStatuses.Done && r.CountsForProductivity && InWindow(r.CompletedAt)).ToList();
				var paces = done.Where(r => r.MedianMinutes is > 0).Select(r => (decimal)r.ElapsedMinutes / r.MedianMinutes!.Value).ToList();
				var dated = done.Where(r => r.DueDate != null && r.CompletedAt != null).ToList();
				var open = g.Where(r => r.Status != TaskStatuses.Done).ToList();
				return new TaskHubPersonRow(g.Key, g.First().AssigneeNameAr, g.First().AssigneeNameEn, done.Count,
					Median(done.Select(r => (decimal)r.ElapsedMinutes).ToList()) is decimal m ? (int)Math.Round(m) : null,
					Median(paces) is decimal pc ? Math.Round(pc, 2) : null,
					dated.Count == 0 ? null : Math.Round((decimal)dated.Count(r => r.CompletedAt!.Value.Date > r.DueDate!.Value.Date) / dated.Count, 2),
					open.Count, open.Count(r => r.IsOverdue), open.Count(r => r.IsOverrun));
			})
			.Where(p => p.Done > 0 || p.Open > 0)
			.OrderByDescending(p => p.Done).ThenByDescending(p => p.Open).ThenBy(p => p.NameAr)
			.ToList();

			IEnumerable<TaskActivityRow> acts = activity?.Rows ?? Array.Empty<TaskActivityRow>();
			if (f.Person is int ap) acts = acts.Where(a => a.ActorEmployeeId == ap);
			if (f.Module != null) acts = acts.Where(a => a.Module == f.Module);
			var actList = acts.OrderByDescending(a => a.Day).ThenByDescending(a => a.Count).ToList();

			return new TaskHubScreenModel(f, kpis, rows, listed.Count, page, pages, people, queue,
				modules, types, teams, persons, env.ServedFrom, env.ServedTo, env.Truncated, env.WindowClamped)
			{
				Branches = branches, Departments = departments,
				Tags = tagFacet,
				TagsByTask = rows.Concat(queue).Select(r => r.TaskId).Distinct().ToDictionary(id => id, TagsOf),
				Activity = actList.Take(ActivityShown).ToList(),
				ActivityTruncated = (activity?.Truncated ?? false) || actList.Count > ActivityShown,
			};
		}

		/// Nearest-rank median, the same rule the duration statistics use.
		public static decimal? Median(IReadOnlyList<decimal> values)
		{
			if (values.Count == 0) return null;
			var sorted = values.OrderBy(v => v).ToList();
			return sorted[(int)Math.Ceiling(0.5 * sorted.Count) - 1];
		}

		/// Both name halves, and «ال» stripped from both sides, so «الفواتير» finds «فواتير».
		public static bool Matches(TaskWorkRow r, string q)
		{
			string needle = Fold(q);
			if (needle.Length == 0) return true;
			foreach (var s in new[] { r.TitleAr, r.TitleEn, r.AssigneeNameAr, r.AssigneeNameEn, r.TeamNameAr, r.TeamNameEn, r.TaskTypeNameAr, r.TaskTypeNameEn, r.SourceLabelAr, r.SourceLabelEn })
				if (s != null && Fold(s).Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
			return r.TaskId.ToString() == q.TrimStart('#');
		}

		private static string Fold(string s) =>
			string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.StartsWith("ال") && w.Length > 3 ? w[2..] : w))
				.Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي');

		public static string ModuleEn(string module) => module switch
		{
			"Hr" or "HR" => "HR", "Crm" or "CRM" => "CRM", "Pos" or "POS" => "Point of sale", _ => module,
		};

		public static string ModuleAr(string module) => module switch
		{
			"Hospital" => "المستشفى", "Pharmacy" => "الصيدلية", "Inventory" => "المخزون", "Tasks" => "المهام",
			"HR" or "Hr" => "الموارد البشرية", "Accounting" => "المحاسبة", "Crm" or "CRM" => "إدارة العملاء", "Projects" => "المشاريع",
			"Sales" => "المبيعات", "Purchasing" => "المشتريات", "Manufacturing" => "التصنيع", "Pos" or "POS" => "نقاط البيع",
			_ => module,
		};
	}
}
