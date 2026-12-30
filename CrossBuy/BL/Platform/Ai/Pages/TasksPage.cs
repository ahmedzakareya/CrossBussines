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

		/// <summary>A task named by its title; else late, urgent, due today or tomorrow, or simply open — from the caller's own list. Otherwise null.</summary>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;
			bool Says(IEnumerable<string> forms) => forms.Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return null;

			// A TASK NAMED BY ITS TITLE IS ANSWERED FIRST, from the whole of the caller's list.
			//
			// «ما حالة مهمة ZZ مراجعة عقد التوريد؟» was answered «لا يوجد في البيانات أي معلومة» (live
			// 2026-12-18): the list below is the first twenty by due date, and with 48 tasks overdue a
			// newer one was never in it. The title is matched against every task the caller holds,
			// done ones included — "is it finished?" is asked about finished work.
			var all = await Svc(_sp).GetTasksAsync(scope.CompanyId, "mine", me, null, null, null, 1, 200);
			var named = NamedIn(question, all);
			if (named.Count > 0)
				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					// THE TITLE IS NOT IN THE SPOKEN LINE. A title is free text somebody typed, and the
					// model reads the spoken line as the record's own words; the rows below carry the
					// title, and the conversation quotes it there as a note (AI-7c).
					Spoken = named.Count == 1
						? AskText.Of($"وجدتُ المهمة التي ذكرتها: حالتها {StatusOf(named[0], true)}"
								+ (named[0].DueDate is DateTime nd ? $"، وموعدها ⁦{nd:yyyy-MM-dd}⁩." : "، وليس لها موعد."),
							$"I found the task you named: it is {StatusOf(named[0], false)}"
								+ (named[0].DueDate is DateTime ne ? $", due {ne:yyyy-MM-dd}." : ", with no due date."))
						: AskText.Of($"وجدتُ {N(named.Count)} مهام تطابق ما ذكرت.", $"I found {N(named.Count)} tasks matching what you named."),
					People = named.Select(t => Row(t, ar)).ToList(),
				};

			if (!Says(AskVocabulary.Of(AskVocabulary.TaskMine))) return null;
			// A TEAM'S queue is the teams screen's subject, not this list.
			if (Says(AskVocabulary.Of(AskVocabulary.TaskTeams))) return null;

			var open = all.Where(t => t.Status != CrossBuy.Models.Context.Tasks.TaskStatuses.Done).ToList();
			var late = open.Where(t => t.IsOverdue).ToList();

			bool askLate = Says(new[] { "متاخرة", "متاخر", "المتاخرة", "فات موعدها", "تجاوزت موعدها", "overdue", "late", "past due" });
			bool askUrgent = Says(new[] { "عاجلة", "عاجل", "العاجلة", "urgent" });
			bool askToday = Says(new[] { "اليوم", "النهارده", "النهاردة", "today" });
			bool askTomorrow = Says(new[] { "غدا", "بكره", "بكرة", "الغد", "tomorrow" });
			// A WEEK OF TASKS LOOKS FORWARD (live 2026-12-30: «ايه المهام اللي عليا الأسبوع ده؟» was read every open task).
			// For work that is DUE, "this week" is the seven days from today and "next week" the seven after — unlike a
			// voucher or an invoice, whose "this week" is the seven days just gone (AskPeriod).
			// AN EXACT PHRASE, not Says: «ده» and «هذا» are too short to be stems, so Says would read any «الأسبوع» —
			// «الأسبوع الماضي» included — as this one.
			var phrase = AskSearch.Normalise(question);
			bool Phrase(params string[] ps) => ps.Any(p => phrase.Contains(AskSearch.Normalise(p), StringComparison.Ordinal));
			bool askNextWeek = Phrase("الاسبوع الجاي", "الاسبوع القادم", "الاسبوع المقبل", "next week");
			bool askWeek = !askNextWeek && Phrase("الاسبوع ده", "هذا الاسبوع", "الاسبوع هذا", "هالاسبوع", "this week");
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
			else if (askTomorrow)
			{
				var tomorrow = today.AddDays(1);
				rows = open.Where(t => t.DueDate is DateTime d && d.Date == tomorrow).ToList();
				spoken = rows.Count == 0
					? AskText.Of("لا مهمة موعدها غدًا.", "Nothing is due tomorrow.")
					: AskText.Of($"المهام التي موعدها غدًا: {N(rows.Count)}.", $"Due tomorrow: {N(rows.Count)}.");
			}
			else if (askWeek || askNextWeek)
			{
				var start = askNextWeek ? today.AddDays(7) : today;
				var end = start.AddDays(6);
				rows = open.Where(t => t.DueDate is DateTime d && d.Date >= start && d.Date <= end).OrderBy(t => t.DueDate).ToList();
				var when = AskText.Of($"بين ⁦{start:yyyy-MM-dd}⁩ و⁦{end:yyyy-MM-dd}⁩", $"between {start:yyyy-MM-dd} and {end:yyyy-MM-dd}");
				spoken = rows.Count == 0
					? AskText.Of($"لا مهمة مفتوحة موعدها {when.Ar}. المتأخرة: {N(late.Count)}.", $"No open task is due {when.En}. Past due: {N(late.Count)}.")
					: AskText.Of($"المهام المفتوحة التي موعدها {when.Ar}: {N(rows.Count)}. والمتأخرة: {N(late.Count)}.",
						$"Open tasks due {when.En}: {N(rows.Count)}. Past due: {N(late.Count)}.");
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

			return new PageAnswer
			{
				Answered = true,
				Page = PageKey,
				Spoken = spoken,
				People = rows.Take(20).Select(t => Row(t, ar)).ToList(),
			};
		}

		/// <summary>One task as a row: its title, then its STATE and its day — the state is what «ما حالة…» asks.</summary>
		private static PagePerson Row(CrossBuy.BL.TaskRowDto t, bool ar) => new(
			Name: t.Title,
			// the date isolated left-to-right, as in the report
			Detail: StatusOf(t, ar) + (t.DueDate is DateTime d ? (ar ? $" · موعدها ⁦{d:yyyy-MM-dd}⁩" : $" · due {d:yyyy-MM-dd}") : ""),
			Photo: null,
			// an empty grey circle read as a missing photo; the title's first word fills it
			Initials: Initial(t.Title),
			Url: "/Tasks/Detail/" + t.Id.ToString(CultureInfo.InvariantCulture));

		private static string StatusOf(CrossBuy.BL.TaskRowDto t, bool ar) => StatusName(t.Status, t.IsOverdue, ar);

		/// <summary>The word this screen shows for a task's state. Public so a test can run every one through ReplyCheck.</summary>
		public static string StatusName(string status, bool overdue, bool ar) =>
			overdue ? (ar ? "متأخرة" : "overdue")
			: status switch
			{
				CrossBuy.Models.Context.Tasks.TaskStatuses.New => ar ? "جديدة" : "new",
				CrossBuy.Models.Context.Tasks.TaskStatuses.InProgress => ar ? "قيد التنفيذ" : "in progress",
				CrossBuy.Models.Context.Tasks.TaskStatuses.Done => ar ? "مكتملة" : "done",
				_ => status,
			};

		/// <inheritdoc />
		/// <remarks>
		/// «ما حالة مهمة ZZ تجديد عقد الصيانة؟» on this screen was answered with the RADIOLOGY ROOMS (live
		/// 2026-12-18). The sentence names one of the caller's own tasks, and a record held here is evidence
		/// that outranks another screen's subject words.
		/// </remarks>
		public async Task<bool> ClaimsAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return false;
			var all = await Svc(_sp).GetTasksAsync(scope.CompanyId, "mine", me, null, null, null, 1, 200);
			return NamedIn(question, all).Count > 0;
		}

		private static IReadOnlyList<CrossBuy.BL.TaskRowDto> NamedIn(string question, IReadOnlyList<CrossBuy.BL.TaskRowDto> all)
		{
			var hit = Named(question, all, t => t.TitleAr);
			return hit.Count > 0 ? hit : Named(question, all, t => t.TitleEn);
		}

		/// <summary>The rows whose title the sentence names, best first (at most five); empty when it names none.</summary>
		/// <remarks>
		/// THE TITLE'S OWN HEAD, EVERY WORD OF IT. A title runs to its first dash, colon or «, and every
		/// word of that head (two at least) must be in the sentence — or five of a longer head. «ZZ مراجعة
		/// عقد التوريد — …» is named by «ما حالة مهمة ZZ مراجعة عقد التوريد؟»; «ما المهام المتأخرة؟»
		/// names no title, however many titles contain «المتأخرة». Ties are all returned, never one guessed.
		/// </remarks>
		public static IReadOnlyList<T> Named<T>(string question, IEnumerable<T> rows, Func<T, string?> title)
		{
			var said = ArabicLexicon.NameSafeStems(question).ToHashSet(StringComparer.Ordinal);
			if (said.Count < 2) return Array.Empty<T>();
			var scored = new List<(T Row, int Hits)>();
			foreach (var r in rows)
			{
				var want = ArabicLexicon.NameSafeStems(Head(title(r))).Where(w => w.Length >= 2).Distinct(StringComparer.Ordinal).ToList();
				if (want.Count < 2) continue;
				int hits = want.Count(said.Contains);
				// A long name may be asked for without its last word (live 2026-12-18: «ZZ تجديد عقد الصيانة» for a title
				// that also says «بكرة»): five or more heads accept one missing (four would let «تدقيق» stand in for «تجديد»). The best-hit ties below still let a full
				// match win over the shortened one, and a title sharing only its common words stays out.
				if (hits == want.Count || (want.Count >= 5 && hits >= want.Count - 1) || hits >= 5) scored.Add((r, hits));
			}
			if (scored.Count == 0) return Array.Empty<T>();
			int best = scored.Max(x => x.Hits);
			return scored.Where(x => x.Hits == best).Select(x => x.Row).Take(5).ToList();
		}

		private static string Head(string? title)
		{
			var t = title ?? "";
			foreach (var sep in new[] { " — ", " – ", " - ", ":", "«", "،" })
			{
				var i = t.IndexOf(sep, StringComparison.Ordinal);
				if (i > 0) t = t[..i];
			}
			return t;
		}
	}
}
