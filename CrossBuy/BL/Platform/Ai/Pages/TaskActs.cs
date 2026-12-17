using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TWO THINGS PEOPLE SAY TO A TASK LIST.
	//
	//   · CREATE — «أنشئ مهمة لأحمد: مراجعة عقد المورد بكرة». A title, who it is for, and when.
	//   · COMPLETE — «خلّصت مهمة مراجعة العقد». The commonest status change, said with full hands.
	//
	// AUTHORITY IS THE SCREEN'S, ASKED THE SAME WAY THE SCREEN ASKS IT.
	//
	// Creating is a MODULE question (there is no task yet), so the act is gated on `create` exactly as
	// TasksController.Save gates a new task. Completing is a ROW question: TasksAccessService answers
	// `complete` with no task named only for administrators and supervisors, while an ordinary employee
	// may complete their OWN task. Gating the act on module-level `complete` would hide it from almost
	// everyone the screen lets do it. So the act is OFFERED to whoever may read the task list, and the
	// `complete` question is asked of the chosen TASK — in the plan, and again in the run — which is
	// precisely what TasksController.ChangeStatus does through TaskGateAsync.
	//
	// The writes go through ITaskService, the one path that raises the task's events and notifications.
	// =================================================================================================

	public abstract class TaskActBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected TaskActBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => TasksPage.PageKey;
		public virtual IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeTasks;
		public abstract string Action { get; }
		public abstract string Key { get; }
		public abstract PageUndo Undo { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }
		public virtual IReadOnlyList<AskText> Steps => Array.Empty<AskText>();
		public virtual IReadOnlyList<PageField> Reads => Array.Empty<PageField>();

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);
		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		protected static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		protected static readonly AskText NoEmployee = AskText.Of(
			"لا يوجد موظف مرتبط بهذا الحساب، ولا تُنشأ المهام ولا تُنجَز بدونه.",
			"No employee is linked to this account, and tasks are neither created nor completed without one.");

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// Every word of a sentence, stemmed the way names are, minus the words in <paramref name="drop"/>.
		protected static List<string> Words(string text) =>
			ArabicText.Fold(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();

		/// Does every typed word appear in <paramref name="name"/>? The same all-words rule the hospital
		/// acts use for patients: «احمد» alone may reach several people and then the plan asks.
		protected static bool AllIn(IReadOnlyCollection<string> typed, string name)
		{
			if (typed.Count == 0) return false;
			var have = Words(name).ToHashSet(StringComparer.Ordinal);
			return typed.All(have.Contains);
		}

		/// <summary>The task's own authority, asked of the ROW. See the file header.</summary>
		protected async Task<bool> MayAsync(BusinessContext ctx, string action, int taskId, CancellationToken ct)
			=> await Sp.GetRequiredService<ITasksAccessService>().CanAsync(ctx, action, PermissionTarget.ForTask(taskId), ct);
	}

	// -------------------------------------------------------------------------------------------------
	// 1. «أنشئ مهمة لأحمد: مراجعة عقد المورد بكرة»
	// -------------------------------------------------------------------------------------------------
	public sealed class TaskCreateAction : TaskActBase
	{
		public TaskCreateAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "tasks.create";
		/// The same question TasksController.Save asks of a NEW task.
		public override string Action => TasksActions.Create;
		/// A new task can be edited, reassigned or completed from the same screen; nothing leaves the building.
		public override PageUndo Undo => PageUndo.Reversible;
		public override AskText Title => AskText.Of("إنشاء مهمة", "Create a task");
		public override AskText Example => AskText.Of("أنشئ مهمة لأحمد: مراجعة عقد المورد بكرة", "Create a task for Ahmed: review the supplier contract tomorrow");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"انشئ مهمة", "أنشئ مهمة", "اعمل مهمة", "اضف مهمة", "أضف مهمة", "سجل مهمة", "مهمة جديدة", "كلف",
			"create a task", "new task", "add a task", "assign a task",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «مهمة جديدة» أعلى الشاشة.", "Press “New task” at the top of the screen."),
			AskText.Of("اكتب عنوان المهمة واختر المكلَّف بها.", "Write the task's title and choose who it is for."),
			AskText.Of("حدّد تاريخ الاستحقاق والأولوية إن أردت، ثم اضغط «حفظ».", "Set a due date and a priority if you want, then press “Save”."),
		};

		private static readonly PageField TitleField = new("title", AskText.Of("عنوان المهمة", "Task title"),
			AskText.Of("عنوان المهمة كما قاله الشخص بكلماته، دون اسم المكلَّف ودون التاريخ. لا تخترع عنوانًا.",
				"The task's title in the person's own words, without the assignee's name and without the date. Never invent one. Example: in «أنشئ مهمة لكريم: تحديث قائمة الأسعار بكرة» the title is «تحديث قائمة الأسعار»."));
		private static readonly PageField AssigneeField = new("assignee", AskText.Of("المكلَّف", "Assignee"),
			AskText.Of("اسم الشخص الذي ستُسند إليه المهمة كما ورد في الجملة، أو فارغ إن لم يُذكر أحد.",
				"The name of the person the task is for, as said in the sentence, or null if nobody is named. Example: in «أنشئ مهمة لكريم: تحديث الأسعار» it is «كريم»; in «create a task for Mona» it is «Mona»."));
		public override IReadOnlyList<PageField> Reads => new[] { TitleField, AssigneeField };

		private static readonly AskText FTitle = AskText.Of("العنوان", "Title");
		private static readonly AskText FWho = AskText.Of("المكلَّف", "Assignee");
		private static readonly AskText FDue = AskText.Of("الاستحقاق", "Due");
		private static readonly AskText FPriority = AskText.Of("الأولوية", "Priority");

		private static readonly string[] UrgentWords = { "عاجل", "عاجلة", "مستعجل", "مستعجلة", "ضروري", "urgent", "asap" };
		private static readonly string[] ForMarkers = { "ل", "لـ", "الى", "إلى", "for", "to" };

		/// The due day a sentence names, or null when it names none. Never a guess.
		/// <remarks>
		/// A WRITTEN DATE COUNTS TOO. «تستحق في 2026-08-01» was read as no date at all and left in the
		/// title (live 2026-12-18), so the card said «بلا تاريخ» under a title that named the day. Only
		/// the unambiguous year-month-day form is read; «1/8» could be either month first.
		/// </remarks>
		public static (DateTime? Day, string Word) DueIn(string q, DateTime today)
		{
			// matched on the text as written: Fold turns «-» into a gap, which would split the date
			var iso = IsoDate.Match(LatinDigits(q ?? ""));
			if (iso.Success && DateTime.TryParseExact(
					$"{iso.Groups[1].Value}-{iso.Groups[2].Value.PadLeft(2, '0')}-{iso.Groups[3].Value.PadLeft(2, '0')}",
					"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var written))
				return (written, iso.Value);
			var f = " " + ArabicText.Fold(q ?? "").ToLowerInvariant() + " ";
			if (f.Contains(" بعد بكره ") || f.Contains(" بعد بكرة ") || f.Contains(" بعد غد ")) return (today.AddDays(2), "+2");
			if (f.Contains(" بكره ") || f.Contains(" بكرة ") || f.Contains(" غدا ") || f.Contains(" tomorrow ")) return (today.AddDays(1), "+1");
			if (f.Contains(" اليوم ") || f.Contains(" النهارده ") || f.Contains(" النهاردة ") || f.Contains(" today ")) return (today, "0");
			return (null, "");
		}

		private static readonly System.Text.RegularExpressions.Regex IsoDate =
			new(@"(?<!\d)(\d{4})-(\d{1,2})-(\d{1,2})(?!\d)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		/// <summary>The title with the words that named the due day taken out — they became the date.</summary>
		/// <remarks>
		/// «ZZ تجديد عقد الصيانة بكرة» was saved with «بكرة» in its title AND tomorrow as its due date
		/// (live 2026-12-18): the day said twice, and wrong in the title from the next morning on. Called
		/// only when a day WAS read, so a title that merely contains «اليوم» keeps it when no date came
		/// from it. The words that lead into a date («تستحق في», «بتاريخ», "due on") go with it.
		/// </remarks>
		public static string WithoutDue(string title)
		{
			if (string.IsNullOrWhiteSpace(title)) return title ?? "";
			// matched on a Latin-digit copy (one character for one), cut from the title as written
			var cut = new System.Text.StringBuilder(title);
			foreach (var m in IsoDate.Matches(LatinDigits(title)).Cast<System.Text.RegularExpressions.Match>().Reverse())
				cut.Remove(m.Index, m.Length).Insert(m.Index, " ");
			var t = cut.ToString();
			var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
			var kept = new List<string>();
			for (int i = 0; i < words.Count; i++)
			{
				var bare = ArabicText.Fold(words[i].Trim('،', ',', '.', ':', '؛')).ToLowerInvariant();
				if (bare == "بعد" && i + 1 < words.Count && DueWords.Contains(ArabicText.Fold(words[i + 1].Trim('،', ',', '.')).ToLowerInvariant()))
					continue;
				if (DueWords.Contains(bare)) continue;
				kept.Add(words[i]);
			}
			// a lead-in left hanging at the end, or before a dash, once its date is gone
			while (kept.Count > 0 && DueLeadIns.Contains(ArabicText.Fold(kept[^1].Trim('،', ',', '.', ':')).ToLowerInvariant()))
				kept.RemoveAt(kept.Count - 1);
			var joined = string.Join(' ', kept);
			foreach (var lead in DueLeadIns)
				joined = System.Text.RegularExpressions.Regex.Replace(joined, @"(?:^|\s)" + System.Text.RegularExpressions.Regex.Escape(lead) + @"\s*(?=[—\-،,]|$)", " ");
			return System.Text.RegularExpressions.Regex.Replace(joined, @"\s{2,}", " ").Trim().Trim('،', ',', '—', '-').Trim();
		}

		/// «٢٠٢٦-٠٨-٠١» and «۲۰۲۶» read as the same digits as 2026-08-01.
		private static string LatinDigits(string s)
		{
			var c = s.ToCharArray();
			for (int i = 0; i < c.Length; i++)
			{
				if (c[i] >= '\u0660' && c[i] <= '\u0669') c[i] = (char)('0' + (c[i] - '\u0660'));
				else if (c[i] >= '\u06F0' && c[i] <= '\u06F9') c[i] = (char)('0' + (c[i] - '\u06F0'));
			}
			return new string(c);
		}

		private static readonly HashSet<string> DueWords = new(StringComparer.Ordinal)
		{
			"بكره", "بكرة", "غدا", "غدًا", "اليوم", "النهارده", "النهاردة", "today", "tomorrow",
		};

		private static readonly string[] DueLeadIns = { "تستحق في", "تستحق", "يستحق في", "بتاريخ", "موعدها", "في", "due on", "due", "on" };

		private static readonly HashSet<string> DayStems = new(
			new[] { "بكرة", "بكره", "غدا", "بعد", "غد", "اليوم", "النهارده", "النهاردة", "today", "tomorrow" }
				.Select(ArabicLexicon.NameSafeStem).Where(s => s.Length > 0), StringComparer.Ordinal);

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoEmployee);
			reading ??= PageReading.Nothing;
			var q = question ?? "";

			// ---- WHO. A pressed choice carries @id; otherwise the name after «لـ / for», else the reader. ----
			var people = await TasksPage.Svc(Sp).ActiveEmployeesAsync(scope.CompanyId);
			(int Id, string Name)? who = null;
			var pressed = System.Text.RegularExpressions.Regex.Match(q, @"@(\d{1,9})");
			if (pressed.Success && int.TryParse(pressed.Groups[1].Value, out var pid))
				who = people.FirstOrDefault(p => p.Id == pid) is var hit && hit.Id == pid ? hit : null;

			var head = q.Split(new[] { ':', '：', '«' }, 2)[0];
			var named = NameAfterMarker(head) ?? reading.Said(AssigneeField.Key);
			if (who == null && !string.IsNullOrWhiteSpace(named))
			{
				var typed = Words(named!).Where(w => !DayStems.Contains(w)).ToList();
				var hits = people.Where(p => AllIn(typed, p.Name)).ToList();
				if (hits.Count == 0)
					return Blocked(FWho, AskText.Of($"لا يوجد موظف نشط باسم «{named}».", $"No active employee is called “{named}”."));
				if (hits.Count > 1)
					return Blocked(FWho, AskText.Of($"أكثر من موظف يطابق «{named}». اختر:", $"More than one employee matches “{named}”. Choose:"),
						hits.Take(12).Select(p => new PageChoice(p.Name, null, null, q.Trim() + " @" + N(p.Id))).ToList());
				who = hits[0];
			}
			who ??= people.FirstOrDefault(p => p.Id == me) is var self && self.Id == me ? self : (me, IsAr ? "أنا" : "Me");

			// ---- WHAT. The words after a colon or inside «», else the reader's title, else what is left. ----
			string title = TitleOf(q) ?? reading.Said(TitleField.Key) ?? Leftover(q, named);
			title = title.Trim().Trim('.', '،', ',');
			var (due, _) = DueIn(q, DateTime.Today);
			if (due != null) title = WithoutDue(title);
			if (title.Length < 3)
				return Blocked(FTitle, AskText.Of("ما عنوان المهمة؟ اكتبه بعد نقطتين، مثل: «أنشئ مهمة لأحمد: مراجعة العقد».",
					"What is the task? Put it after a colon, e.g. “Create a task for Ahmed: review the contract”."));

			var f = " " + ArabicText.Fold(q).ToLowerInvariant() + " ";
			bool urgent = UrgentWords.Any(w => f.Contains(" " + ArabicText.Fold(w) + " "));
			var w0 = who.Value;

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					// «مسندة إلى»: the clitic «لـ» fused onto a name that starts with alif read «لـاحمد» (live 2026-12-18).
					$"ستُنشأ مهمة «{title}» مسندة إلى {w0.Name}" + (due == null ? "" : $"، تستحق في {due:yyyy-MM-dd}") + ".",
					$"A task “{title}” will be created for {w0.Name}" + (due == null ? "" : $", due {due:yyyy-MM-dd}") + "."),
				Fields = new List<PagePlanField>
				{
					new("title", FTitle, title),
					new("assignee", FWho, w0.Name, Initials: string.Concat(w0.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(s => s[0]))),
					new("due", FDue, due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? (IsAr ? "بلا تاريخ" : "No date")),
					new("priority", FPriority, urgent ? (IsAr ? "عاجلة" : "Urgent") : (IsAr ? "عادية" : "Normal")),
				},
				Parameters = new Dictionary<string, string?>
				{
					["title"] = title,
					["assignee"] = N(w0.Id),
					["due"] = due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					["priority"] = urgent ? "Urgent" : "Normal",
				},
			};
		}

		/// The text after a colon, or inside «», when the person marked the title that way.
		internal static string? TitleOf(string q)
		{
			var guil = System.Text.RegularExpressions.Regex.Match(q, "«([^»]{2,})»");
			if (guil.Success) return guil.Groups[1].Value;
			int c = q.IndexOfAny(new[] { ':', '：' });
			if (c >= 0 && c < q.Length - 1)
			{
				var rest = q[(c + 1)..];
				// A trailing day word belongs to the due date, not the title.
				foreach (var d in new[] { "بعد بكرة", "بعد بكره", "بعد غد", "بكرة", "بكره", "غدا", "اليوم", "النهارده", "tomorrow", "today" })
					if (rest.TrimEnd().EndsWith(" " + d, StringComparison.OrdinalIgnoreCase))
						rest = rest.TrimEnd()[..^(d.Length + 1)];
				return rest.Trim();
			}
			return null;
		}

		/// The name after «لـ», «ل», «إلى», «for» or «to», up to the end of that clause.
		internal static string? NameAfterMarker(string head)
		{
			var words = head.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i < words.Length; i++)
			{
				var w = words[i];
				string? first = null;
				if (ForMarkers.Contains(w, StringComparer.OrdinalIgnoreCase) && i + 1 < words.Length) { first = words[++i]; }
				else if (w.StartsWith("لـ", StringComparison.Ordinal) && w.Length > 2) first = w[2..];
				else if (w.StartsWith("ل", StringComparison.Ordinal) && w.Length > 3 && i > 0
					&& ArabicText.Fold(words[i - 1]).Contains("مهم", StringComparison.Ordinal)) first = w[1..];
				if (first == null) continue;
				var name = new List<string> { first };
				// A second word joins the name unless it is a day word or the title begins.
				if (i + 1 < words.Length && !DayStems.Contains(ArabicLexicon.NameSafeStem(words[i + 1])))
					name.Add(words[i + 1]);
				return string.Join(" ", name);
			}
			return null;
		}

		/// No colon and no reader: the sentence minus the command, the name and the day words.
		private string Leftover(string q, string? named)
		{
			var drop = new HashSet<string>(StringComparer.Ordinal);
			foreach (var k in Keywords) foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var s in DayStems) drop.Add(s);
			foreach (var s in ArabicLexicon.NameSafeStems(named ?? "")) drop.Add(s);
			foreach (var s in UrgentWords.SelectMany(ArabicLexicon.NameSafeStems)) drop.Add(s);
			var kept = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => { var s = ArabicLexicon.NameSafeStem(w); return s.Length > 0 && !drop.Contains(s) && !ForMarkers.Contains(w); });
			return string.Join(" ", kept);
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return new PageDone(false, NoEmployee, "no_employee");
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("assignee"), out var assignee) || string.IsNullOrWhiteSpace(p.GetValueOrDefault("title")))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			DateTime? due = DateTime.TryParseExact(p.GetValueOrDefault("due"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
			var (ok, err, id) = await TasksPage.Svc(Sp).SaveAsync(scope.CompanyId, new TaskSaveInput
			{
				Title = p["title"]!,
				AssigneeEmployeeId = assignee,
				DueDate = due,
				Priority = p.GetValueOrDefault("priority") ?? "Normal",
			}, me);
			return ok
				? new PageDone(true, AskText.Of($"أُنشئت المهمة «{p["title"]}».", $"Task “{p["title"]}” created."), null, id, "/Tasks/Detail/" + N(id))
				: new PageDone(false, AskText.Of($"لم تُنشأ المهمة: {err}", $"Not created: {err}"), err);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. «خلّصت مهمة مراجعة العقد»
	// -------------------------------------------------------------------------------------------------
	public sealed class TaskCompleteAction : TaskActBase
	{
		public TaskCompleteAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "tasks.complete";
		/// OFFERED to whoever may read the list; `complete` is asked of the TASK, in plan and run. See the header.
		public override string Action => TasksActions.Read;
		/// A completed task is reopened from the same screen.
		public override PageUndo Undo => PageUndo.Reversible;
		public override AskText Title => AskText.Of("إنجاز مهمة", "Complete a task");
		public override AskText Example => AskText.Of("خلّصت مهمة مراجعة العقد", "I finished the contract review task");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"خلصت مهمة", "خلصت", "انجزت", "أنجزت", "انهيت", "أنهيت", "علم منجزة", "اقفل المهمة", "اغلق المهمة", "تمت المهمة",
			"complete", "mark done", "finished", "done with", "close the task",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("ابحث عن المهمة في «مهامي».", "Find the task in “My tasks”."),
			AskText.Of("غيّر حالتها إلى «منجزة».", "Change its status to “Done”."),
		};

		private static readonly PageField TaskField = new("task", AskText.Of("المهمة", "Task"),
			AskText.Of("عنوان المهمة أو جزء منه كما قاله الشخص. لا تخترع عنوانًا.",
				"The task's title, or part of it, as the person said it. Never invent one. Example: in «خلصت مهمة تحديث قائمة الأسعار» it is «تحديث قائمة الأسعار»."));
		public override IReadOnlyList<PageField> Reads => new[] { TaskField };

		private static readonly AskText FTask = AskText.Of("المهمة", "Task");

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoEmployee);
			reading ??= PageReading.Nothing;
			var q = question ?? "";

			var open = (await TasksPage.Svc(Sp).GetTasksAsync(scope.CompanyId, "mine", me, null, null, null, 1, 200))
				.Where(t => t.Status != TaskStatuses.Done).ToList();

			var marked = System.Text.RegularExpressions.Regex.Match(q, @"#(\d{1,9})");
			List<TaskRowDto> hits;
			string typed;
			if (marked.Success && int.TryParse(marked.Groups[1].Value, out var tid))
			{
				hits = open.Where(t => t.Id == tid).ToList();
				typed = "#" + N(tid);
			}
			else
			{
				var drop = new HashSet<string>(StringComparer.Ordinal);
				foreach (var k in Keywords) foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
				foreach (var s in ArabicLexicon.NameSafeStems("مهمة المهمة task")) drop.Add(s);
				var words = Words(q).Where(w => !drop.Contains(w)).ToList();
				typed = string.Join(" ", words);
				hits = open.Where(t => AllIn(words, t.Title + " " + t.TitleAr + " " + (t.TitleEn ?? ""))).ToList();
				if (hits.Count != 1 && reading.Said(TaskField.Key) is { Length: > 1 } said)
				{
					var w2 = Words(said).Where(w => !drop.Contains(w)).ToList();
					var narrowed = open.Where(t => AllIn(w2, t.Title + " " + t.TitleAr + " " + (t.TitleEn ?? ""))).ToList();
					if (narrowed.Count == 1) hits = narrowed;
				}
			}

			IReadOnlyList<PageChoice> Offer(IEnumerable<TaskRowDto> rows) => rows
				.OrderBy(t => t.DueDate ?? DateTime.MaxValue).Take(12)
				.Select(t => new PageChoice(t.Title, t.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					t.AssigneePhoto, Keywords.First() + " #" + N(t.Id))).ToList();

			if (open.Count == 0)
				return Blocked(FTask, AskText.Of("لا مهام مفتوحة في قائمتك.", "There are no open tasks on your list."));
			if (hits.Count == 0)
				return Blocked(FTask, typed.Length < 2
					? AskText.Of("أي مهمة أنجزت؟", "Which task did you finish?")
					: AskText.Of($"لا مهمة مفتوحة في قائمتك تطابق «{typed}». اختر:", $"No open task on your list matches “{typed}”. Choose:"),
					Offer(open));
			if (hits.Count > 1)
				return Blocked(FTask, AskText.Of($"أكثر من مهمة تطابق «{typed}». اختر:", $"More than one task matches “{typed}”. Choose:"), Offer(hits));

			var t = hits[0];
			// THE ROW'S OWN AUTHORITY — the same TaskGateAsync(Complete, id) the screen asks.
			if (!await MayAsync(ctx, TasksActions.Complete, t.Id, ct))
				return Blocked(FTask, AskText.Of("لا تملك صلاحية إنجاز هذه المهمة.", "You may not complete this task."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of($"ستصبح مهمة «{t.Title}» منجزة.", $"“{t.Title}” will be marked done."),
				Fields = new List<PagePlanField>
				{
					new("task", FTask, t.Title, Detail: t.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
					new("assignee", AskText.Of("المكلَّف", "Assignee"), t.AssigneeName, Photo: t.AssigneePhoto),
				},
				Parameters = new Dictionary<string, string?> { ["taskId"] = N(t.Id), ["title"] = t.Title },
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return new PageDone(false, NoEmployee, "no_employee");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("taskId"), out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			// ASKED AGAIN, NOT REMEMBERED. The plan may be minutes old; the task may have moved.
			if (!await MayAsync(ctx, TasksActions.Complete, id, ct))
				return new PageDone(false, AskText.Of("لا تملك صلاحية إنجاز هذه المهمة. لم يُنفَّذ شيء.", "You may not complete this task. Nothing was done."), "forbidden");

			var title = plan.Parameters.GetValueOrDefault("title") ?? "";
			var (ok, err) = await TasksPage.Svc(Sp).ChangeStatusAsync(scope.CompanyId, id, TaskStatuses.Done, me);
			return ok
				? new PageDone(true, AskText.Of($"أصبحت مهمة «{title}» منجزة.", $"“{title}” is done."), null, id, "/Tasks/Detail/" + N(id))
				: new PageDone(false, AskText.Of($"لم تُنجَز المهمة: {err}", $"Not completed: {err}"), err);
		}
	}
}
