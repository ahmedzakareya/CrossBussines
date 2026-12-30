using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE GATE IN FRONT OF THE PAGE ASSISTANT.
	//
	// Same five steps as AskService, in the same order, for the same reason: company from the
	// server, page from a closed catalogue, authority from the module's OWN access service, then
	// and only then the page. The steps are repeated here rather than shared with AskService
	// because the two catalogues are different shapes — but the ORDER and the deny-by-default are
	// not reinvented, and any change to one must be made to the other.
	//
	// THE ONE THING THIS GATE DOES THAT ASK'S DOES NOT: it runs the authority check TWICE, once to
	// plan and once to run, and the second check does not trust a single byte of the first. The
	// plan id is the only thing that crosses the gap, and it names a plan held on the server.
	// =================================================================================================
	public sealed class PageAssistant : IPageAssistant
	{
		private readonly IRequestCompanyResolver _company;
		private readonly IBusinessContextAccessor _context;
		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IPageAction> _actions;
		private readonly IEnumerable<IModuleAccessService> _modules;
		private readonly IPagePlanStore _plans;
		private readonly IPageRouter? _router;
		private readonly IAskLearning? _learning;
		private readonly IPageReader? _reader;
		private readonly IActBudget? _budget;
		private readonly IAiSkills? _skills;
		private readonly IActCheck? _check;
		private readonly IAiActRunLog? _runs;
		private readonly IAiActPolicyGate? _policy;
		private readonly IScreenChooser? _chooser;
		private readonly ILogger<PageAssistant> _log;

		public PageAssistant(
			IRequestCompanyResolver company,
			IBusinessContextAccessor context,
			IEnumerable<IPageAi> pages,
			IEnumerable<IPageAction> actions,
			IEnumerable<IModuleAccessService> modules,
			IPagePlanStore plans,
			ILogger<PageAssistant> log,
			// OPTIONAL BY DESIGN. A machine with no local model keeps exactly the assistant it has
			// today: the vocabularies answer, nothing refuses, nothing waits on an engine loading.
			IPageRouter? router = null,
			// WHAT IT LEARNED FROM BEING WRONG, and likewise optional: without it this gate behaves
			// exactly as it did before anything was learned — the declared vocabularies, and only
			// those. See AskLearning, and the red line in it.
			IAskLearning? learning = null,
			// THE SENTENCE READER, optional for the same reason as the two above: a machine with no
			// engine keeps the acts' own reading of a sentence, unchanged. See PageReading.
			IPageReader? reader = null,
			// HOW FAR A WRONG IDEA MAY TRAVEL. Optional like the three above, and for a different
			// reason: a build without it behaves as every build before it did — unbounded — so the
			// absence is a missing control rather than a different product. See ActBudget.
			IActBudget? budget = null,
			// SKILLS LOADED FROM DISK, optional like the rest: without them the how-to answer is the
			// acts and screen tasks, exactly as before. A skill only EXPLAINS and points at acts; it
			// runs nothing and grants nothing. See AiSkills.
			IAiSkills? skills = null,
			// THE SECOND READER, optional like the rest: it may only say NO to an act the matcher
			// chose, and without it nothing is checked, exactly as before. See ActCheck.
			IActCheck? check = null,
			// THE DURABLE RECORD (AI-2). Optional in a hand-built test host only; the product registers it, and a
			// test pins that registration, because without it no act is recorded and none is refused for that.
			IAiActRunLog? runs = null,
			// THE ADMINISTRATOR'S CONTROLS (AI-3 + AI-4): on/off per company, act and role, and money ceilings. Optional
			// in a hand-built test host only; the product registers it, and a test pins that registration.
			IAiActPolicyGate? policy = null,
			// WHICH SCREEN ANSWERS, BY MEANING (owner 2026-12-29). Optional: without an engine the word lists decide, as before.
			IScreenChooser? chooser = null)
		{
			_company = company ?? throw new ArgumentNullException(nameof(company));
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_pages = pages ?? throw new ArgumentNullException(nameof(pages));
			_actions = actions ?? throw new ArgumentNullException(nameof(actions));
			_modules = modules ?? throw new ArgumentNullException(nameof(modules));
			_plans = plans ?? throw new ArgumentNullException(nameof(plans));
			_router = router;
			_learning = learning;
			_reader = reader;
			_budget = budget;
			_skills = skills;
			_check = check;
			_runs = runs;
			_policy = policy;
			_chooser = chooser;
			_log = log;
		}

		private static readonly AskText NoCompany = AskText.Of(
			"لا توجد شركة محدَّدة لهذا الطلب، ولا أقرأ شيئًا بدونها.",
			"No company is resolved for this request, and nothing is read without one.");

		private static readonly AskText NotPermitted = AskText.Of(
			"لا تملك صلاحية هذا الإجراء. لم يُنفَّذ شيء.",
			"You do not hold the authority for this. Nothing was done.");

		private static readonly AskText NotUnderstood = AskText.Of(
			"لم أفهم ما تريد تنفيذه هنا. ما أستطيع تنفيذه على هذه الشاشة محدود بقائمة معروفة، ولا أخمّن.",
			"I did not understand what you want done here. What I can do on this screen is a defined"
			+ " list, and I do not guess.");

		private static readonly AskText PlanGone = AskText.Of(
			"انتهت صلاحية هذه الخطة. أعد الطلب لتُبنى من جديد على حالة الشاشة الآن.",
			"This plan has expired. Ask again so it is rebuilt against the screen as it stands now.");

		private static readonly AskText NoRecord = AskText.Of(
			"تعذّر تسجيل هذا الإجراء في سجل أعمال المساعد، فلم يُنفَّذ شيء. يمكن إتمامه من شاشته.",
			"This act could not be written to the assistant's record, so nothing was done. It can be done on its own screen.");

		private static readonly AskText NotReady = AskText.Of(
			"الخطة غير مكتملة. صحّح ما تحته خط أحمر ثم أعد الطلب.",
			"The plan is incomplete. Correct what is marked beneath its field, then ask again.");

		// ---- the five steps, once, for both phases ------------------------------------------------

		/// The scope this caller holds for one module action, or null when they hold none. Null is
		/// the ONLY refusal shape: a module that is not registered answers nobody, rather than
		/// falling through to "no check was possible, so allow".
		private async Task<AskScope?> ScopeAsync(string moduleScope, string action, CancellationToken ct)
		{
			var resolution = await _company.ResolveAsync(cancellationToken: ct);
			if (!resolution.Ok) return null;

			var module = _modules.FirstOrDefault(m =>
				string.Equals(m.Scope, moduleScope, StringComparison.OrdinalIgnoreCase));
			if (module == null)
			{
				_log?.LogWarning(
					"Page assistant names module {Module}, which has no registered access service. Refusing.",
					moduleScope);
				return null;
			}

			BusinessContext? context = await _context.GetCurrentAsync(ct);

			// A SELF-SERVICE SURFACE ASKS ABOUT THE CALLER, NOT ABOUT NOBODY. HR answers its self-service
			// action ("employee-request") yes about yourself and no with no subject named — by design, so a
			// self-service right can never be read as reach over others. Asked with target: null, a leave
			// request act would be hidden from every employee. `self:` names the caller as the subject; it
			// widens nothing, because the module answers the same question the People screen asks.
			PermissionTarget? target = null;
			if (PageAuthority.IsSelf(action, out var bare))
			{
				if (context is not { CompanyId: > 0 } || context.EmployeeId is not int me || me <= 0) return null;
				target = PermissionTarget.ForSubjectEmployee(me, context.CompanyId);
				action = bare;
			}
			if (!await module.CanAsync(context, action, target: target, cancellationToken: ct)) return null;

			return new AskScope
			{
				CompanyId = resolution.CompanyId,
				Roles = await module.RolesAsync(context, ct),
				Granted = new[] { action },
			};
		}

		// ---- reporting ----------------------------------------------------------------------------

		public async Task<PageReport> ReportAsync(string page, CancellationToken ct = default)
		{
			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return PageReport.Refuse(AskRefusal.NotUnderstood, NotUnderstood);

			var scope = await ScopeAsync(surface.Module, surface.Action, ct);
			if (scope == null)
			{
				var why = (await _company.ResolveAsync(cancellationToken: ct)).Ok
					? AskRefusal.NotPermitted : AskRefusal.NoCompany;
				return PageReport.Refuse(why, why == AskRefusal.NoCompany ? NoCompany : NotPermitted);
			}

			return await surface.ReportAsync(scope, ct);
		}

		// ---- what the screen can say about itself ------------------------------------------------------

		public async Task<bool> ClaimsAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return false;
			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return false;

			// THROUGH THE SAME GATE AS AN ANSWER. Asking a screen whether it holds a named record is
			// a READ of that screen’s rows, and a read without a resolved company and a checked
			// permission is the one thing this layer exists to make impossible. A screen the person
			// may not read may not claim their sentence either.
			var scope = await ScopeAsync(surface.Module, surface.Action, ct);
			if (scope == null) return false;

			try { return await surface.ClaimsAsync(question, scope, ct); }
			catch (OperationCanceledException) { throw; }
			catch (Exception e)
			{
				// A SCREEN THAT FALLS OVER WHILE BEING ASKED DOES NOT CLAIM. The router’s own answer
				// then stands, which is where the sentence was going anyway.
				_log?.LogWarning(e, "The {Page} screen could not say whether it holds this subject.", page);
				return false;
			}
		}

		public async Task<PageAnswer?> AnswerAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return null;

			// Through the SAME gate a report goes through. A page answering about itself is still a
			// read, and a read without a resolved company and a checked permission is the thing this
			// layer exists to make impossible.
			var scope = await ScopeAsync(surface.Module, surface.Action, ct);
			if (scope == null) return null;

			// STAMPED HERE, WHERE THE PAGE IS KNOWN FOR CERTAIN, rather than asked of each page.
			// The gate just looked this surface up by key; a page reporting its own identity could
			// report the wrong one, and the one time it mattered nobody would be checking.
			var said = Settled(await surface.AnswerAsync(question, scope, ct), surface.Page);
			if (said is { Answered: true })
				// IT WORKED. If this visit was refused a moment ago, that refused wording meant
				// THIS screen — which is the whole of what is learned here.
				_learning?.Did(surface.Page, surface.Page, LessonKind.Ask);
			return said == null ? null : said with { Page = surface.Page };
		}

		/// <inheritdoc />
		public async Task<ScreenChoice> ChooseScreenAsync(string? page, string question, CancellationToken ct = default)
		{
			if (_chooser == null || string.IsNullOrWhiteSpace(question)) return ScreenChoice.NotRun;
			return await _chooser.ChooseAsync(question, page, ct);
		}

		/// <summary>A screen's report said as an answer: its sentence, its figures and its findings, in the reply language.
		/// Through the same gate as the report itself (ReportAsync re-derives the scope).</summary>
		private async Task<PageAnswer?> ReportAnswerAsync(string page, CancellationToken ct)
		{
			var report = await ReportAsync(page, ct);
			if (!report.Answered) return null;
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			string S(AskText? t) => t == null ? "" : (ar ? t.Ar : t.En);
			var facts = report.Figures.Select(f => $"{S(f.Label)}: {f.Value}")
				.Concat(report.Findings.Take(5).Select(f => "- " + S(f.Text)))
				.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
			if (report.Spoken == null && facts.Count == 0) return null;
			return new PageAnswer { Answered = true, Page = page, Spoken = report.Spoken, Facts = facts };
		}

		/// <inheritdoc />
		public AskText? TitleOf(string? page) =>
			_pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase))?.Title;

		/// <inheritdoc />
		public async Task<PageAnswer?> AnswerAnywhereAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;

			// THE ENGINE CHOOSES THE SCREEN BY MEANING, WHEN IT CAN (owner 2026-12-29: «الإجابات في معظم الأحيان لا
			// علاقة لها بالأسئلة»). The word lists below gave patient bills for «كم فاتورة مبيعات اليوم؟» because the
			// bills screen is titled «الفواتير». The chosen screen answers under its own gate; "none" means no screen
			// goes hunting — only a screen holding a record the sentence names (a patient's name at the desk) may
			// still answer. No engine → the word lists, exactly as before.
			var choice = await ChooseScreenAsync(page, question, ct);
			if (choice.Ran)
			{
				if (choice.Page != null)
				{
					var chosen = await AnswerAsync(choice.Page, question, ct);
					if (chosen is { Answered: true }) return chosen;

					// THE RIGHT SCREEN WITH NO ANSWER OF ITS OWN SPEAKS ITS REPORT. 45 of 80 screens declare no AnswerAsync
					// at all — «كم يوم إجازة باقي لي؟» was routed to «إجازاتي» and came back as "no answer", with the balance
					// sitting in that screen's report. Chosen by meaning, the report is about what was asked; it is the
					// screen's own figures, said as they are, and the caller names the screen it came from.
					//
					// ONLY WHEN THE WORDS AGREE WITH THE ENGINE. A wrong choice («ما أوامر البيع التي لم تُشحن؟» → the sales
					// reps) would otherwise read out a whole unrelated report. The report is said when the sentence also names
					// that screen or one of its subjects; otherwise the caller says honestly that no answer came back.
					//
					// OR WHEN BOTH READINGS AGREE (2026-12-30). Measured live on the development set, 37 of 177 questions came
					// back with nothing: the right screen was chosen, had no answer of its own, and the words did not match
					// its vocabulary («ما الأصناف التي قاربت على النفاد؟» → the stock screen). Two readings in two orders that
					// name the same screen were wrong 3 times in 60 on the held-out set — trusted enough to read its report.
					var picked = _pages.FirstOrDefault(p => string.Equals(p.Page, choice.Page, StringComparison.OrdinalIgnoreCase));
					if (picked != null && (choice.Agreed || Names(question, picked) > 0 || Claims(ArabicLexicon.Said(question), picked) > 0)
						&& await ReportAnswerAsync(choice.Page, ct) is PageAnswer told) return told;

					// THE SECOND READING GETS ITS TURN (AI plan, phase 1, owner 2026-12-30 «نعم»). With the catalogue read in two
					// orders, a disagreement means one of the two is right in 17 of 21 measured cases. When the first screen has
					// nothing to say, the other reading's screen is asked the same way, under its own gate, words and all.
					if (choice.Uncertain && choice.Alternative != ScreenChooser.None
						&& _pages.FirstOrDefault(p => string.Equals(p.Page, choice.Alternative, StringComparison.OrdinalIgnoreCase)) is IPageAi other)
					{
						var second = await AnswerAsync(other.Page, question, ct);
						if (second is { Answered: true }) return second;
						if ((Names(question, other) > 0 || Claims(ArabicLexicon.Said(question), other) > 0)
							&& await ReportAnswerAsync(other.Page, ct) is PageAnswer heard) return heard;
					}
				}
				// THE SCREEN IN FRONT OF THEM KEEPS ITS OWN ANSWER. Measured: with "none" blocking it, «ما رصيد الصندوق؟»
				// on the accounting screen lost its correct figure. A screen answering from its own rows, on itself,
				// is not the defect this guards against — another screen answering was.
				if (!string.IsNullOrWhiteSpace(page) && !string.Equals(page, choice.Page, StringComparison.OrdinalIgnoreCase))
				{
					var own = await AnswerAsync(page, question, ct);
					if (own is { Answered: true }) return own;
				}
				foreach (var holder in _pages.OrderByDescending(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase)))
				{
					if (string.Equals(holder.Page, choice.Page, StringComparison.OrdinalIgnoreCase)) continue;
					if (!await ClaimsAsync(holder.Page, question, ct)) continue;
					var held = await AnswerAsync(holder.Page, question, ct);
					if (held is { Answered: true }) return held;
				}
				return null;
			}

			// THE SCREEN IN FRONT OF THEM GETS FIRST REFUSAL — UNLESS THE SENTENCE NAMES ANOTHER.
			//
			// «مين مستني» means this queue here, and that privilege is right. But it was
			// UNCONDITIONAL, and a screen will answer anything its vocabulary touches: «محتاج
			// تقرير مبيعات» on the stock screen matched «تقرير» — which lives in the
			// needs-attention vocabulary — and the owner asked for a SALES report and was read the
			// stock figures back, expiry and out-of-stock and all.
			//
			// So the privilege now has to survive the same test as everything else in this layer:
			// the screen you are standing on answers first unless another screen's OWN declared
			// subjects account for more of the sentence. «مبيعات» is the selling screen's word and
			// no part of the store's, so the selling screen is asked first; «مين مستني» names
			// nobody's subject in particular, so the screen in front of them keeps it.
			var said0 = ArabicLexicon.Said(question);
			var self = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			int mineClaim = self == null ? 0 : Claims(said0, self);
			// UNLESS THIS SCREEN HOLDS THE RECORD THE SENTENCE NAMES — the same evidence the plan door already
			// lets outrank the router (IPageAi.ClaimsAsync). «ما حالة مهمة ZZ تجديد عقد الصيانة؟» on /Tasks
			// went to the radiology rooms on «الصيانة» (live 2026-12-18), with the named task held right here.
			// Asked through ClaimsAsync, so the claim is a read under this screen's own gate.
			bool someoneElseOwnsIt = !await ClaimsAsync(page, question, ct) && _pages.Any(p =>
				!string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase) && Claims(said0, p) > mineClaim);

			if (!someoneElseOwnsIt)
			{
				var here = await AnswerAsync(page, question, ct);
				if (here is { Answered: true }) return here;
			}

			// THE SCREEN THE SENTENCE NAMES GOES NEXT, AND THAT ORDER IS NOT A PREFERENCE.
			//
			// The hospital says "what is waiting" with the same words everywhere — it is a queue of
			// prescriptions at a counter, of orders at a bench, of doses on a ward and of money at
			// a till. Whichever page was registered first therefore answered all of them: asked at
			// reception «ايه اللي مستني في المختبر» — in the LAB — the desk replied with the
			// pharmacy's queue, confidently and about the wrong department.
			//
			// Registration order is not a fact about the question, so it must not decide the
			// answer. What IS a fact about the question is that it named a screen. A page whose
			// own title appears in the sentence is asked before the pages that do not, and nothing
			// else changes: each one still re-derives its own gate, and a page that was named but
			// has nothing to say falls through to the rest exactly as before.
			// AND AFTER THE NAMED ONE, THE ONE THE SENTENCE IS ABOUT.
			//
			// Ordering by title alone left every question that names NO screen to be decided by
			// registration order, which is not a fact about the question. «ايه المتأخر في النتائج»
			// was answered by the ward — "no dose is overdue" — because the ward claims «متأخر» and
			// was simply registered earlier than the lab, which claims «النتائج». True sentence,
			// wrong subject, and indistinguishable to the reader from an answer.
			//
			// So a page is now preferred by how much of THIS sentence its own declared subjects
			// account for, with the title still outranking that: naming a screen is the strongest
			// statement about where you want to be looking.
			//
			// AND A SCREEN THE SENTENCE DOES NOT TOUCH IS NEVER ASKED (owner 2026-12-29: «الإجابات في
			// معظم الأحيان لا علاقة لها بالأسئلة»). This loop used to keep pages that claim nothing,
			// "asked last instead of never" — and the first of them with an unguarded answer won. The
			// tooth-notation page ends with an unconditional sentence, so «ما رصيد الصندوق؟» on the task
			// and accounting screens, «كم موظف عندنا؟» on the stock screen and «ما الصفقات المفتوحة؟»
			// on CRM were all answered with how this facility numbers teeth. A page now qualifies by its
			// title, by its declared subjects, or by holding a record the sentence names. Nothing
			// qualifies → no answer here, and the caller says where the subject lives or that it is
			// not known, which is true, instead of a fluent sentence about something else.
			var said = ArabicLexicon.Said(question);
			foreach (var other in _pages
				.OrderByDescending(p => Names(question, p))
				.ThenByDescending(p => Claims(said, p)))
			{
				if (string.Equals(other.Page, page, StringComparison.OrdinalIgnoreCase)) continue;
				if (Names(question, other) == 0 && Claims(said, other) == 0
					&& !await ClaimsAsync(other.Page, question, ct)) continue;

				// EACH PAGE'S OWN GATE, RE-DERIVED. Reaching the pharmacy's answer from the desk
				// does not borrow the desk's authority: the pharmacy page resolves the company and
				// checks its own module action, and a caller without it gets silence from that page
				// and keeps looking. Widening what may be ASKED is not widening what may be READ.
				var scope = await ScopeAsync(other.Module, other.Action, ct);
				if (scope == null) continue;

				var answer = Settled(await other.AnswerAsync(question, scope, ct), other.Page);
				if (answer is { Answered: true })
				{
					_learning?.Did(other.Page, other.Page, LessonKind.Ask);
					return answer with { Page = other.Page };
				}
			}

			// NOBODY ELSE COULD ANSWER AFTER ALL. The screen in front of them was skipped above
			// because another page claimed the sentence more strongly; that page then had nothing
			// to say. Giving this screen its turn now is strictly better than returning null —
			// being sent away by a screen that WOULD have answered is the failure this ordering
			// exists to prevent, and it must not create a new one on the way past.
			if (someoneElseOwnsIt)
			{
				var late = await AnswerAsync(page, question, ct);
				if (late is { Answered: true }) return late;
			}
			return null;
		}

		/// <summary>A page that produced words has answered, whether or not it said so.</summary>
		/// <remarks>
		/// `PageAnswer.Answered` defaults to FALSE, so a page that builds a perfectly good reply and
		/// forgets one line has it thrown away — and thrown away SILENTLY, because "no answer" is a
		/// legitimate and common thing for a page to say. The task-teams screen shipped like that:
		/// all five of its replies were discarded, the sentence fell through to other screens, and a
		/// question about a task queue was answered by a hospital ward about a NEWS2 score. Nothing
		/// logged, nothing threw, and the reply on the screen was a confident true sentence about
		/// the wrong subject — the hardest kind of defect to see.
		///
		/// RETURNING NULL IS HOW A PAGE DECLINES. There is no meaning left for "here are my words,
		/// but I did not answer": if a page built a spoken line, people and facts, it answered. So
		/// the contradiction is resolved in favour of the words, and the page's omission is LOGGED
		/// rather than silently repaired, because the next page to do this should be found by its
		/// author and not by a screenshot.
		/// </remarks>
		private PageAnswer? Settled(PageAnswer? answer, string page)
		{
			if (answer == null || answer.Answered) return answer;
			bool hasWords = !string.IsNullOrWhiteSpace(answer.Spoken?.Ar)
				|| !string.IsNullOrWhiteSpace(answer.Spoken?.En)
				|| answer.People.Count > 0
				|| answer.Facts.Count > 0;
			if (!hasWords) return answer;

			_log?.LogWarning(
				"Page {Page} returned an answer without setting Answered; it was about to be discarded. "
				+ "Set Answered = true on every PageAnswer a page returns, or return null to decline.", page);
			return answer with { Answered = true };
		}

		/// <summary>How much of the sentence this screen's own subjects account for.</summary>
		/// <remarks>
		/// Weighed on the same scale as everything else in this layer — ArabicLexicon.Weigh, where a
		/// longer phrase outranks a shorter one — so "it matched two words" beats "it matched one"
		/// and the numbers are comparable with the title's. A page that declares no subjects scores
		/// zero and keeps its old position at the back, never a worse one.
		/// </remarks>
		private int Claims(HashSet<string> said, IPageAi page)
		{
			int best = 0;
			foreach (var subject in page.Subjects)
				foreach (var phrase in AskVocabulary.Of(subject))
					best = Math.Max(best, ArabicLexicon.Weigh(said, phrase));

			// AND THE WORDINGS IT LEARNED FOR THIS SCREEN, weighed on the same scale as the declared
			// ones because they are the same kind of claim: this screen is what that sentence was
			// about. Only phrases that came into force are here, and on the read side that happens
			// without a person — see AskLearning's red line for why that is safe HERE and nowhere
			// else: the most a wrong one can do is make a screen answer that names itself in the
			// answer, under its own permission, having written nothing.
			if (_learning != null)
				foreach (var phrase in _learning.PhrasesFor(page.Page))
					best = Math.Max(best, ArabicLexicon.Weigh(said, phrase));
			return best;
		}

		/// <summary>How strongly the sentence names this screen, by the screen's own title.</summary>
		/// <remarks>
		/// The TITLE rather than a second list of words beside it: «الصيدلية» and «المختبر» are
		/// what each page already calls itself on its own tab, so there is nothing here to drift.
		/// Weighed rather than matched so that a longer name outranks a shorter one, and stemmed
		/// on both sides so the definite article does not decide it.
		/// </remarks>
		private static int Names(string question, IPageAi p)
		{
			var said = ArabicLexicon.Said(question);
			int best = 0;
			foreach (var word in new[] { p.Title?.Ar, p.Title?.En })
			{
				if (string.IsNullOrWhiteSpace(word)) continue;
				best = Math.Max(best, ArabicLexicon.Weigh(said, word!));
			}
			return best;
		}

		// ---- the catalogue of acts ------------------------------------------------------------------

		public async Task<IReadOnlyList<IPageAction>> ActionsAsync(string page, CancellationToken ct = default)
		{
			var open = new List<IPageAction>();
			foreach (var a in _actions.Where(a =>
				string.Equals(a.Page, page, StringComparison.OrdinalIgnoreCase)
				|| a.AlsoOn.Contains(page, StringComparer.OrdinalIgnoreCase)))
				if (await ScopeAsync(a.Module, a.Action, ct) != null) open.Add(a);
			return open;
		}

		/// <inheritdoc />
		public async Task<bool> MayReadAsync(string page, CancellationToken ct = default)
		{
			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return false;
			return await ScopeAsync(surface.Module, surface.Action, ct) != null;
		}

		// ---- "what is this screen?" -----------------------------------------------------------------

		/// <inheritdoc />
		/// <remarks>
		/// «ما هذه الشاشة؟» on the task screen was answered with ACCOUNTING journal entries that need
		/// review. The sentence names no subject, so no page claimed it; the question catalogue then
		/// matched «ما» to its anomalies handler, and the model wrote a fluent paragraph about the wrong
		/// module under the task screen's own panel. The screen is the one thing this question is about,
		/// and the screen already declares everything an answer needs: its title, its menu path, its
		/// state, and the acts this caller may run on it. So it is answered from those, by this gate,
		/// before any catalogue or model is consulted.
		///
		/// STRICT ON PURPOSE: every word other than "screen/page" must be a question or demonstrative
		/// word. «في الشاشة دي مهام متأخرة؟» carries a subject and is NOT this question.
		/// </remarks>
		public async Task<AskText?> IntroduceAsync(string page, string question, CancellationToken ct = default)
		{
			if (!AsksWhatThisScreenIs(question)) return null;
			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return null;
			var scope = await ScopeAsync(surface.Module, surface.Action, ct);
			if (scope == null) return null;

			PageReport? report = null;
			try { report = await surface.ReportAsync(scope, ct); }
			catch (Exception ex) { _log?.LogWarning(ex, "Introduce: report of {Page} failed; answering without it.", page); }

			var acts = (await ActionsAsync(page, ct))
				.Select(a => a.Title).Where(t => t != null)
				.GroupBy(t => t.Ar).Select(g => g.First()).Take(8).ToList();

			string Build(bool ar)
			{
				string P(AskText? t) => t == null ? "" : (ar ? t.Ar : t.En) ?? "";
				var sb = new System.Text.StringBuilder();
				var where = P(surface.Where);
				sb.Append(ar ? $"هذه شاشة «{P(surface.Title)}»" : $"This is the «{P(surface.Title)}» screen");
				sb.Append(string.IsNullOrWhiteSpace(where) ? "." : (ar ? $"، وتصل إليها من: {where}." : $", reached from: {where}."));
				var now = report is { Answered: true } ? P(report.Spoken) : "";
				if (!string.IsNullOrWhiteSpace(now))
					sb.Append('\n').Append(ar ? "حالتها الآن: " : "Right now: ").Append(now);
				if (acts.Count > 0)
				{
					sb.Append('\n').Append(ar ? "ما أستطيع تنفيذه لك هنا: " : "What I can do for you here: ")
					  .Append(string.Join(ar ? "، " : ", ", acts.Select(a => P(a)).Where(s => s.Length > 0))).Append('.');
					sb.Append(ar ? " اكتب طلبك، ولن يُحفظ شيء قبل أن توافق." : " Type your request; nothing is saved before you approve it.");
				}
				sb.Append('\n').Append(ar
					? "ويمكنك أن تسألني عن أرقامها، أو تضغط «كل الأرقام» لترى التقرير كاملًا."
					: "You can also ask me about its figures, or press «All figures» for the full report.");
				return sb.ToString();
			}
			return AskText.Of(Build(true), Build(false));
		}

		private static readonly HashSet<string> ScreenWords = new(StringComparer.OrdinalIgnoreCase)
		{ "شاشه", "الشاشه", "شاشتك", "صفحه", "الصفحه", "screen", "page" };

		private static readonly HashSet<string> IntroFiller = new(StringComparer.OrdinalIgnoreCase)
		{
			"ما", "ماهي", "ماهو", "هي", "هو", "هذه", "هذي", "هاي", "هادي", "هده", "دي", "ده", "ايه", "اي", "شو", "وش", "ايش",
			"ماذا", "وماذا", "تعرض", "بتعرض", "تعمل", "بتعمل", "تفعل", "وظيفه", "فايده", "فائده", "الغرض", "هدف", "من",
			"عن", "اشرح", "اشرحلي", "لي", "عرفني", "عرفنى", "يعني", "بتاعه", "هنا", "فكره", "على", "علي",
			"the", "what", "whats", "is", "this", "does", "do", "about", "explain", "it", "for", "me", "tell", "here", "of",
		};

		public static bool AsksWhatThisScreenIs(string? question)
		{
			if (string.IsNullOrWhiteSpace(question)) return false;
			var folded = new string(question.Trim().ToLowerInvariant()
				.Where(c => !(c >= 'ً' && c <= 'ْ') && c != 'ـ')
				.Select(c => c switch { 'أ' or 'إ' or 'آ' => 'ا', 'ة' => 'ه', 'ى' => 'ي', '؟' => ' ', _ => c })
				.ToArray());
			var words = folded.Split(new[] { ' ', '?', '!', '.', '،', ',', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
			if (words.Length == 0 || words.Length > 8) return false;
			bool screen = false;
			foreach (var w in words)
			{
				if (ScreenWords.Contains(w)) { screen = true; continue; }
				if (IntroFiller.Contains(w)) continue;
				// «وما» / «فما» — a leading conjunction on a filler word.
				if (w.Length > 2 && (w[0] == 'و' || w[0] == 'ف') && (IntroFiller.Contains(w[1..]) || ScreenWords.Contains(w[1..])))
				{ screen |= ScreenWords.Contains(w[1..]); continue; }
				return false;
			}
			return screen;
		}

		// ---- several acts in one sentence ------------------------------------------------------------

		/// <inheritdoc />
		/// <remarks>
		/// «انقل صفقة غسيل الأطباق إلى التأهيل وسجّل مكالمة مع شركة دلتا بكرة» is two jobs, and the
		/// planner — which picks ONE act for a sentence — saved neither: it chose one act and handed it
		/// the whole sentence, other job included. People talk like this; the assistant should not
		/// make them say it twice.
		///
		/// SPLITTING IS PROPOSED BY WORDS AND DECIDED BY THE CATALOGUE. A cut is tried at a joining
		/// word («ثم», «وبعدين», then), at a comma, and at a «و» whose word starts one of THIS
		/// screen's acts. A cut is KEPT only if the part after it is itself an act by the same closed
		/// matcher; a part that is not («…اتصل بالمورد ثم أرسل العرض» inside one task's title) is
		/// glued back. So nothing can be split into a job the catalogue would not have chosen anyway.
		///
		/// NOTHING RUNS TOGETHER. Each part becomes its own plan, shown as its own card with its own
		/// confirm — the owner's rule is that every save asks first, naming what it saves.
		/// </remarks>
		public async Task<IReadOnlyList<string>?> StepsAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question) || question.Length > 400) return null;
			var open = await ActionsAsync(page, ct);
			if (open.Count == 0) return null;
			return SplitSteps(question, words => Choose(open, words).Act != null);
		}

		/// <summary>The cutting itself, pure: <paramref name="isAct"/> is the screen's own matcher.</summary>
		public static IReadOnlyList<string>? SplitSteps(string question, Func<string, bool> isAct)
		{
			if (string.IsNullOrWhiteSpace(question) || question.Length > 400) return null;
			var tokens = question.Replace('\n', ' ').Replace('؛', ';')
				.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
			if (tokens.Count < 4) return null;

			bool StartsAct(int from, string? first)
			{
				var window = string.Join(' ', new[] { first ?? tokens[from] }.Concat(tokens.Skip(from + 1).Take(2)));
				return isAct(window);
			}

			// Each part as a list of tokens; a cut starts a new list.
			var parts = new List<List<string>> { new() };
			for (int i = 0; i < tokens.Count; i++)
			{
				var t = tokens[i];
				var bare = t.TrimEnd('،', ',', ';', '.');
				var fold = bare.ToLowerInvariant();
				bool hard = StepJoiners.Contains(fold) || (fold == "and" && i + 1 < tokens.Count && tokens[i + 1].ToLowerInvariant() == "then");
				if (hard)
				{
					if (fold == "and") i++;   // "and then": both words are the joint
					if (parts[^1].Count > 0) parts.Add(new());
					continue;
				}
				bool begun = false;
				if (i > 0 && parts[^1].Count > 0)
				{
					// «وسجّل …» — the joining «و» is glued to the act's own first word.
					if (bare.Length > 2 && bare[0] == 'و' && StartsAct(i, bare[1..]))
					{ parts.Add(new() { bare[1..] }); begun = true; }
					else if (fold == "and" && i + 1 < tokens.Count && StartsAct(i + 1, null))
					{ parts.Add(new()); continue; }
				}
				if (!begun) parts[^1].Add(t.TrimEnd('،', ',', ';'));
				// A comma or semicolon ends a part if what follows starts an act.
				if ((t.EndsWith('،') || t.EndsWith(',') || t.EndsWith(';')) && i + 1 < tokens.Count && StartsAct(i + 1, null))
					parts.Add(new());
			}

			// KEEP A CUT ONLY WHERE THE CATALOGUE AGREES. A part that is no act on its own goes back
			// onto the one before it; the first part has nothing before it, so it must be an act.
			var kept = new List<string>();
			foreach (var p in parts.Where(p => p.Count > 0).Select(p => string.Join(' ', p)))
			{
				if (isAct(p)) kept.Add(p);
				else if (kept.Count > 0) kept[^1] = kept[^1] + " " + p;
				else return null;
			}
			return kept.Count is >= 2 and <= 5 ? kept : null;
		}

		/// Words that join two jobs and belong to neither: dropped from both parts.
		private static readonly HashSet<string> StepJoiners = new(StringComparer.OrdinalIgnoreCase)
		{
			"ثم", "وثم", "بعدين", "وبعدين", "وبعدها", "بعدها", "وبعد", "وكمان", "وأيضا", "وايضا", "وأيضًا",
			"then", "afterwards", "also",
		};

		// ---- several jobs across screens, in order (AI-5) -------------------------------------------

		/// <inheritdoc />
		/// <remarks>
		/// «افتح ملفًا لسالم ثم سجّل وصوله عند د. أحمد» is the registration screen's act and then the
		/// front desk's. StepsAsync only ever cut a sentence into acts of the screen the person stood
		/// on, so the second job fell into the first job's sentence.
		///
		/// THE CUT IS PROPOSED THE SAME WAY AND DECIDED BY A WIDER CATALOGUE: this screen's acts, then
		/// the acts this caller may run on other screens — the same list ActElsewhereAsync offers, with
		/// its stricter reading of an instruction. Each kept part is then placed: on this screen if one
		/// of its acts names it, otherwise through ActElsewhereAsync, which also asks whether the
		/// caller may read that screen and whether the second reader agrees. A part that fails that is
		/// no step at all, and the whole sentence goes back to the single planner unchanged.
		///
		/// NOTHING IS PLANNED HERE. Placing a part is choosing a screen, not drafting a write.
		/// </remarks>
		public async Task<IReadOnlyList<PageStep>?> ChainAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question) || question.Length > 400) return null;
			var here = await ActionsAsync(page, ct);
			var elsewhere = await ElsewhereAsync(page, ct);
			if (here.Count + elsewhere.Count == 0) return null;

			var parts = SplitSteps(question, words =>
				Choose(here, words).Act != null || Choose(elsewhere, words, elsewhere: true).Act != null);
			if (parts == null) return null;

			var steps = new List<PageStep>();
			foreach (var part in parts)
			{
				string? at = null;
				if (Choose(here, part).Act != null) at = page;
				else if (await ActElsewhereAsync(page, part, ct) is { } there) at = there.Page;
				if (at == null) return null;
				steps.Add(new PageStep(steps.Count + 1, parts.Count, at, part));
			}
			return steps;
		}

		/// <inheritdoc />
		/// <remarks>
		/// A STEP IS PLANNED ONLY WHEN THE ONE BEFORE IT HAS RUN. Planned up front, «سجّل وصوله» would
		/// be refused for a patient whose file does not exist yet, and a refusal drawn before the
		/// first press is a card that lies by the time it is read.
		///
		/// WHAT THE STEP BEFORE MADE IS CARRIED AS ITS FILE NUMBER, and only when this step points
		/// back to it (RefersBack) and its act is in the same module. A step that names somebody of
		/// its own is left exactly as it was said.
		///
		/// The plan the person will confirm carries the steps behind it. Only a runnable plan is kept,
		/// so a step that cannot run holds nothing, and the gate's refusal stops the chain.
		/// </remarks>
		public async Task<PagePlan> PlanStepAsync(PageStep step, IReadOnlyList<PageStep> then, PageDone? before,
			CancellationToken ct = default)
		{
			var said = step.Said;
			if (before is { Ok: true, Subject: { Length: > 0 } subject, Module: { Length: > 0 } from })
			{
				var open = await ActionsAsync(step.Page, ct);
				var next = Choose(open, said).Act;
				said = Carry(said, subject, from, next?.Module, w => Choose(open, w).Act != null);
			}

			var plan = await PlanAsync(step.Page, said, ct);
			if (plan.Ready && then.Count > 0)
			{
				plan = plan with { Then = then, Step = step };
				_plans.Keep(plan);
			}
			else if (!plan.Ready && then.Count > 0 && plan.Choices.Count > 0)
			{
				// A STEP WAITING ON A PICK IS A QUESTION, NOT A FAILURE, and the steps behind it wait with
				// it. Each name on the card re-asks a sentence the server wrote; the chain is held under
				// each of those sentences, for this signed-in person only, and comes back when one of them
				// does (ResumeAsync). Held as a plan that is not runnable, so the run door refuses it.
				foreach (var c in plan.Choices)
					_plans.Keep(plan with { Id = ChoiceKey(c.Question), Then = then, Step = step });
				plan = plan with { Then = then, Step = step };
			}
			return plan;
		}

		/// <inheritdoc />
		public async Task<PagePlan?> ResumeAsync(string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question) || question.Length > 400) return null;
			var held = _plans.Take(ChoiceKey(question));
			if (held?.Step is not { } step || held.Then.Count == 0) return null;

			// The other names on the same card stop being a way back in: one pick continues the chain once.
			foreach (var c in held.Choices) _plans.Take(ChoiceKey(c.Question));

			var picked = step with { Said = question };
			var plan = await PlanStepAsync(picked, held.Then, null, ct);
			return plan with { Step = picked, Then = held.Then };
		}

		/// <summary>The key a held chain waits under: the pick's own sentence, hashed to fit the plan store.</summary>
		public static string ChoiceKey(string question)
		{
			var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes((question ?? "").Trim()));
			return "chain-" + Convert.ToHexString(bytes)[..40];
		}

		/// <summary>The step's words with the subject's file number added, when — and only when — it points back.</summary>
		/// <param name="isAct">The step's own screen matcher, to read a pronoun glued to the act's first word.</param>
		public static string Carry(string said, string subject, string fromModule, string? toModule, Func<string, bool> isAct)
		{
			if (string.IsNullOrWhiteSpace(said) || string.IsNullOrWhiteSpace(subject)) return said;
			if (!string.Equals(fromModule, toModule, StringComparison.OrdinalIgnoreCase)) return said;
			if (said.Contains(subject, StringComparison.OrdinalIgnoreCase)) return said;
			return RefersBack(said, isAct) ? said + " " + subject : said;
		}

		/// <summary>Does this step point back at somebody already named — «له», «وصوله», "him" — rather than name its own?</summary>
		/// <remarks>
		/// CLOSED, ON PURPOSE. A pronoun word on the list, or the act's own first word with a pronoun
		/// glued to it («سجّله», «احجزه») where the bare word still selects the act. Anything else is
		/// left alone, because a file number added to a sentence that named another person would win
		/// over that person: the desk reads a file number before any name.
		/// </remarks>
		public static bool RefersBack(string said, Func<string, bool> isAct)
		{
			var words = said.Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(w => w.Trim('،', ',', ';', '.', '؟', '?').Replace("\u0651", "")).Where(w => w.Length > 0).ToList();
			if (words.Count == 0) return false;
			if (words.Any(w => BackWords.Contains(w))) return true;
			// «وصوله», «ملفه», «موعدها»: a noun with the pronoun glued on, after the act's own word.
			foreach (var w in words.Skip(1))
				foreach (var end in BackEndings)
					if (w.Length > end.Length + 2 && w.EndsWith(end, StringComparison.Ordinal) && BackNouns.Contains(w[..^end.Length]))
						return true;
			// «سجّله ...»: the act's first word carries the pronoun.
			var first = words[0];
			foreach (var end in BackEndings)
				if (first.Length > end.Length + 2 && first.EndsWith(end, StringComparison.Ordinal))
				{
					var bare = first[..^end.Length];
					if (isAct(string.Join(' ', new[] { bare }.Concat(words.Skip(1))))) return true;
				}
			return false;
		}

		private static readonly string[] BackEndings = { "هم", "ها", "ه" };

		private static readonly HashSet<string> BackWords = new(StringComparer.OrdinalIgnoreCase)
		{
			"له", "لها", "لهم", "ليه", "ليها", "معه", "معها", "عنده", "عندها", "نفسه", "نفسها",
			"المريض", "المريضة", "العميل", "الموظف",
			"him", "her", "them", "same", "patient",
		};

		/// Nouns that take the pronoun in these screens' sentences: «وصوله», «ملفه», «موعده».
		private static readonly HashSet<string> BackNouns = new(StringComparer.Ordinal)
		{
			"وصول", "ملف", "موعد", "زيارة", "زيارت", "دخول", "حجز", "طلب", "فاتورت", "فاتورة",
		};

		// ---- planning: reads, never writes -----------------------------------------------------------

		public async Task<PagePlan> PlanAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question))
				return PagePlan.Refuse(page, AskRefusal.NotUnderstood, NotUnderstood, await OfferAsync(page, ct));

			// "NOTHING TO DO HERE" IS NOT "YOU MAY NOT". A screen can publish figures and answer
			// questions without publishing a single act — the pharmacy does — and answering such a
			// screen with NotPermitted was a real defect: the caller only falls through to the
			// page's own answer on NotUnderstood, so a page with no acts could never answer
			// anything. Its whole assistant was silent and the reason given was a lie.
			//
			// So the two cases are told apart: no act is REGISTERED for this screen is "I cannot do
			// that here"; acts exist and none of them is yours is the refusal it always was.
			var open = await ActionsAsync(page, ct);
			if (open.Count == 0)
			{
				bool anyExist = _actions.Any(a =>
					string.Equals(a.Page, page, StringComparison.OrdinalIgnoreCase)
					|| a.AlsoOn.Contains(page, StringComparer.OrdinalIgnoreCase));
				return anyExist
					? PagePlan.Refuse(page, AskRefusal.NotPermitted, NotPermitted)
					: PagePlan.Refuse(page, AskRefusal.NotUnderstood, NotUnderstood);
			}

			// THE MATCH IS DETERMINISTIC AND CLOSED. A word that is on no act's list selects
			// nothing. This is the seam a language model will one day sit in, and it will have no
			// more reach than the matcher has now: it may choose an act from THIS list and nothing
			// else, because there is no other path from text to an act.
			var (chosen, learnedPhrase) = Choose(open, question);
			if (chosen == null)
			{
				// NOT LEARNED FROM HERE, AND THAT WAS A DEFECT I SHIPPED FOR AN HOUR.
				//
				// "No act on this screen matched" is not "the person got nothing". Behind this
				// refusal stand the how-to layer and the whole Ask layer, and they answer most of
				// what lands here: «افتح كارت لزبون جديد» was refused by this planner, answered a
				// line later with the steps for registering a patient — and my first version wrote
				// that down as a gap and paired it with whatever the person asked next.
				//
				// A lesson has to mean the assistant gave them NOTHING. Only the endpoint knows
				// that, so the refusal is recorded there. See PageAiEndpoints.PlanAsync.
				return PagePlan.Refuse(page, AskRefusal.NotUnderstood, NotUnderstood, await OfferAsync(page, ct));
			}

			var scope = await ScopeAsync(chosen.Module, chosen.Action, ct);
			if (scope == null) return PagePlan.Refuse(page, AskRefusal.NotPermitted, NotPermitted);

			// THE SECOND READER MAY ONLY SAY NO. After authority, so a person who may not run the
			// act learns nothing from the checker; before any field is read, so a "no" costs no
			// reading. A "no" is "not understood", the same road as a sentence no act matched, and
			// the how-to and Ask layers behind it answer as they always did. Null = no checker.
			if (_check != null && await _check.AgreesAsync(question, chosen, ct) == false)
			{
				_log?.LogInformation("The second reader declined {Act} for this sentence; nothing is planned.", chosen.Key);
				return PagePlan.Refuse(page, AskRefusal.NotUnderstood, NotUnderstood, await OfferAsync(page, ct));
			}

			// The act reads the sentence with the learned wording taken out — see Without.
			var sentence = Without(question, learnedPhrase);

			// READ BEFORE PLANNING, AND ONLY WHAT THIS ACT ASKED FOR.
			//
			// The act has already been CHOSEN at this point, by the deterministic matcher above. So
			// the model is never deciding what will happen — it is handed one sentence and a list of
			// fields belonging to an act the person's own words already selected, and it labels the
			// parts. An act that declares no fields is not read at all and costs nothing.
			var reading = _reader == null || chosen.Reads.Count == 0
				? PageReading.Nothing
				: await _reader.ReadAsync(sentence, chosen.Reads, ct);

			var plan = await chosen.PlanAsync(sentence, reading, scope, ct);

			// THE SAME CONTROLS AT PLAN TIME, so the person knows before confirming. Re-asked at run time regardless.
			if (plan.Ready && _policy != null)
			{
				var verdict = await _policy.CheckAsync(chosen, plan, scope, ct);
				if (verdict.Refuses)
					return PagePlan.Refuse(chosen.Page, AskRefusal.NotPermitted, verdict.Said) with
					{
						ActionKey = chosen.Key,
						ActionTitle = chosen.Title,
						Undo = chosen.Undo,
					};
				if (verdict.Kind == AiPolicyKind.AboveCeilingFile)
				{
					// On the amount field when the act has one, else on a line of its own.
					var hasAmount = plan.Fields.Any(f => f.Key == "amount");
					plan = plan with
					{
						Fields = hasAmount
							? plan.Fields.Select(f => f.Key == "amount" ? f with { Warning = AiPolicyVerdict.WillFile } : f).ToList()
							: plan.Fields.Append(new PagePlanField("ai-limit", AskText.Of("حدّ المساعد", "Assistant limit"), null,
								Warning: AiPolicyVerdict.WillFile)).ToList(),
					};
				}
			}

			// AND WHILE IT IS STILL ASKING. A stop, an act switched off, or an amount already said that is above a limit
			// the act cannot file past, ends the conversation now: no further question leads to a refusal. Only those
			// verdicts end it — an amount not yet said, or a rate not yet known, is the plan's own next question.
			else if (plan.Refusal == AskRefusal.None && _policy != null)
			{
				var early = await _policy.CheckAsync(chosen, plan, scope, ct);
				if (early.Kind is AiPolicyKind.Stopped or AiPolicyKind.Disabled or AiPolicyKind.AboveCeilingRefuse or AiPolicyKind.Unavailable)
					return PagePlan.Refuse(chosen.Page, AskRefusal.NotPermitted, early.Said) with
					{
						ActionKey = chosen.Key,
						ActionTitle = chosen.Title,
						Undo = chosen.Undo,
					};
			}

			// Only a runnable plan is kept. Keeping a broken one would let a browser confirm it.
			if (plan.Ready)
			{
				plan = new PagePlan
				{
					Id = Guid.NewGuid().ToString("N"),
					Page = chosen.Page,
					ActionKey = chosen.Key,
					ActionTitle = chosen.Title,
					// FROM THE ACT, NEVER FROM THE PLANNER. An act declares what confirming it
					// costs; a planner that could set its own tier could describe an
					// irreversible act as a reversible one, and the person reading the confirm
					// card would have no way to tell.
					Undo = chosen.Undo,
					Summary = plan.Summary,
					Fields = plan.Fields,
					Parameters = plan.Parameters,
				};
				_plans.Keep(plan);
				return plan;
			}

			// A REFUSED PLAN STILL NAMES ITS ACT, and this is not bookkeeping.
			//
			// "I did not understand you" and "I understood exactly, and I will not run it until
			// you tell me which warehouse" are different answers, and the second is far better
			// news. Returned unstamped, they were indistinguishable from outside: both arrived
			// with an empty action key and read as incomprehension. The sentence «حوّل» — the
			// right act with nothing to run on — is the case that has to stay visible.
			return plan with
			{
				Page = chosen.Page,
				ActionKey = chosen.Key,
				ActionTitle = chosen.Title,
				Undo = chosen.Undo,
			};
		}

		/// <summary>Which act the words name.</summary>
		/// <remarks>
		/// BY WORDS, NOT BY SUBSTRING, and that distinction cost a real complaint. The first version
		/// asked whether the folded question CONTAINED the folded phrase, so «سجل وصول سالم» worked
		/// and «سجل&#160;&#160;وصول سالم» — the same sentence with two spaces, or with the no-break
		/// space a phone keyboard inserts — came back "I did not understand". The person sees a
		/// sentence that looks right being refused, and no amount of rephrasing helps because the
		/// thing that is wrong is invisible.
		///
		/// A phrase matches when every one of its words is present. That is immune to the gap
		/// between them, to their order, and to anything the folding already removed.
		///
		/// Folded through ArabicText so the assistant asks the same question of a word that the
		/// search box does — two foldings that drift would let a phrase reach an act one day and
		/// nothing the next.
		/// </remarks>
		/// <summary>Whether the words say more as a question than as any act this screen offers.</summary>
		/// <remarks>
		/// THE OVERLAP IS REAL AND CANNOT BE REMOVED. «صرف» is how a pharmacist says dispense AND
		/// part of how anybody asks about dispensing; «غياب» is how a desk records a no-show and how
		/// a dialysis unit asks who missed. Eighteen such pairs exist across the catalogue, and
		/// deleting either side would break the half that needs it.
		///
		/// What was wrong was never the overlap — it was resolving it by WHICH WAS TRIED FIRST.
		/// «مين مجاش؟» matched the act on one word and the question on two, and the act won because
		/// acts went first. So the two are weighed on the same scale, which is the scale
		/// ArabicLexicon.Weigh already uses: more words and longer words say more.
		///
		/// The ACTS ARE GATE-CHECKED before they are weighed. A screen whose acts this person may
		/// not run must not have those acts tip a question away from being answered.
		/// </remarks>
		/// <summary>What the model makes of the sentence, from the catalogue this caller may use.</summary>
		/// <remarks>
		/// ONLY WHAT THEY MAY ALREADY REACH IS OFFERED TO THE MODEL. Filtering before the prompt
		/// rather than after it means a screen somebody has no business knowing about is not named
		/// to the thing writing their reply — and it keeps the catalogue short, which is what keeps
		/// this fast enough to sit in front of every question.
		/// </remarks>
		public async Task<PageRoute> ReadAsync(string page, string question, CancellationToken ct = default)
		{
			if (_router == null || string.IsNullOrWhiteSpace(question)) return PageRoute.None("none");

			var pages = new List<IPageAi>();
			foreach (var p in _pages)
				if (await ScopeAsync(p.Module, p.Action, ct) != null) pages.Add(p);

			var acts = new List<IPageAction>();
			foreach (var a in _actions)
				if (await ScopeAsync(a.Module, a.Action, ct) != null) acts.Add(a);

			if (pages.Count == 0 && acts.Count == 0) return PageRoute.None("none");
			return await _router.RouteAsync(question, page, pages, acts, ct);
		}

		/// <summary>Which screen owns this subject, when it is not the one being looked at.</summary>
		/// <remarks>
		/// Decided by the SAME Subjects weighting that decides which page answers, so "the sales
		/// report lives on the selling screen" and "the selling screen answers sales questions"
		/// can never disagree — they are one measurement.
		///
		/// Gate-checked: a screen the caller may not open is not named. Telling somebody exactly
		/// where to go for something they will be refused at is a small cruelty, and the list of
		/// screens is itself a statement about how the business is arranged.
		///
		/// Requires the OTHER page to out-claim this one. A question this screen can field is this
		/// screen's business even when another could also field it — being sent away from a screen
		/// that was about to answer is worse than being answered.
		/// </remarks>
		public async Task<PageBelonging?> BelongsElsewhereAsync(string page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			var here = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			int mine = here == null ? 0 : Claims(said, here);

			PageBelonging? best = null;
			foreach (var other in _pages)
			{
				if (string.Equals(other.Page, page, StringComparison.OrdinalIgnoreCase)) continue;
				int w = Claims(said, other);
				if (w <= mine || w == 0) continue;
				if (best != null && w <= best.Weight) continue;
				if (await ScopeAsync(other.Module, other.Action, ct) == null) continue;   // not theirs to be sent to
				best = new PageBelonging(other.Page, other.Title, other.Where, other.Url, w);
			}
			return best;
		}

		/// <summary>The act on ANOTHER screen this instruction names, and that screen — or null.</summary>
		/// <remarks>
		/// ONE ASSISTANT FROM ANY SCREEN. «انقل صفقة غسيل الأطباق إلى التفاوض» said on the tasks screen
		/// used to reach only the tasks screen's acts, miss them all, and fall through to the question
		/// layer — which answered a question nobody asked. The act existed; it was on another screen.
		///
		/// FOUND BY THE SAME RULES AS AN ACT ON THIS SCREEN, AND NOTHING IS RUN HERE. The candidates are
		/// only the acts this caller may run (each act's own gate, ActionsAsync), the pick is the same
		/// closed matcher (Choose — the act must also read as an INSTRUCTION, so a question or a negated
		/// order names nothing), and the screen named must be one the caller may open. The caller is then
		/// SENT to that screen, whose panel plans, shows and asks for confirmation exactly as if the
		/// sentence had been typed there — the act's authority is asked again in both phases.
		///
		/// THIS SCREEN'S OWN ACTS ARE LEFT OUT on purpose: they were already asked, by PlanAsync, and
		/// missed. Sending somebody away to a screen they are standing on is a loop.
		/// </remarks>
		public async Task<PageBelonging?> ActElsewhereAsync(string? page, string question, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			page ??= "";

			var elsewhere = await ElsewhereAsync(page, ct);
			if (elsewhere.Count == 0) return null;

			var (act, _) = Choose(elsewhere, question, elsewhere: true);
			if (act == null) return null;

			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, act.Page, StringComparison.OrdinalIgnoreCase));
			if (surface == null || await ScopeAsync(surface.Module, surface.Action, ct) == null) return null;

			// The second reader stands at this door too: an act it declined on the screen the person
			// is standing on must not come back as "go to that other screen and I will do it there".
			if (_check != null && await _check.AgreesAsync(question, act, ct) == false) return null;

			return new PageBelonging(surface.Page, surface.Title, surface.Where, surface.Url, 1) { Act = act.Key, ActTitle = act.Title };
		}

		/// <summary>The acts this caller may run on OTHER screens: each on its own page, none that is also on this one.</summary>
		private async Task<IReadOnlyList<IPageAction>> ElsewhereAsync(string page, CancellationToken ct)
		{
			var elsewhere = new List<IPageAction>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var other in _actions.Select(a => a.Page).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				if (string.Equals(other, page, StringComparison.OrdinalIgnoreCase)) continue;
				foreach (var a in await ActionsAsync(other, ct))
					if (string.Equals(a.Page, other, StringComparison.OrdinalIgnoreCase)
						&& !a.AlsoOn.Contains(page, StringComparer.OrdinalIgnoreCase)
						&& seen.Add(a.Key))
						elsewhere.Add(a);
			}
			return elsewhere;
		}

		/// <summary>Is this sentence about the screen's own state?</summary>
		/// <remarks>
		/// Two ways to qualify, and both are things the screen already declares:
		///   · it asks in general terms how things stand — the NeedsAttention vocabulary; or
		///   · it names one of THIS screen's own subjects.
		/// Everything else is a question the report cannot answer, however true the report is.
		/// </remarks>
		public Task<bool> AsksAboutScreenAsync(string page, string question, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return Task.FromResult(false);

			foreach (var form in AskVocabulary.Of(AskVocabulary.NeedsAttention))
				if (ArabicLexicon.Weigh(said, form) > 0) return Task.FromResult(true);

			var surface = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (surface == null) return Task.FromResult(false);
			if (Claims(said, surface) > 0) return Task.FromResult(true);

			// THE SCREEN NAMED BY ITS OWN NAME IS A QUESTION ABOUT THAT SCREEN.
			//
			// Taking «تقرير» out of the attention vocabulary was right and it cost one case on the
			// way past: «الدنيا عاملة ايه في المخزن» — how are things in the STORE — stopped
			// qualifying, because it names no declared subject and no attention phrase. It names
			// something more obvious than either: the screen itself.
			//
			// A title is not a subject and should not be listed as one — «المخزون» would then
			// claim every sentence mentioning the store, which is how «تقرير» caused two defects.
			// But somebody who says the screen's name while standing on it is asking about it, and
			// a report is exactly the right answer to that.
			foreach (var name in new[] { surface.Title.Ar, surface.Title.En })
				if (!string.IsNullOrWhiteSpace(name) && ArabicLexicon.Weigh(said, name) > 0)
					return Task.FromResult(true);

			return Task.FromResult(false);
		}

		/// <summary>Is the person asking HOW?</summary>
		/// <remarks>
		/// A how-to word has to be PRESENT, not merely heavier than the alternatives: «ازاي» is
		/// short and would lose every weighing it entered. The kind of sentence is decided by the
		/// kind of word in it, and only then is the subject matched.
		/// </remarks>
		public Task<bool> ReadsAsHowToAsync(string page, string question, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return Task.FromResult(false);
			foreach (var form in AskVocabulary.Of(AskVocabulary.HowTo))
				if (ArabicLexicon.Weigh(said, form) > 0) return Task.FromResult(true);
			return Task.FromResult(false);
		}

		/// <summary>The screen, the authority and the steps — for the acts this caller may run.</summary>
		/// <remarks>
		/// EVERY ACT ON EVERY SCREEN IS SEARCHED, not just this one's. Somebody standing on the
		/// stock list asking how to raise a supplier invoice is asking a real question with a real
		/// answer, and "not from this screen" is a worse reply than naming the screen it IS on —
		/// which is the whole point of being told WHERE. Each act is still gate-checked on its own
		/// module and action, so this widens what may be EXPLAINED and nothing about what may be
		/// read or run.
		/// </remarks>
		/// <summary>ONE WORD IS NOT SOMEBODY NAMING AN ACT — but the count is of the SENTENCE.</summary>
		/// <remarks>
		/// «ازاي اعمل حاجة مش موجودة خالص» — how do I do something that does not exist at all —
		/// came back with the radiology arrival act and its steps. The coincidence was «موجود»,
		/// which that act lists because a porter says "he is here", and which this sentence
		/// contains inside a NEGATION meaning the opposite. A raised numeric floor did not help:
		/// «موجود» is a perfectly heavy word, it was simply the wrong one.
		///
		/// So the rule is structural rather than numeric. Somebody asking how to do a thing names
		/// the thing, and naming it takes more than one word: «فاتورة مورد», «تحويل بين المخازن»,
		/// «أمر بيع». A single word that happens to appear is a coincidence, and handing somebody
		/// confident, precise, irrelevant steps is worse than saying the product does not do it —
		/// they will go and follow them.
		///
		/// When nothing is named with two words, the honest reply lists what CAN be done, which is
		/// a better answer to a one-word question than a guess at which act was meant.
		///
		/// COUNTED ACROSS THE ACT, NOT WITHIN ONE PHRASE, and the first version got this wrong.
		/// Requiring a single two-word KEYWORD starved the acts that are correctly declared as
		/// bare imperatives — «حوّل», «سجل», «انقل» — so «ازاي احول بضاعة بين المخازن» was refused
		/// while the transfer act sat there with «حوّل» and a title saying «تحويل بين المخازن».
		/// What matters is how much of the SENTENCE the act accounts for, from its keywords and its
		/// title together. Two distinct words is somebody naming a thing; one is a coincidence.
		/// </remarks>
		private const int HowToWordsNeeded = 2;

		/// <summary>Enough of the SENTENCE accounted for to be somebody naming a thing.</summary>
		/// <remarks>
		/// I TRIED TO ALSO REQUIRE A NON-ZERO PHRASE WEIGHT HERE, AND IT BROKE THE OWNER'S OWN
		/// SENTENCE. «اسجل مريض ازاي ؟» scores zero against every phrase the registration task
		/// declares — its keywords say «تسجيل مريض جديد» and the sentence says «اسجل», which no
		/// stemmer here unifies — so demanding a real phrase match refused the exact question this
		/// whole layer had just been fixed to answer. Pooling the words IS the tolerance that lets
		/// somebody say a thing in their own words, and it cannot be hardened without losing that.
		///
		/// A zero-weight offer is therefore allowed on purpose. Where that produced a WRONG answer
		/// the cause was a bad keyword donating a word that names nothing — see «مش هتتعمل» in
		/// TheatreActions — and the cure belongs there, in the vocabulary, not in this rule.
		/// </remarks>
		private static bool Named(int best, int accounted) => accounted >= HowToWordsNeeded;

		public async Task<PageProcedureAnswer> HowToAsync(string page, string question, CancellationToken ct = default)
		{
			// The imperative behind «ازاي اسجل» is «سجل», which is how every act declares itself.
			var said = ArabicLexicon.SaidOrAsked(question);

			// BOTH SIDES MUST BE STEMMED THE SAME WAY, AND THEY WERE NOT.
			//
			// «ازاي اقفل فاتورة مريض» found nothing while «ازاي اقفل الفاتورة» worked, and I
			// guessed at why four times before measuring it. The sentence is stemmed by Stems,
			// which strips a leading «ف» as the conjunction "fa-"; the vocabulary is stemmed by
			// NameSafeStems, which strips only the article. So «فاتورة» became «اتور» on one side
			// and «فاتور» on the other, and the commonest noun in an ERP could never match itself.
			// Measured, not reasoned: Stems("فاتورة") = اتور, NameSafeStems("فاتورة") = فاتور.
			//
			// It is not one word. It is every content word beginning with و ف ب ك ل — «فواتير»,
			// «كشف», «بند», «لقاح» — and it silently cost a match each time.
			//
			// THE SHARED STEMMER IS NOT TOUCHED. Stems is what the whole Ask layer matches with,
			// tested over 88 phrasings; changing its prefix list to fix this would reach every
			// surface in the product to repair one layer. Instead the sentence is carried here in
			// BOTH forms, which is local to this method, adds words and removes none, and makes
			// the comparison symmetric. It also lets a how-word be recognised and stripped: the
			// how-word set is built with NameSafeStems too, so «فين» had the same problem.
			foreach (var w in ArabicLexicon.NameSafeStems(question)) said.Add(w);

			// The how-to words themselves are not the subject: «ازاي اسجل فاتورة مشتريات» is about
			// an invoice, not about "how". Weighing without removing them would score every act
			// equally on the part of the sentence that says nothing about which act is meant.
			var howWords = new HashSet<string>(StringComparer.Ordinal);
			foreach (var form in AskVocabulary.Of(AskVocabulary.HowTo))
				foreach (var w in ArabicLexicon.NameSafeStems(form)) howWords.Add(w);

			// THE SAME EVIDENCE WHETHER THE ASSISTANT CAN DO THE JOB OR ONLY POINT AT IT.
			//
			// The owner asked «تسجيل مريض جديد» and was told the assistant did not understand.
			// It genuinely did not — opening a patient file is not one of the three things the
			// front desk assistant performs — but that is a fact about how the PRODUCT is built,
			// and the person asking has no way to know it and no reason to care. A reception desk
			// registers patients; that the registration lives on a screen rather than behind an
			// act is our business, not theirs.
			//
			// So acts and screen tasks are scored identically here. The only thing that differs
			// is what the answer then offers: "say this and I will do it", or "it is done here,
			// this is the authority you need, these are the steps".
			int Score(IEnumerable<string> vocabulary, out int accountedCount)
			{
				// Pooled across the job's keywords and its title; a phrase made only of how-to words is
				// skipped. See HowToWordsNeeded, and HowToMatch, where this now lives so it can be tested.
				var (best, accounted) = HowToMatch.Measure(said, howWords, vocabulary);
				accountedCount = accounted.Count;
				return best;
			}

			// A JOB FROM ANOTHER MODULE MUST NAME ITS OBJECT. On the dental chart «كيف أحوّل المخطط إلى
			// الترقيم الأمريكي» was given the stock transfer steps: «حول» and «تحويل» are two words, the
			// threshold, and both are the verb. See HowToMatch.ObjectNamed. Asked on its own module's page,
			// the verb is still enough, exactly as before.
			var here = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase))?.Module;
			bool Foreign(string module) => here != null && !string.Equals(module, here, StringComparison.OrdinalIgnoreCase);
			bool Stray(string module, AskText title, int accounted) => Foreign(module) && !HowToMatch.ObjectNamed(said, howWords, title, accounted);

			var scored = new List<(PageProcedure Way, int Weight)>();
			var foreignKeys = new HashSet<string>(StringComparer.Ordinal);
			var allowed = new List<AskText>();

			foreach (var a in _actions)
			{
				if (await ScopeAsync(a.Module, a.Action, ct) == null) continue;   // not yours; not named
				allowed.Add(a.Title);
				int best = Score(a.Keywords.Concat(new[] { a.Title.Ar, a.Title.En }), out int accounted);
				if (!Named(best, accounted)) continue;
				if (Stray(a.Module, a.Title, accounted)) continue;
				if (Foreign(a.Module)) foreignKeys.Add(a.Key);
				var on = _pages.FirstOrDefault(p => string.Equals(p.Page, a.Page, StringComparison.OrdinalIgnoreCase));
				scored.Add((new PageProcedure(
					ActKey: a.Key,
					Page: a.Page,
					Title: a.Title,
					Where: on?.Where ?? AskText.Of("", ""),
					Url: on?.Url ?? "",
					Authority: PageProcedureText.Authority(a.Module, a.Action),
					Example: a.Example,
					Steps: a.Steps,
					Performed: true), Math.Max(best, accounted)));
			}

			foreach (var on in _pages)
				foreach (var t in on.Tasks)
				{
					// THE TASK'S OWN AUTHORITY, NOT THE SCREEN'S. Registering a patient is a
					// different permission from reading the reception board, and describing a
					// screen somebody will be turned away at is a small cruelty — as well as a
					// disclosure about how the business is organised.
					if (await ScopeAsync(t.Module, t.Action, ct) == null) continue;
					allowed.Add(t.Title);
					int best = Score(t.Keywords.Concat(new[] { t.Title.Ar, t.Title.En }), out int accounted);
					if (!Named(best, accounted)) continue;
					if (Stray(t.Module, t.Title, accounted)) continue;
					if (Foreign(t.Module)) foreignKeys.Add(t.Key);
					scored.Add((new PageProcedure(
						ActKey: t.Key,
						Page: on.Page,
						Title: t.Title,
						// THE TASK'S OWN SCREEN. Borrowing the declaring page's sent people to the
						// front desk to do something that happens on the registration screen.
						Where: t.Where,
						Url: t.Url,
						Authority: PageProcedureText.Authority(t.Module, t.Action),
						// No example: there is no sentence that makes the assistant do this one,
						// and offering a chip that does nothing is worse than offering none.
						Example: AskText.Of("", ""),
						Steps: t.Steps,
						Performed: false), Math.Max(best, accounted)));
				}

			// SKILLS: a job of several steps, read from disk, scored by the same rule as the two above.
			// A skill is named only to somebody who holds its own authority; each step that points at
			// an act is offered as that act's sentence only to somebody who may RUN that act — and the
			// sentence then goes through the ordinary plan, confirm and run, re-gated on both phases.
			if (_skills != null)
				foreach (var s in _skills.Skills)
				{
					if (await ScopeAsync(s.Module, s.Action, ct) == null) continue;

					// A SKILL THAT POINTS AT A WITHDRAWN ACT IS NOT OFFERED. Its steps would tell somebody
					// to say a sentence nothing performs any more. AiSkillsTests fails the build for the
					// shipped ones; an installed one is refused here and logged.
					var acts = new List<IPageAction>();
					foreach (var k in s.Acts)
					{
						var a = _actions.FirstOrDefault(x => string.Equals(x.Key, k, StringComparison.Ordinal));
						if (a != null) acts.Add(a);
					}
					if (acts.Count != s.Acts.Count)
					{
						_log?.LogWarning("Skill {Skill} names an act this product does not have; it is not offered.", s.Name);
						continue;
					}

					allowed.Add(s.Title);
					int best = Score(s.Keywords.Concat(new[] { s.Title.Ar, s.Title.En }), out int accounted);
					if (!Named(best, accounted)) continue;
					if (Stray(s.Module, s.Title, accounted)) continue;
					if (Foreign(s.Module)) foreignKeys.Add("skill:" + s.Name);

					var steps = new List<AskText>();
					AskText? first = null;
					foreach (var st in s.Steps)
					{
						var a = st.Act == null ? null : acts.First(x => string.Equals(x.Key, st.Act, StringComparison.Ordinal));
						if (a == null || await ScopeAsync(a.Module, a.Action, ct) == null) { steps.Add(st.Text); continue; }
						first ??= a.Example;
						steps.Add(AskText.Of($"{st.Text.Ar} — قل: «{a.Example.Ar}»", $"{st.Text.En} — say: “{a.Example.En}”"));
					}

					// The screen the job starts on: the one the skill names, else its first act's.
					AskText where = AskText.Of("", "");
					string url = "";
					string onPage = acts.FirstOrDefault()?.Page ?? page;
					if (s.Screen != null)
					{
						var parts = s.Screen.Split('/');
						var e = ScreenDirectory.For(parts[0], parts[1]);
						if (e != null) { where = e.Where ?? where; url = e.Url; }
					}
					else if (_pages.FirstOrDefault(p => string.Equals(p.Page, onPage, StringComparison.OrdinalIgnoreCase)) is { } on)
					{
						where = on.Where; url = on.Url;
					}

					scored.Add((new PageProcedure(
						ActKey: "skill:" + s.Name,
						Page: onPage,
						Title: s.Title,
						Where: where,
						Url: url,
						Authority: PageProcedureText.Authority(s.Module, s.Action),
						// Performed when at least one step is the assistant's to do for THIS caller; the
						// chip then starts that step. Otherwise it is a place to go, like a screen task.
						Example: first ?? AskText.Of("", ""),
						Steps: steps,
						Performed: first != null), Math.Max(best, accounted)));
				}

			if (scored.Count == 0)
				return new PageProcedureAnswer
				{
					Answered = true,   // a clear "the product does not do that" IS an answer
					Spoken = PageProcedureText.NotHere(allowed),
				};

			// The strongest, and anything tied with it: two genuinely equal readings are two ways,
			// and showing both is more honest than picking one by registration order.
			int top = scored.Max(x => x.Weight);
			var tied = scored.Where(x => x.Weight == top).ToList();
			// A TIE IS SETTLED FOR THE PAGE YOU ARE ON: equal evidence for this module's job and another's is
			// this module's job. Only a tie of foreign jobs alone is shown as several ways.
			if (tied.Any(x => !foreignKeys.Contains(x.Way.ActKey)))
				tied = tied.Where(x => !foreignKeys.Contains(x.Way.ActKey)).ToList();
			var ways = tied
				.Select(x => x.Way)
				.OrderBy(w => w.ActKey, StringComparer.Ordinal)
				.ToList();

			return new PageProcedureAnswer
			{
				Answered = true,
				Spoken = PageProcedureText.Opening(ways.Count),
				Notes = ways.Any(w => w.ActKey.StartsWith("skill:", StringComparison.Ordinal))
					? PageProcedureText.SkillCaveat
					: PageProcedureText.Caveat,
				Ways = ways,
			};
		}

		public async Task<bool> ReadsAsQuestionAsync(string page, string question, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return false;

			int act = 0;
			foreach (var a in await ActionsAsync(page, ct))
				foreach (var k in a.Keywords)
					act = Math.Max(act, ArabicLexicon.Weigh(said, k));

			// A TIE GOES TO THE ACT. Somebody typing an instruction that happens to weigh the same
			// as a question meant the instruction — they used a verb.
			return AskVocabulary.AskWeight(said) > act;
		}

		public async Task<bool> NamesAnActAsync(string page, string question, CancellationToken ct = default)
		{
			// THE SAME FUNCTION THE GOLDEN SUITE MEASURES. Both gates — one word is not an
			// instruction, and an act must out-say the question vocabulary — live in ActNaming
			// now, so a test can read this matcher's real number instead of a copy of it.
			var open = await ActionsAsync(page, ct);
			var named = ActNaming.Pick(question, Candidates(open));
			return ActNaming.IsAnInstruction(named, question);
		}

		/// <summary>Everything that selects this act: what it declares, and what a person approved.</summary>
		private IEnumerable<string> Phrases(IPageAction a)
		{
			foreach (var k in a.Keywords) yield return k;
			if (_learning == null) yield break;
			foreach (var k in _learning.PhrasesFor(a.Key)) yield return k;
		}

		/// <summary>The open acts as the matcher sees them — a key and every phrase that selects it.</summary>
		private IEnumerable<ActNaming.Candidate> Candidates(IReadOnlyList<IPageAction> open)
		{
			foreach (var a in open)
				yield return ActNaming.Candidate.Of(a, Phrases(a));
		}

		/// <summary>The act the sentence selects, and the LEARNED wording that selected it.</summary>
		/// <remarks>
		/// The second half exists because of what a learned phrase does to the act behind it. An
		/// act's own keywords are words the act already knows to subtract before it reads the rest
		/// of the sentence as a name, a quantity, a warehouse. A learned phrase is not in any of
		/// those lists, so «اعمل كارنيه للمريض ده نورة السالم» reached the register planner whole
		/// and it filed the patient under «اعمل كارنيه للمريض ده نورة السالم».
		///
		/// So the caller is told which learned wording did the selecting, and takes it back out of
		/// the sentence before the act reads what is left.
		/// </remarks>
		private (IPageAction? Act, string? Learned) Choose(IReadOnlyList<IPageAction> open, string question, bool elsewhere = false)
		{
			// Stemmed once, asked many times. ArabicLexicon handles the morphology — سجل, تسجيل,
			// سجّلت, المسجل are one stem — so no act has to list a word's inflections, which is the
			// list that could never be finished.
			//
			// THE WORDINGS A PERSON APPROVED COUNT HERE TOO, and Candidates puts them in beside the
			// declared ones. Never a wording the layer merely saw often: PhrasesFor hands back
			// nothing for an act until somebody who could run that act said so. The count is not
			// the authority, the person is. (AskLearning, the red line.) An approved phrase still
			// only SELECTS the act — it plans, it is shown, and it is confirmed, exactly as a
			// declared keyword's match is.
			var named = ActNaming.Pick(question, Candidates(open));
			if (named.Key == null) return (null, null);

			// AND IT STILL HAS TO BE AN INSTRUCTION.
			//
			// THIS LINE WAS MISSING, AND THE GAP WAS INVISIBLE TO THE GOLDEN SUITE. Picking an act
			// and deciding the sentence is an instruction are two separate questions, and only the
			// second one holds the gates: a one-word match that does not lead the sentence, a
			// question that out-says the act, and a sentence that NEGATES the very act it names.
			//
			// Both questions were asked on the route the model calls a QUESTION — NamesAnActAsync
			// asks them together. On the route the model calls an ACT, only the first was asked.
			// So «ما تسجلش وصول سالم» — do NOT record Salem's arrival — was measured as refused in
			// the suite and planned an arrival in the running product, because the suite exercised
			// the pair and the product here exercised half of it. Verified live on :7212 before
			// this line, and after.
			//
			// The two are now asked together everywhere. PageAiCatalogueTests states that, so the
			// halves cannot drift apart again by somebody calling only one of them.
			if (!ActNaming.IsAnInstruction(named, question, elsewhere)) return (null, null);

			var act = open.FirstOrDefault(a => string.Equals(a.Key, named.Key, StringComparison.Ordinal));
			if (act == null) return (null, null);

			// WHICH WORDING WON, AND WHETHER IT WAS LEARNED. Only a learned one is taken back out of
			// the sentence — an act already knows to subtract its own keywords before reading the
			// rest as a name or a quantity, and a declared phrase removed twice leaves it nothing.
			var learned = act.Keywords.Contains(named.Phrase!, StringComparer.Ordinal) ? null : named.Phrase;
			return (act, learned);
		}

		/// <summary>The sentence with a learned wording taken out of it, when anything is left.</summary>
		/// <remarks>
		/// WHEN ANYTHING IS LEFT, and that condition is the whole safety of it. If the learned
		/// wording IS the sentence — «اعمل كارنيه للمريض ده» and nothing else — removing it leaves
		/// the act nothing to read, and an act handed nothing may refuse rather than ask for the
		/// fields it needs. The sentence then goes through unchanged and the act does exactly what
		/// it did before anything was learned.
		/// </remarks>
		private static string Without(string question, string? learned)
		{
			if (string.IsNullOrWhiteSpace(learned)) return question;
			var i = question.IndexOf(learned, StringComparison.OrdinalIgnoreCase);
			if (i < 0) return question;
			var rest = (question.Remove(i, learned.Length)).Trim();
			return rest.Length == 0 ? question : rest;
		}

		private async Task<IReadOnlyList<AskSuggestion>> OfferAsync(string page, CancellationToken ct)
		{
			var culture = System.Globalization.CultureInfo.CurrentUICulture;
			return (await ActionsAsync(page, ct))
				.Select(a => new AskSuggestion
				{
					Label = a.Title.ForCulture(culture),
					Question = a.Example.ForCulture(culture),
				})
				.ToList();
		}

		// ---- running: the second, independent authority check ------------------------------------------

		/// <summary>The codes that mean a CONTROL refused, as opposed to the request being malformed.</summary>
		/// <remarks>
		/// The distinction is the whole reason the audit line exists. «plan_expired» and
		/// «unknown_action» are a browser sending something stale or wrong — noise, and there is
		/// nothing to investigate in them. The four here are a defence firing on a request that was
		/// well formed and was stopped anyway: no authority, an administrator's halt, the hourly
		/// ceiling, the same act with the same values twice. Those are the lines somebody reviewing
		/// an incident needs to be able to find, so they are the ones raised to a warning.
		/// </remarks>
		private static readonly HashSet<string> Defences =
			new(StringComparer.Ordinal) { "not_permitted", "stopped", "ceiling", "repeat" };

		/// <summary>The screen an act belongs to, for a refusal that sends the person there.</summary>
		private string? ScreenUrl(string page) =>
			_pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase))?.Url;

		public async Task<PageDone> RunAsync(string planId, CancellationToken ct = default)
		{
			// ONE LINE PER ATTEMPT, WHATEVER BECOMES OF IT.
			//
			// WHY. Until now a confirmed act that RAN wrote the row it was meant to write and said
			// nothing about itself, and a confirmed act that was REFUSED said nothing either. Both
			// outcomes left the same trace in the log — none — so the single question anybody asks
			// after a scare ("did it do it, or did we stop it?") could not be answered from the
			// record at all. A control that fires invisibly is indistinguishable from a control
			// that was never there, and the four controls added above all fire invisibly.
			//
			// So every exit from this method goes through here: the act, the screen, the outcome
			// code, and — only here — WHO. The learning log deliberately records no questioner,
			// because a question is free text and a log of what each named person asked their
			// employer's system is a surveillance artifact. This is the opposite case: an attempt
			// to WRITE to a record, and every system in the building already records who wrote
			// what. It is the employee's id and the request's correlation id, not their name and
			// not the sentence they typed — enough to follow one incident through the log, and not
			// a transcript of anybody's day.
			int? company = null, employee = null;
			Guid? trail = null;
			try
			{
				var who = await _context.TryGetCurrentAsync(ct);
				if (who != null) { company = who.CompanyId; employee = who.EmployeeId; trail = who.CorrelationId; }
			}
			catch (Exception)
			{
				// An audit line that can fail the act it audits is worse than no audit line. The line is simply
				// thinner — and the durable record below, which needs a company, refuses the act instead.
			}

			// THE STEPS WAITING BEHIND THIS PLAN GO BACK WITH EVERY EXIT, run or refused (AI-5). The caller
			// plans the next one only after a run that succeeded; any other outcome stops the chain, and
			// the person is told which steps were therefore not done rather than finding out later.
			IReadOnlyList<PageStep> rest = Array.Empty<PageStep>();
			string? module = null;

			AiActRunStart Start(string? actKey, string? page, PagePlan? planned) =>
				new(company ?? 0, employee, actKey ?? "", page ?? "", trail, AiActRunPlan.Json(planned));

			// `run` is the «Running» row written before the act, when there is one: then this exit FINISHES it.
			// Without one, an exit that names an act leaves a single finished row of its own. `record: false` only
			// when the record itself is what failed — writing a second row about a database that just refused the
			// first is not evidence, it is a retry.
			async Task<PageDone> Audit(string? actKey, string? page, PageDone done,
				long? run = null, PagePlan? planned = null, bool record = true)
			{
				var outcome = done.Ok ? "ran" : (done.Code ?? "refused");
				const string shape = "Page assistant act {Outcome}: {Act} on {Page} for employee {Employee}"
					+ " of company {Company} (trail {Trail}).";
				if (!done.Ok && done.Code != null && Defences.Contains(done.Code))
					_log?.LogWarning(shape, outcome, actKey, page, employee, company, trail);
				else
					_log?.LogInformation(shape, outcome, actKey, page, employee, company, trail);

				if (_runs != null && record)
				{
					var durable = done.Ok ? CrossBuy.Models.Context.Platform.AiActRunOutcome.Ran : CrossBuy.Models.Context.Platform.AiActRunOutcome.Refused;
					if (run is long id)
						await _runs.FinishAsync(id, company ?? 0, durable, done.Code, done.Id, done.Url);
					else
						await _runs.RecordAsync(Start(actKey, page, planned), durable, done.Code);
				}

				return done with { Then = rest, Module = module };
			}

			var plan = _plans.Take(planId);
			if (plan == null) return await Audit(null, null, new PageDone(false, PlanGone, "plan_expired"));
			rest = plan.Then;

			// A plan that is not runnable never reaches an act, whatever the browser sends.
			if (!plan.Ready) return await Audit(plan.ActionKey, plan.Page, new PageDone(false, NotReady, "not_ready"), planned: plan);

			var act = _actions.FirstOrDefault(a =>
				string.Equals(a.Key, plan.ActionKey, StringComparison.OrdinalIgnoreCase)
				&& (string.Equals(a.Page, plan.Page, StringComparison.OrdinalIgnoreCase)
					|| a.AlsoOn.Contains(plan.Page, StringComparer.OrdinalIgnoreCase)));
			if (act == null) return await Audit(plan.ActionKey, plan.Page, new PageDone(false, NotUnderstood, "unknown_action"), planned: plan);
			module = act.Module;

			// RE-DERIVED, NOT REMEMBERED. The plan carries no authority; this is a fresh company
			// resolution and a fresh question to the module's access service. A permission withdrawn
			// between seeing the plan and confirming it stops the act here.
			var scope = await ScopeAsync(act.Module, act.Action, ct);
			if (scope == null) return await Audit(act.Key, act.Page, new PageDone(false, NotPermitted, "not_permitted"), planned: plan);

			// HOW FAR A WRONG IDEA MAY TRAVEL — ASKED AFTER AUTHORITY AND BEFORE THE ACT.
			//
			// Authority says whether this person may do this thing at all; the budget says whether
			// it has already been done too often, or just now with these same values, or whether an
			// administrator has halted the assistant outright. They are different questions and the
			// order matters: somebody who may not do a thing should be told that, not told they are
			// over a limit for something they could never have done.
			//
			// This is the control the confirm card cannot be: it counts, and nobody has to read it.
			if (_budget?.Refuse(act.Key, plan.Parameters) is { } stop)
				return await Audit(act.Key, act.Page, new PageDone(false, stop.Said, stop.Code), planned: plan);

			// THE ADMINISTRATOR'S CONTROLS, asked now and never carried in the plan: a rule changed between the plan and
			// the press applies. A rule that cannot be read refuses. Above the ceiling an act with a real approval
			// workflow files into it below; one without is refused here and pointed at its own screen.
			var policy = _policy == null ? null : await _policy.CheckAsync(act, plan, scope, ct);
			if (policy is { Refuses: true }) return await Audit(act.Key, act.Page, new PageDone(false, policy.Said, policy.Code, null, ScreenUrl(act.Page)), planned: plan);
			// fail closed: "file it" for an act with no approval workflow is refused, never run as if within the limit
			if (policy?.Kind == AiPolicyKind.AboveCeilingFile && act is not IPageMoneyAct { Files: true })
				return await Audit(act.Key, act.Page, new PageDone(false, new AiPolicyVerdict(AiPolicyKind.AboveCeilingRefuse).Said, "above_ceiling", null, ScreenUrl(act.Page)), planned: plan);

			// NO RECORD, NO ACT. The «Running» row is written, in a scope of its own, before anything is touched; if it
			// cannot be written the act does not run. See SqlAiActRunLog for why this is not the act's transaction.
			long? run = null;
			if (_runs != null)
			{
				run = await _runs.StartAsync(Start(act.Key, act.Page, plan), ct);
				if (run == null) return await Audit(act.Key, act.Page, new PageDone(false, NoRecord, "audit_unavailable"), record: false);
			}

			PageDone done;
			try
			{
				done = policy?.Kind == AiPolicyKind.AboveCeilingFile && act is IPageMoneyAct filer && filer.Files
					? await filer.FileAsync(plan, scope, ct)
					: await act.ExecuteAsync(plan, scope, ct);
			}
			catch (Exception) when (run is long started)
			{
				// Whether the act's own transaction committed before it threw is not known here, so the row says
				// Error — shown as not confirmed, never as done — and the exception goes on to the caller unchanged.
				await _runs!.FinishAsync(started, company ?? 0, CrossBuy.Models.Context.Platform.AiActRunOutcome.Error, "exception", null, null);
				throw;
			}

			// THE JOB GOT DONE. If this visit was refused a few minutes ago, the wording that
			// failed was a way of asking for THIS act, and that pair is written down.
			//
			// It is written down as evidence and nothing more: an act's wording never comes into
			// force on its own, at any count, by any path. It waits for somebody who holds the
			// act's own authority to read it. That is the red line, and it is in AskLearning so
			// that a test can state it rather than trust this comment.
			//
			// Only a run that SUCCEEDED counts. A refused or failed execute is not somebody
			// getting their work done, and treating it as one would teach the assistant from the
			// times it was wrong twice over.
			if (done.Ok) _learning?.Did(act.Page, act.Key, LessonKind.Act);

			// COUNTED ONLY WHEN IT HAPPENED. A refused or failed execute is not work done, and
			// counting it would spend somebody's hour on acts that never touched a row — and let a
			// loop of FAILING acts run for ever, which is the shape that renamed every file in a
			// directory onto one name.
			if (done.Ok) _budget?.Did(act.Key, plan.Parameters);

			return await Audit(act.Key, act.Page, done, run);
		}
	}

	/// <inheritdoc cref="IPagePlanStore"/>
	public sealed class PagePlanStore : IPagePlanStore
	{
		private readonly IMemoryCache _cache;
		private readonly IHttpContextAccessor _http;

		/// Short, because a plan is about a board that moves. Ten minutes after it was drawn, the
		/// queue number it names may belong to somebody else.
		private static readonly TimeSpan Forget = TimeSpan.FromMinutes(10);

		public PagePlanStore(IMemoryCache cache, IHttpContextAccessor http)
		{
			_cache = cache ?? throw new ArgumentNullException(nameof(cache));
			_http = http ?? throw new ArgumentNullException(nameof(http));
		}

		/// Null whenever the plan cannot be bound to a signed-in person — never a shared bucket.
		private string? Key(string? planId)
		{
			if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64) return null;
			var user = _http.HttpContext?.User;
			if (user?.Identity?.IsAuthenticated != true) return null;
			var who = user.Identity.Name;
			if (string.IsNullOrWhiteSpace(who)) return null;
			return "pageplan:" + who + ":" + planId;
		}

		public void Keep(PagePlan plan)
		{
			if (plan == null) return;
			var k = Key(plan.Id);
			if (k == null) return;
			_cache.Set(k, plan, Forget);
		}

		/// TAKE, NOT GET. A confirmed plan is removed as it is handed over, so pressing confirm
		/// twice — a double click, a retried request — cannot run the same act twice.
		public PagePlan? Take(string? planId)
		{
			var k = Key(planId);
			if (k == null) return null;
			if (!_cache.TryGetValue(k, out PagePlan? plan)) return null;
			_cache.Remove(k);
			return plan;
		}
	}
}
