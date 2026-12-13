using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TASKS SCREEN'S ASSISTANT — "my tasks" read aloud, and the two things said to it most.
	//
	// The first assistant outside the hospital and the stores, and the one every employee has: tasks are
	// the module nobody is excluded from. It reads the caller's OWN list through the same ITaskService
	// the screen reads, with the same "mine" scope, so it can never say a figure the screen would not.
	//
	// The lead is what is LATE, not what exists: «you have 14 tasks» is a number; «3 are past their due
	// date» is the thing somebody opening this screen actually needs to hear first.
	// =================================================================================================
	public sealed class TasksPage : IPageAi
	{
		public const string PageKey = "tasks.mine";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public TasksPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeTasks;
		/// Reading the list needs only `read` — the same the screen itself asks for.
		public string Action => TasksActions.Read;
		public AskText Title => AskText.Of("مهامي", "My tasks");
		private static readonly Screen Me = Screen.At("Tasks", "Index");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// The service, resolved per call: a page is constructed for every request that lists pages,
		/// and most of them never ask this one anything.
		internal static ITaskService Svc(IServiceProvider sp) => sp.GetRequiredService<ITaskService>();

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0)
				return new PageReport
				{
					Answered = false,
					Spoken = AskText.Of("لا يوجد موظف مرتبط بهذا الحساب، فلا قائمة مهام له.",
						"No employee is linked to this account, so it has no task list."),
				};

			var svc = Svc(_sp);
			var kpi = await svc.GetKpisAsync(scope.CompanyId, "mine", me);
			var open = (await svc.GetTasksAsync(scope.CompanyId, "mine", me, null, null, null, 1, 200))
				.Where(t => t.Status != CrossBuy.Models.Context.Tasks.TaskStatuses.Done).ToList();
			var late = open.Where(t => t.IsOverdue).OrderBy(t => t.DueDate).ToList();
			var urgent = open.Where(t => t.Priority == "Urgent").ToList();

			var figures = new List<PageFigure>
			{
				new("open",   AskText.Of("مفتوحة", "Open"),               N(open.Count)),
				new("late",   AskText.Of("تجاوزت موعدها", "Past due"),     N(late.Count), late.Count > 0),
				new("urgent", AskText.Of("عاجلة", "Urgent"),               N(urgent.Count), urgent.Count > 0),
				new("done",   AskText.Of("منجزة", "Done"),                 N(kpi.Done)),
			};

			var findings = late.Take(5).Select(t => new PageFinding(AskText.Of(
				// the date isolated left-to-right: bare in an Arabic line it was drawn «11-10-2026» (measured)
				$"«{t.Title}» — كان موعدها ⁦{t.DueDate:yyyy-MM-dd}⁩",
				$"“{t.Title}” — was due {t.DueDate:yyyy-MM-dd}"))).ToList();

			AskText spoken = late.Count > 0
				// No counted noun after the figure: «8 مهمة» is wrong Arabic and «8 مهام» breaks at 11+.
				// The label carries the noun and the number stands alone, as on the screen's own cards.
				? AskText.Of($"المهام التي تجاوزت موعدها: {N(late.Count)}. المهام المفتوحة كلها: {N(open.Count)}.",
							 $"{N(late.Count)} of your {N(open.Count)} open tasks are past their due date.")
				: open.Count > 0
					? AskText.Of($"لا مهمة متأخرة. المهام المفتوحة: {N(open.Count)}.",
								 $"Nothing is late. You have {N(open.Count)} open task(s).")
					: AskText.Of("لا مهام مفتوحة عليك الآن.", "You have no open tasks right now.");

			// ---- HOW LONG MY WORK USUALLY TAKES, AND HOW MANY DAYS IT FILLS — the Tasks tab's measurements
			// (ITaskDurationStats / ITaskCapacityService), phrased here, never recomputed. "Longer than usual" is
			// THEIR trigger: past the P90 of the same task type, which is a different fact from a passed due date,
			// so it is said separately. Load is a floor whenever some open tasks have no history to estimate from.
			var cap = _sp.GetService<CrossBuy.BL.TasksHub.ITaskCapacityService>();
			if (cap != null && open.Count > 0
				&& (await cap.CapacityAsync(scope.CompanyId, new[] { me }, ct)).TryGetValue(me, out var load))
			{
				string days = load.LoadDays.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
				bool floor = load.UnestimatedTasks > 0;
				figures.Add(new("overrun", AskText.Of("أطول من المعتاد", "Longer than usual"), N(load.OverrunTasks), load.OverrunTasks > 0));
				if (load.EstimatedTasks > 0)
					figures.Add(new("load", AskText.Of(floor ? "الحِمل بالأيام (على الأقل)" : "الحِمل بالأيام", floor ? "Load in days (at least)" : "Load in days"), days));

				var stats = _sp.GetService<CrossBuy.BL.TasksHub.ITaskDurationStats>();
				if (stats != null && load.OverrunTasks > 0)
				{
					var over = await stats.ForOpenTasksAsync(scope.CompanyId, open.Select(t => t.Id).Take(200).ToList(), ct);
					foreach (var t in open.Where(t => over.TryGetValue(t.Id, out var o) && o.IsOverrun).Take(3))
						findings.Add(new PageFinding(AskText.Of(
							$"«{t.Title}» — استغرقت أطول مما تستغرقه عادةً مهام من نوعها",
							$"“{t.Title}” — taking longer than tasks of its kind usually do")));
				}

				if (load.EstimatedTasks > 0)
					spoken = AskText.Of(
						spoken.Ar + $" عملك المفتوح يشغل {(floor ? "على الأقل " : "")}{days} من أيام العمل.",
						spoken.En + $" Your open work fills {(floor ? "at least " : "")}{days} working day(s).");
			}

			// ---- WHAT WAS DONE THIS WEEK, AND BY WHOM — the Tasks tab's hub reads (ITaskHubReadService), already
			// passed through the task read authorizer: work rows are exactly the tasks this caller may list, and
			// activity rows only events on those tasks or on the records they point at. Phrased, never recomputed.
			// A read that fails must not take the report down: it is logged and the rest of the report stands.
			var hub = _sp.GetService<CrossBuy.BL.TasksHub.ITaskHubReadService>();
			if (hub != null)
			{
				var to = DateTime.Now;
				var from = to.Date.AddDays(-6);
				try
				{
					var work = await hub.WorkAsync(scope, from, to, ct);
					var auto = work.Rows.Count(r => r.Origin == CrossBuy.Models.Context.Tasks.TaskOrigins.WorkDone
						&& r.CountsForProductivity && r.CompletedAt is DateTime c && c >= work.ServedFrom && c <= work.ServedTo);
					if (auto > 0)
						figures.Add(new("auto", AskText.Of(work.Truncated ? "أعمال سُجّلت تلقائيًا — 7 أيام (أول 500)" : "أعمال سُجّلت تلقائيًا — 7 أيام",
							work.Truncated ? "Work logged automatically — 7 days (first 500)" : "Work logged automatically — 7 days"), N(auto)));

					var act = await hub.ActivityAsync(scope, from, to, ct);
					// The strip at the top shows the sentence and only attention findings, so the week's most active
					// person is said in the sentence; the per-event lines below sit in the full report.
					var top = act.Rows.Where(r => !string.IsNullOrWhiteSpace(r.ActorNameAr) || !string.IsNullOrWhiteSpace(r.ActorNameEn))
						.GroupBy(r => (r.ActorNameAr, r.ActorNameEn)).Select(g => (g.Key, n: g.Sum(r => r.Count)))
						.OrderByDescending(x => x.n).FirstOrDefault();
					if (top.n > 0)
						spoken = AskText.Of(
							spoken.Ar + $" الأكثر نشاطًا على هذه المهام خلال 7 أيام: {DisplayName.Or(top.Key.ActorNameAr, top.Key.ActorNameEn)} (العدد: {N(top.n)}).",
							spoken.En + $" Most active on these tasks in 7 days: {DisplayName.Or(top.Key.ActorNameEn, top.Key.ActorNameAr)} ({N(top.n)}).");
					_sp.GetService<ILogger<TasksPage>>()?.LogDebug(
						"Tasks report hub read: work {Work} rows (truncated {WT}, clamped {WC}), activity {Act} rows (truncated {AT}), served {From:o}..{To:o}",
						work.Rows.Count, work.Truncated, work.WindowClamped, act.Rows.Count, act.Truncated, act.ServedFrom, act.ServedTo);
					foreach (var g in act.Rows
						.GroupBy(r => (r.ActorNameAr, r.ActorNameEn, r.EventLabelAr, r.EventLabelEn))
						.Select(g => (g.Key, n: g.Sum(r => r.Count)))
						.Where(x => !string.IsNullOrWhiteSpace(x.Key.ActorNameAr) || !string.IsNullOrWhiteSpace(x.Key.ActorNameEn))
						.OrderByDescending(x => x.n).Take(3))
					{
						var who = (ar: DisplayName.Or(g.Key.ActorNameAr, g.Key.ActorNameEn), en: DisplayName.Or(g.Key.ActorNameEn, g.Key.ActorNameAr));
						// The count is its own clause after the label, never glued to a noun («5 مهمة» is wrong Arabic).
						findings.Add(new PageFinding(AskText.Of(
							$"{who.ar} — {g.Key.EventLabelAr} — العدد خلال 7 أيام: {N(g.n)}",
							$"{who.en} — {DisplayName.Or(g.Key.EventLabelEn, g.Key.EventLabelAr)} — {N(g.n)} in 7 days"), false));
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					_sp.GetService<Microsoft.Extensions.Logging.ILogger<TasksPage>>()?.LogError(ex,
						"Tasks report: the hub read (ITaskHubReadService) failed; the report goes on without it.");
				}
			}

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}

		// ---- QUESTIONS ABOUT MY OWN LIST ------------------------------------------------------------
		//
		// Without these, the screen claimed nothing, and «كم مهمة متأخرة؟» asked HERE was answered by the
		// hospital ward with a nursing task (NEWS2) while this screen's own card said 7. The answer reads
		// the same "mine" list the report and the screen read, so it can never say a different figure.

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.TaskMine };

		/// The first two letters of the title's first real word — «[اختبار] مراجعة…» gives «مر».
		private static string? Initial(string? title)
		{
			if (string.IsNullOrWhiteSpace(title)) return null;
			var word = title.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.FirstOrDefault(w => w.All(char.IsLetterOrDigit));
			return word == null ? null : new string(word.Where(char.IsLetter).Take(2).ToArray()) is { Length: > 0 } s ? s : null;
		}

		/// <summary>Late, urgent, due today, or simply open — from the caller's own list. Otherwise null.</summary>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;
			bool Says(IEnumerable<string> forms) => forms.Any(p => ArabicLexicon.Weigh(said, p) > 0);

			if (!Says(AskVocabulary.Of(AskVocabulary.TaskMine))) return null;
			// A TEAM'S queue is the teams screen's subject, not this list.
			if (Says(AskVocabulary.Of(AskVocabulary.TaskTeams))) return null;

			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return null;

			var open = (await Svc(_sp).GetTasksAsync(scope.CompanyId, "mine", me, null, null, null, 1, 200))
				.Where(t => t.Status != CrossBuy.Models.Context.Tasks.TaskStatuses.Done).ToList();
			var late = open.Where(t => t.IsOverdue).ToList();

			bool askLate = Says(new[] { "متاخرة", "متاخر", "المتاخرة", "فات موعدها", "تجاوزت موعدها", "overdue", "late", "past due" });
			bool askUrgent = Says(new[] { "عاجلة", "عاجل", "العاجلة", "urgent" });
			bool askToday = Says(new[] { "اليوم", "النهارده", "النهاردة", "today" });
			var today = DateTime.Today;

			List<CrossBuy.BL.TaskRowDto> rows;
			AskText spoken;
			if (askLate)
			{
				rows = late.OrderBy(t => t.DueDate).ToList();
				spoken = rows.Count == 0
					? AskText.Of($"لا مهمة متأخرة عليك. المهام المفتوحة: {N(open.Count)}.", $"Nothing of yours is late. Open tasks: {N(open.Count)}.")
					: AskText.Of($"المهام التي تجاوزت موعدها: {N(rows.Count)}، من أصل المفتوحة: {N(open.Count)}.",
						$"{N(rows.Count)} of your {N(open.Count)} open tasks are past their due date.");
			}
			else if (askUrgent)
			{
				rows = open.Where(t => t.Priority == "Urgent").OrderBy(t => t.DueDate).ToList();
				spoken = rows.Count == 0
					? AskText.Of("لا مهمة عاجلة مفتوحة عليك.", "You have no open urgent task.")
					: AskText.Of($"المهام العاجلة المفتوحة: {N(rows.Count)}.", $"Open urgent tasks: {N(rows.Count)}.");
			}
			else if (askToday)
			{
				rows = open.Where(t => t.DueDate is DateTime d && d.Date == today).ToList();
				spoken = rows.Count == 0
					? AskText.Of("لا مهمة موعدها اليوم.", "Nothing is due today.")
					: AskText.Of($"المهام التي موعدها اليوم: {N(rows.Count)}.", $"Due today: {N(rows.Count)}.");
			}
			else
			{
				rows = late.OrderBy(t => t.DueDate).Concat(open.Where(t => !t.IsOverdue).OrderBy(t => t.DueDate)).ToList();
				spoken = open.Count == 0
					? AskText.Of("لا مهام مفتوحة عليك الآن.", "You have no open tasks right now.")
					: AskText.Of($"المهام المفتوحة: {N(open.Count)}، وتجاوز موعده منها: {N(late.Count)}.",
						$"Open tasks: {N(open.Count)}, of which past due: {N(late.Count)}.");
			}

			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			return new PageAnswer
			{
				Answered = true,
				Page = PageKey,
				Spoken = spoken,
				People = rows.Take(20).Select(t => new PagePerson(
					Name: t.Title,
					// the date isolated left-to-right, as in the report
					Detail: t.DueDate is DateTime d ? (ar ? $"موعدها ⁦{d:yyyy-MM-dd}⁩" : $"due {d:yyyy-MM-dd}") : null,
					Photo: null,
					// an empty grey circle read as a missing photo; the title's first word fills it
					Initials: Initial(t.Title),
					Url: "/Tasks/Detail/" + t.Id.ToString(CultureInfo.InvariantCulture))).ToList(),
			};
		}
	}
}
