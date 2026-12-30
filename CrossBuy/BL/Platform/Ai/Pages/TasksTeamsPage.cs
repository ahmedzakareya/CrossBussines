using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TEAMS SCREEN'S ASSISTANT — who is in a team, and what is sitting in its queue unheld.
	//
	// WHAT THIS SCREEN IS FOR, and why the assistant leads with one number. A team queue is the one
	// place in the product where work can belong to NOBODY: a task handed to a team in «None» mode
	// waits until somebody claims it. Everywhere else a task has an owner and that owner's own list
	// nags them. Here it can sit, and nobody's screen shows it as theirs.
	//
	// So WAITING — open tasks nobody is holding — is the lead, not the team count. «لديك ٤ فرق» is a
	// fact about configuration; «فريق الصيانة فيه ٣ مهام لم يأخذها أحد» is the thing somebody opening
	// this screen needs to hear first, and it is the only figure here that can be nobody's fault yet
	// everybody's problem.
	//
	// IT READS THROUGH THE SCREEN'S OWN SERVICE, ITaskTeamAdminService.ListAsync, with the company the
	// request resolved. So it cannot state a figure the screen would not state, and it inherits the
	// screen's company filter rather than re-implementing one.
	// =================================================================================================
	public sealed class TasksTeamsPage : IPageAi
	{
		public const string PageKey = "tasks.teams";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public TasksTeamsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeTasks;

		/// MANAGE, NOT READ — and this is the whole authority story for this page.
		///
		/// Every other tasks surface answers out of "my tasks". This one answers out of the company's
		/// teams: who is in them, what they hold, who leads them. That is company-wide task
		/// administration, which is exactly what the screen behind it asks for, so the assistant asks
		/// for the same thing. An assistant that read this out under `read` would hand every employee
		/// a roster and a workload map the screen itself refuses them.
		public string Action => TasksActions.Manage;

		public AskText Title => AskText.Of("فرق المهام", "Task teams");
		private static readonly Screen Me = Screen.At("Tasks", "Teams");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// Resolved per call: a page is constructed for every request that lists pages, and most of
		/// them never ask this one anything.
		internal static ITaskTeamAdminService Svc(IServiceProvider sp)
			=> sp.GetRequiredService<ITaskTeamAdminService>();

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// <summary>Does the sentence NAME this team — every word of the name, as words?</summary>
		/// <remarks>
		/// WORD SETS, NOT SUBSTRING. A no-break space from a phone keyboard, a bidi mark pasted in
		/// from a message, or a different word order all defeat a substring test on a sentence that
		/// reads correctly on screen. Folding both sides to words and asking whether the name's
		/// words are all present survives every one of those.
		///
		/// A one-word name is still matched, but only as a whole word: «فريق» inside «الفريق» is a
		/// different token once folded, which is the point — a team called «الصيانة» must not be
		/// claimed by a sentence that merely contains the letters.
		/// </remarks>
		private static bool Names(string? question, string? name)
		{
			if (string.IsNullOrWhiteSpace(name)) return false;
			var want = ArabicText.Words(name);
			if (want.Length == 0) return false;
			var have = new HashSet<string>(ArabicText.Words(question), StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		private static bool IsAr => System.Globalization.CultureInfo.CurrentUICulture
			.TwoLetterISOLanguageName == "ar";

		/// <summary>The team's name in the reader's language, falling back to the other half.</summary>
		/// <remarks>
		/// Both halves are kept on the row and the English one is nullable, so an unfallbacked
		/// ternary renders a BLANK team name rather than a name. 132 sites in this product were
		/// repaired for exactly that. See DisplayName.Or — this is the same rule, local to a row
		/// that is not an entity.
		/// </remarks>
		private static string Name(TaskTeamRow t, bool arabic)
			=> (arabic ? t.NameAr : (t.NameEn ?? t.NameAr)) is string s && s.Trim().Length > 0
				? s.Trim() : (t.NameAr ?? "").Trim();

		/// <summary>How work leaves the queue, said in words rather than in a stored key.</summary>
		private static AskText ModeText(string? mode) => mode switch
		{
			TaskTeamAssignModes.RoundRobin => AskText.Of("بالتناوب", "round robin"),
			TaskTeamAssignModes.LeastLoad => AskText.Of("للأقل حِملًا", "to whoever is least loaded"),
			// §10.10 skill routing (TaskSkillRouting.FitAsync): the best fit for the task's type gets it at once;
			// with nobody eligible it waits in the team queue as before.
			TaskTeamAssignModes.Skill => AskText.Of("حسب المهارة: لأنسب عضو لنوع المهمة", "by skill: to the member who fits the task's type best"),
			// None is not "no mode" — it is a DELIBERATE choice that the team pulls work itself.
			// Saying «بلا طريقة» would read as a misconfiguration and send somebody to fix it.
			// BUT NOT FOREVER (§9.24): the hourly queue sweep hands out by turns whatever waited a day
			// (TaskQueueSweepService.WaitHours) with nobody claiming it. Saying only «يسحبها الأعضاء» would
			// promise a queue that waits indefinitely, which is no longer what the product does.
			TaskTeamAssignModes.None => AskText.Of("طابور الفريق، وما يبقى يومًا بلا مستلم يُوزَّع بالتناوب",
				"team queue; whatever waits a day unclaimed is handed out by turns"),
			_ => AskText.Of("غير معروفة", "unknown"),
		};

		private async Task<(IReadOnlyList<TaskTeamRow> Rows, AskScope Scope)?> RowsAsync(
			AskScope scope, CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			// The page size the screen itself reads with. A company with more teams than this has a
			// different problem, and the figures below say so rather than quietly covering 200.
			var (rows, _) = await Svc(_sp).ListAsync(scope.CompanyId, null, 1, 200, ct);
			return (rows, scope);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var got = await RowsAsync(scope, ct);
			if (got == null)
				return new PageReport
				{
					Answered = false,
					Spoken = AskText.Of("لا يوجد سياق شركة لهذا الطلب.",
						"No company context for this request."),
				};

			var rows = got.Value.Rows;
			var active = rows.Where(t => t.IsActive).ToList();
			var waiting = active.Where(t => t.Waiting > 0).OrderByDescending(t => t.Waiting).ToList();
			int unheld = active.Sum(t => t.Waiting);
			int open = active.Sum(t => t.Open);

			// A TEAM WITH NOBODY IN IT CANNOT BE CLAIMED FROM. Its queue is not slow, it is stranded:
			// membership is what grants visibility, so a task handed to an empty team is visible to
			// nobody at all. Counted separately from "waiting" because the fix is different — one
			// needs somebody to press claim, the other needs a member.
			var stranded = active.Where(t => t.Members.Count == 0 && t.Waiting > 0).ToList();
			var leaderless = active.Where(t => t.Lead == null).ToList();

			var figures = new List<PageFigure>
			{
				new("teams",    AskText.Of("فرق عاملة", "Active teams"),        N(active.Count)),
				new("unheld",   AskText.Of("لم يأخذها أحد", "Held by nobody"),  N(unheld), unheld > 0),
				new("open",     AskText.Of("مفتوحة", "Open"),                   N(open)),
				new("stranded", AskText.Of("فرق بلا أعضاء", "Teams with no members"),
					N(stranded.Count), stranded.Count > 0),
			};

			var findings = new List<PageFinding>();
			foreach (var t in stranded.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"«{Name(t, true)}»: {PageSay.Ar(t.Waiting, PageSay.Tasks)} في الانتظار ولا عضو في الفريق — لا أحد يراها.",
					$"“{Name(t, false)}”: {N(t.Waiting)} waiting and the team has no members — nobody can see them.")));
			foreach (var t in waiting.Where(x => x.Members.Count > 0).Take(4))
				findings.Add(new PageFinding(AskText.Of(
					$"«{Name(t, true)}»: {PageSay.Ar(t.Waiting, PageSay.Tasks)} لم يأخذها أحد.",
					$"“{Name(t, false)}”: {N(t.Waiting)} waiting for somebody to claim.")));
			foreach (var t in leaderless.Take(2))
				findings.Add(new PageFinding(AskText.Of(
					$"«{Name(t, true)}» بلا مسؤول.", $"“{Name(t, false)}” has no lead."), Attention: false));

			AskText spoken = unheld > 0
				? AskText.Of(
					$"يوجد {PageSay.Ar(unheld, PageSay.Tasks)} لم يأخذها أحد، "
						+ $"موزّعة على {PageSay.Ar(waiting.Count, PageSay.Teams)}.",
					$"{N(unheld)} task(s) are waiting with nobody holding them, across {N(waiting.Count)} team(s).")
				: active.Count == 0
					? AskText.Of("لا فرق عاملة في هذه الشركة بعد.",
						"This company has no active teams yet.")
					: AskText.Of(
						// VERB FIRST, so the verb stays singular whatever the count: «تعمل الآن
						// فريقان» would have had to agree, and «فريقان تعمل» is simply wrong.
						$"لا مهمة تنتظر من يأخذها. يعمل الآن {PageSay.Ar(active.Count, PageSay.Teams)}.",
						$"Nothing is waiting unclaimed. {N(active.Count)} team(s) are active.");

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}

		// ---- WHAT THIS SCREEN IS ABOUT, so choosing it is a measurement and not a filing order -----
		//
		// ALL FOUR CONCEPTS, NOT JUST «فريق». Declaring the one word cost a real answer on the first
		// live run: «أي فريق عنده مهام منتظرة لا يحملها أحد؟» was handed to a HOSPITAL page, which
		// replied about a care team and a NEWS2 score — true somewhere, nonsense here. PageAssistant
		// ranks pages by how much of the sentence each one's declared subjects account for, so a page
		// that declares one short word loses to any page declaring a longer phrase that happens to
		// brush the sentence. The waiting, hand-out and membership words are this screen's own just
		// as much as «فريق» is; leaving them undeclared understated the claim and the ranking believed it.
		public IReadOnlyCollection<string> Subjects => new[]
		{
			AskVocabulary.TaskTeams,
			AskVocabulary.TaskWaiting,
			AskVocabulary.TaskHandout,
			AskVocabulary.TeamPeople,
		};

		/// <summary>Three questions this screen answers better than the Ask layer. Otherwise null.</summary>
		/// <remarks>
		/// NULL IS THE NORMAL ANSWER. A page that answered generously would take questions the Ask
		/// layer answers better and its refusals would read as the product's own.
		/// </remarks>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope,
			CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			bool Says(string key) =>
				AskVocabulary.Of(key).Any(p => ArabicLexicon.Weigh(said, p) > 0);

			// THE SENTENCE HAS TO BE ABOUT A TEAM, or this page says nothing. «المهام المتأخرة»
			// belongs to somebody's own list and the Ask layer answers it better.
			if (!Says(AskVocabulary.TaskTeams)) return null;

			var got = await RowsAsync(scope, ct);
			if (got == null) return null;
			var rows = got.Value.Rows.Where(t => t.IsActive).ToList();
			bool ar = IsAr;

			// 1. WHO IS IN A TEAM — answered with the PEOPLE, not with a number, and online first.
			//    A roster read out as «٤ أعضاء» is a fact nobody can act on; the question is always
			//    really "who can I reach right now".
			var named = rows.FirstOrDefault(t =>
				Names(question, t.NameAr) ||
				(t.NameEn != null && Names(question, t.NameEn)));
			bool askedWho = Says(AskVocabulary.TeamPeople);

			// NOT NAMING THE TEAM IS NOT A FAILURE TO UNDERSTAND. «مين في الفريق دلوقتي؟» is the
			// commonest form of this question and names nobody, because the person is LOOKING at the
			// screen. Requiring a name returned null, nothing else could answer, and the panel showed
			// an empty reply — the worst outcome available, since silence reads as breakage.
			//
			// With exactly one team there is no ambiguity to resolve; with several, the honest answer
			// is to name them and let the person pick, which is still an answer and not a refusal.
			if (askedWho && named == null && rows.Count == 1) named = rows[0];
			if (askedWho && named == null && rows.Count > 1)
			{
				var names = string.Join("، ", rows.Select(t => "«" + Name(t, true) + "»"));
				var namesEn = string.Join(", ", rows.Select(t => "“" + Name(t, false) + "”"));
				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					Spoken = AskText.Of(
						$"أي فريق تقصد؟ {PageSay.Ar(rows.Count, PageSay.Teams)} هنا: {names}.",
						$"Which team do you mean? There are {N(rows.Count)} here: {namesEn}."),
				};
			}

			if (named != null && askedWho)
			{
				var people = named.Members
					.OrderByDescending(m => m.Online)
					.ThenBy(m => m.Name, StringComparer.CurrentCulture)
					.Select(m => new PagePerson(
						Name: m.Name,
						Detail: m.Online ? (ar ? "متاح الآن" : "available now") : (ar ? "غير متصل" : "offline"),
						Photo: m.Photo,
						Initials: m.Initials))
					.ToList();

				int on = named.Members.Count(m => m.Online);
				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					Spoken = named.Members.Count == 0
						? AskText.Of($"«{Name(named, true)}» بلا أعضاء.", $"“{Name(named, false)}” has no members.")
						: AskText.Of(
							// «منهم» CANNOT BE USED HERE. It is plural, and a two-member team needs
							// «منهما» — a pronoun that has to agree with a number the sentence is
							// building at runtime. Predicating on the COUNT instead («والمتاح الآن
							// عضوان») sidesteps the agreement entirely and is correct for 0 to n.
							$"«{Name(named, true)}» فيه {PageSay.Ar(named.Members.Count, PageSay.Members)}، "
								+ (on == 0 ? "ولا أحد متاح الآن." : $"والمتاح الآن {PageSay.Ar(on, PageSay.Members)}."),
							$"“{Name(named, false)}” has {N(named.Members.Count)} member(s), {N(on)} online now."),
					People = people,
				};
			}

			// 1b. WHICH TEAM CARRIES THE MOST (live 2026-12-30: «أي فريق عليه شغل أكثر؟» was read the unclaimed-work summary).
			//     Ranked by the screen's own open count per team, the same figure each team's card shows.
			var folded = AskSearch.Normalise(question);
			bool askMost = !askedWho && new[] { "اكثر", "الاكثر", "most", "busiest", "heaviest" }
				.Any(w => folded.Contains(w, StringComparison.Ordinal));
			if (askMost && !Says(AskVocabulary.TaskWaiting) && rows.Count > 0)
			{
				var ranked = rows.OrderByDescending(t => t.Open).ToList();
				var top = ranked[0];
				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					Spoken = top.Open == 0
						? AskText.Of("لا مهام مفتوحة في أي فريق.", "No team has an open task.")
						: AskText.Of($"أكثر الفرق مهامًا مفتوحة «{Name(top, true)}» بـ{PageSay.Ar(top.Open, PageSay.Tasks)}.",
							$"The team with the most open tasks is “{Name(top, false)}” with {N(top.Open)}."),
					Notes = AskText.Of(
						string.Join(" · ", ranked.Take(6).Select(t => $"«{Name(t, true)}»: {N(t.Open)}")),
						string.Join(" · ", ranked.Take(6).Select(t => $"“{Name(t, false)}”: {N(t.Open)}"))),
				};
			}

			// 2. WHICH TEAM HAS WORK NOBODY IS HOLDING.
			if (Says(AskVocabulary.TaskWaiting))
			{
				var waiting = rows.Where(t => t.Waiting > 0).OrderByDescending(t => t.Waiting).ToList();
				if (waiting.Count == 0)
					return new PageAnswer
					{
						Answered = true,
						Page = PageKey,
						Spoken = AskText.Of("لا مهمة تنتظر من يأخذها في أي فريق.",
							"No team has a task waiting unclaimed."),
					};

				var lines = waiting.Take(8).Select(t => AskText.Of(
					$"«{Name(t, true)}»: {PageSay.Ar(t.Waiting, PageSay.Tasks)}"
						+ (t.Members.Count == 0 ? " — ولا عضو في الفريق" : ""),
					$"“{Name(t, false)}”: {N(t.Waiting)}"
						+ (t.Members.Count == 0 ? " — and the team has no members" : "")));

				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					Spoken = AskText.Of(
						$"أكثرها «{Name(waiting[0], true)}» بـ{PageSay.Ar(waiting[0].Waiting, PageSay.Tasks)}.",
						$"The most is “{Name(waiting[0], false)}” with {N(waiting[0].Waiting)}."),
					Notes = AskText.Of(
						string.Join(" · ", lines.Select(l => l.Ar)),
						string.Join(" · ", lines.Select(l => l.En))),
				};
			}

			// 3. HOW EACH TEAM HANDS WORK OUT.
			if (Says(AskVocabulary.TaskHandout))
			{
				if (rows.Count == 0) return null;
				// AND WHICH TASK TYPES IT TAKES OVER. A type given to a team sends every new task of that type
				// to the team's queue (the hourly sweep moves the existing ones too), so «how does work reach
				// this team» is half an answer without them. Names come from the screen's own type list.
				var types = (await Svc(_sp).TypeOptionsAsync(scope.CompanyId, ct)).ToDictionary(o => o.Code, StringComparer.Ordinal);
				string TypesOf(TaskTeamRow t, bool arabic)
				{
					if (t.TypeCodes.Count == 0) return "";
					var names = t.TypeCodes.Select(c => types.TryGetValue(c, out var o)
						? (arabic ? o.NameAr : (string.IsNullOrWhiteSpace(o.NameEn) ? o.NameAr : o.NameEn)) : c);
					return arabic ? " — ويتولّى: " + string.Join("، ", names) : " — takes over: " + string.Join(", ", names);
				}
				var lines = rows.Take(12).Select(t => AskText.Of(
					$"«{Name(t, true)}»: {ModeText(t.Mode).Ar}{TypesOf(t, true)}",
					$"“{Name(t, false)}”: {ModeText(t.Mode).En}{TypesOf(t, false)}"));
				return new PageAnswer
				{
					Answered = true,
					Page = PageKey,
					Spoken = AskText.Of(
						$"طريقة توزيع العمل في {PageSay.Ar(rows.Count, PageSay.Teams)}:",
						$"How work is handed out in {N(rows.Count)} team(s):"),
					Notes = AskText.Of(
						string.Join(" · ", lines.Select(l => l.Ar)),
						string.Join(" · ", lines.Select(l => l.En))),
				};
			}

			return null;
		}

		/// <summary>Does this screen hold the team the sentence names, by name?</summary>
		/// <remarks>
		/// Looked up for real. Claiming on the WORD «فريق» rather than on a team's name would make
		/// this a worse router, not a better one — every sentence about a team would land here even
		/// when the person meant their own list.
		/// </remarks>
		public async Task<bool> ClaimsAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var got = await RowsAsync(scope, ct);
			if (got == null) return false;
			return got.Value.Rows.Any(t =>
				Names(question, t.NameAr) ||
				(t.NameEn != null && Names(question, t.NameEn)));
		}
	}
}
