using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE ASSISTANT ON THE PAGE ITSELF — IT REPORTS, OR IT DOES THE WORK.
	//
	// The Ask layer beside this one answers QUESTIONS, and it answers them from anywhere: a floating
	// button in the corner of every layout. That is the right shape for "how many items are below
	// their minimum", and the wrong shape for the person standing at a reception desk with a queue
	// in front of them. They are not asking the system a question. They are doing a job, on one
	// screen, over and over, and what they want from an assistant is either
	//
	//   · TELL ME WHERE THIS SCREEN STANDS  — the report: the figures on this page, read for them,
	//     with the things that need attention said out loud rather than left to be noticed; or
	//   · DO IT FOR ME                      — the assistant carries out the screen's own work.
	//
	// WHY THIS IS NOT THE ASK LAYER WITH A WRITE BOLTED ON. Ask's whole guarantee is that no path
	// exists from text to a mutation: a handler reads, and that is all it can do. Adding a write to
	// IAskHandler would spend that guarantee. So doing is a SEPARATE catalogue with its own
	// contract, and the one thing that makes it safe is the shape of that contract: an action cannot
	// write in one step. It PLANS first, and the plan is shown to the person, field by field, with
	// its problems under the fields they belong to. Only a plan the person then confirms is run.
	//
	// THE OWNER'S STANDING RULE IS THE DESIGN, NOT A DECORATION ON IT: every save asks first and
	// names what it saves. An assistant that writes on the strength of a sentence it parsed would
	// break that rule in the one place where breaking it is least recoverable — a machine acting on
	// a misread instruction, at speed, on a patient's file. Two phases is how the rule survives
	// contact with an assistant that acts.
	//
	// AUTHORITY IS RE-DERIVED ON BOTH PHASES. The plan is not a capability. It carries no company,
	// no permission and no identity — only the values to replay — and RunAsync re-resolves the
	// company from the server and re-asks the module's own access service, exactly as PlanAsync did.
	// A plan made a minute ago by someone whose permission has since been withdrawn does not run.
	// =================================================================================================

	/// One figure on a page's report: what the screen's own tiles show, read aloud.
	/// <param name="Attention">This figure is why someone should look. Rendered as the emphasis,
	/// never as a colour of its own — the brand palette has no "warning" hue (owner's standing rule).</param>
	public sealed record PageFigure(string Key, AskText Label, string Value, bool Attention = false);

	/// Something on this page that needs a person. Separated from the figures because a count and a
	/// consequence are different sentences: "٣ غير موثّقين" is a figure, "ثلاث حالات ستصل للطبيب
	/// بلا تغطية" is a finding.
	public sealed record PageFinding(AskText Text, bool Attention = true);

	/// What this screen looks like right now, said in sentences rather than left in tiles.
	public sealed class PageReport
	{
		public bool Answered { get; init; }
		public AskRefusal Refusal { get; init; } = AskRefusal.None;
		public AskText? Message { get; init; }

		/// THE ONE SENTENCE. Built by the page from its own figures, never by a model, so it cannot
		/// say anything the data does not — the same discipline AskAnswer.Spoken keeps.
		public AskText? Spoken { get; init; }

		public IReadOnlyList<PageFigure> Figures { get; init; } = Array.Empty<PageFigure>();
		public IReadOnlyList<PageFinding> Findings { get; init; } = Array.Empty<PageFinding>();
		public AskProvenance Provenance { get; init; } = new();
		public DateTime AtUtc { get; init; } = DateTime.UtcNow;

		public static PageReport Refuse(AskRefusal why, AskText message) =>
			new() { Answered = false, Refusal = why, Message = message };
	}

	/// ONE FIELD THE ASSISTANT WOULD WRITE, and what is wrong with it.
	///
	/// <param name="Problem">Null when the value is good. When it is not, it is shown UNDER THIS
	/// FIELD and nowhere else — never gathered into a notice at the top and never a toast. That is
	/// the owner's standing rule for every form in the product, and a plan is a form the assistant
	/// filled in: the person has to see which value is wrong, not that something is.</param>
	/// <param name="Photo">
	/// WHEN THIS FIELD IS A PERSON, THEIR FACE. The standing rule across the product is that a
	/// person is shown, never a glyph standing in for one — and on a confirmation it earns its
	/// place twice over: the desk is about to act on a patient, and a face is checked in a glance
	/// where a file number has to be read. Null when the field is not a person; an empty path when
	/// they have no photo on file, which draws their initials rather than a stranger's icon.
	/// </param>
	/// <param name="Detail">A second line under the value — the clinic, the file number, the age.</param>
	/// <param name="Initials">
	/// What stands in their place when there is no photograph. Computed on the SERVER by the same
	/// helper the desk's own rows use, never in the browser: a second implementation of "the first
	/// letter of the first two words" drifts, and the drift shows as one spelling of a person's
	/// initials in the search box and another on the confirmation of an act about them.
	/// </param>
	/// <param name="Problem">What STOPS this act. A plan with one is not runnable — see PagePlan.Ready.</param>
	/// <param name="Warning">
	/// What must be READ before confirming, and may be overruled by the person reading it. The
	/// distinction is not cosmetic: written as a Problem, a radiology contrast alert made every
	/// flagged exam permanently unreachable through the assistant, although the department's own
	/// button has always let the radiographer proceed on their own judgement. Written into the
	/// value instead it reads as ordinary text and gets skipped. A warning is the honest third
	/// thing — louder than a value, not a veto.
	/// </param>
	public sealed record PagePlanField(string Key, AskText Label, string? Value, AskText? Problem = null,
		string? Photo = null, string? Detail = null, string? Initials = null, AskText? Warning = null);

	/// <summary>One of the people a shared name could mean, as something to press.</summary>
	/// <remarks>
	/// A separate shape from AskSuggestion, which is the whole Ask layer's contract and carries
	/// nothing but a label and a question. A disambiguation at a reception desk is a row of PEOPLE,
	/// and a row of people without faces is a list of strings that all look alike — which is the
	/// exact moment the wrong patient gets picked.
	/// </remarks>
	public sealed record PageChoice(string Label, string? Detail, string? Photo, string Question, string? Initials = null);

	/// WHAT THE ASSISTANT IS ABOUT TO DO, before it does any of it.
	public sealed record PagePlan
	{
		/// Server-issued. The browser sends this back to confirm, so what runs is what was shown —
		/// a browser that posted the FIELDS back could edit them between seeing and confirming.
		public string Id { get; init; } = "";
		public string Page { get; init; } = "";
		public string ActionKey { get; init; } = "";
		public AskText? ActionTitle { get; init; }

		/// <summary>What confirming this costs if it was a mistake. See <see cref="PageUndo"/>.</summary>
		/// <remarks>
		/// STAMPED BY THE GATE FROM THE ACT'S OWN DECLARATION, not set by the planner. A planner
		/// that could choose its own tier is a planner that can describe an irreversible act as a
		/// reversible one, and the person reading the confirm card has no way to tell.
		///
		/// Final by default here too, for the same reason it is Final on the act: a plan that
		/// arrives without a tier must not be the one that confirms most easily.
		/// </remarks>
		public PageUndo Undo { get; init; } = PageUndo.Final;

		public AskRefusal Refusal { get; init; } = AskRefusal.None;
		public AskText? Message { get; init; }

		/// THE SENTENCE THE PERSON CONFIRMS. Not "proceed?" — the act, named: who, where, what
		/// changes. A confirmation that does not say what it confirms trains people to press yes.
		public AskText? Summary { get; init; }

		public IReadOnlyList<PagePlanField> Fields { get; init; } = Array.Empty<PagePlanField>();

		/// What ExecuteAsync replays. Never read by the browser and never sent to it.
		public IReadOnlyDictionary<string, string?> Parameters { get; init; }
			= new Dictionary<string, string?>();

		/// Offered when nothing could be planned: what this page CAN be asked to do.
		public IReadOnlyList<AskSuggestion> Suggestions { get; init; } = Array.Empty<AskSuggestion>();

		/// The people a shared name could have meant. Pressing one re-asks with their file number.
		public IReadOnlyList<PageChoice> Choices { get; init; } = Array.Empty<PageChoice>();

		/// <summary>THE STEPS STILL WAITING BEHIND THIS ONE, when it is one step of several (AI-5).</summary>
		/// <remarks>
		/// Held on the server with the plan and never sent to the browser, for the same reason the
		/// parameters are not: what runs next is what the person was shown, not what a page posts
		/// back. Nothing in it is planned yet — each is planned only after the one before it RAN,
		/// so a step can find what the step before it made, and a failure stops the rest.
		/// </remarks>
		public IReadOnlyList<PageStep> Then { get; init; } = Array.Empty<PageStep>();

		/// <summary>Which step of a chain this plan is, when it is one. Server-side, like <see cref="Then"/>.</summary>
		public PageStep? Step { get; init; }

		/// Runnable only when every field is good. Computed, never set — a flag a planner could set
		/// by hand is a flag that will one day be set by hand on a plan with a bad field in it.
		public bool Ready
		{
			get
			{
				if (Refusal != AskRefusal.None) return false;
				foreach (var f in Fields) if (f.Problem != null) return false;
				return Fields.Count > 0;
			}
		}

		public static PagePlan Refuse(string page, AskRefusal why, AskText message,
			IReadOnlyList<AskSuggestion>? offer = null) =>
			new()
			{
				Page = page,
				Refusal = why,
				Message = message,
				Suggestions = offer ?? Array.Empty<AskSuggestion>(),
			};
	}

	/// The outcome of running a plan.
	/// <param name="Url">Where the person should now be looking, when the act moved them somewhere.</param>
	public sealed record PageDone(bool Ok, AskText Message, string? Code = null, int? Id = null, string? Url = null)
	{
		/// <summary>HOW THE NEXT STEP CAN NAME WHAT THIS ONE MADE — a file number, never a name.</summary>
		/// <remarks>
		/// «افتح ملفًا لسالم ثم سجّل وصوله»: the second step says «him», and the only honest way to
		/// say who that is, is the number the first step was just given. It is the same move the
		/// people-picker makes — the sentence re-asked with the file number added — so the next act
		/// finds the record by its exact number and the person still sees who it is before saying
		/// yes. Null for an act that made nothing a later step could name.
		/// </remarks>
		public string? Subject { get; init; }

		/// <summary>The module of the act that ran. Stamped by the gate, never by the act.</summary>
		public string? Module { get; init; }

		/// <summary>The steps that were waiting behind this one. The gate hands them back, run or refused.</summary>
		public IReadOnlyList<PageStep> Then { get; init; } = Array.Empty<PageStep>();
	}

	/// <summary>ONE PART OF A SENTENCE THAT ASKED FOR SEVERAL JOBS, and the screen it belongs to.</summary>
	/// <param name="Number">Its place in the sentence, from 1.</param>
	/// <param name="Of">How many parts the sentence had.</param>
	/// <param name="Page">The screen whose act this part names — the one it is planned and gated on.</param>
	/// <param name="Said">The words of this part, as the person wrote them.</param>
	public sealed record PageStep(int Number, int Of, string Page, string Said);

	/// <summary>A person on an answer — the shape a screen about people answers in.</summary>
	public sealed record PagePerson(string Name, string? Detail, string? Photo, string? Initials, string? Url = null);

	/// <summary>WHAT THIS SCREEN CAN SAY ABOUT ITSELF, beyond its figures.</summary>
	/// <remarks>
	/// The third rung, and it exists because of a question the other two could not take. «قائمة
	/// المرضى» is not an act — nothing is written — and the Ask layer refuses it on purpose: the
	/// patient register is closed until a treating-relationship rule exists in the permission
	/// model, and that refusal is correct.
	///
	/// But on a RECEPTION DESK the words do not mean the register. They mean today's board: who is
	/// here, where they are in the queue, which doctor they are for — the same rows already on the
	/// screen behind the panel, under the same permission. A screen is allowed to answer about
	/// ITSELF without that answer becoming a question the whole product can be asked.
	///
	/// So this is deliberately PAGE-SCOPED. It widens nothing globally: an IPageAi answers only
	/// about what its own screen already shows.
	/// </remarks>
	public sealed record PageAnswer
	{
		public bool Answered { get; init; }

		/// <summary>THE SCREEN THAT ANSWERED. Stamped by the gate, never by a page.</summary>
		/// <remarks>
		/// Six defects in this layer were the same shape: a true sentence about a subject nobody
		/// asked about. None was visible in the reply, because the reply never said where it came
		/// from — the stock board's figures and the emergency department's read identically once
		/// the words were on the screen. Reporting the page turns "that sounds right" into
		/// something a test can fail on, and it is why the routing eval set can exist at all.
		///
		/// It is NOT a permission and nothing is decided by it. Each page has already resolved the
		/// company and checked its own module action before it could produce an answer at all;
		/// this is a label on work already authorised.
		/// </remarks>
		public string Page { get; init; } = "";
		public AskText? Spoken { get; init; }
		/// Reference the reader reaches for second — what the list does and does not cover.
		public AskText? Notes { get; init; }
		public IReadOnlyList<PagePerson> People { get; init; } = Array.Empty<PagePerson>();

		/// <summary>ANSWERS THE PAGE WORKED OUT ITSELF, stated so nothing has to infer them.</summary>
		/// <remarks>
		/// Who has waited longest, who is next, what is overdue. A small model asked to compare two
		/// numbers in a list gets it wrong often enough to matter — it named the wrong patient twice
		/// here — while the service that drew the list knows the answer exactly. Computing it and
		/// writing it down turns a reasoning task into a reading task, which is the trade this whole
		/// layer is built on.
		/// </remarks>
		public IReadOnlyList<string> Facts { get; init; } = Array.Empty<string>();
	}

	/// A SCREEN THE ASSISTANT KNOWS. One per page; the page key is what the view passes.
	public interface IPageAi
	{
		/// Stable key, e.g. "hospital.frontdesk". The view names it; nothing else selects a page.
		string Page { get; }
		/// The module scope whose authority gates this page, e.g. EntityRegistry.ScopeHospital.
		string Module { get; }
		/// The action within that module that merely READING this page's report requires.
		string Action { get; }
		AskText Title { get; }

		/// <summary>HOW SOMEBODY GETS TO THIS SCREEN — the menu path, in their own language.</summary>
		/// <remarks>
		/// Declared because an assistant that can say WHAT is wrong and DO the fix should also be
		/// able to say WHERE. Asked «ازاي اسجل فاتورة مشتريات», the first build answered "4 orders
		/// are open, worth 6,635.00" — a true figure, and no use at all to somebody asking which
		/// screen to open. The menu path rather than a URL: people navigate by what the menu says,
		/// and a URL typed into a bar is not how anybody is taught to use this product.
		/// </remarks>
		AskText Where => AskText.Of("", "");

		/// <summary>The address behind that path, for a link the person can press.</summary>
		string Url => "";

		Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default);

		/// <summary>THE VOCABULARIES THIS SCREEN ANSWERS ABOUT — what it is for, in words.</summary>
		/// <remarks>
		/// Declared so that CHOOSING a screen is a measurement rather than a filing order.
		///
		/// Half the hospital says "what is waiting" and "what is overdue" with the same words, so a
		/// question that names no screen used to be answered by whichever page was REGISTERED first
		/// and happened to claim it: «ايه المتأخر في النتائج» came back as "no dose is overdue",
		/// which is a true sentence about the wrong subject — the ward answered a question about
		/// results. Registration order is not a fact about the question.
		///
		/// These keys are the same AskVocabulary concepts the page's own AnswerAsync tests, so there
		/// is no second list to drift: the page says what it is about once, and both the choosing
		/// and the answering read it. A page that declares nothing is simply never preferred — it is
		/// still asked, exactly as before.
		/// </remarks>
		IReadOnlyCollection<string> Subjects => System.Array.Empty<string>();

		/// <summary>WORK DONE ON THIS SCREEN THAT THE ASSISTANT DOES NOT PERFORM.</summary>
		/// <remarks>
		/// Registering a patient, correcting a file, rescheduling an appointment. These are the
		/// things people actually ask about first, and until now the assistant could not speak
		/// about any of them: the only vocabulary it had was its own acts, so the most ordinary
		/// question at a reception desk came back as "I did not understand."
		///
		/// Declared here rather than written as a guide for the usual reason — a guide beside the
		/// code says the old thing confidently after the screen moves. A task names its authority,
		/// and the gate checks it before the task is so much as mentioned.
		/// </remarks>
		IReadOnlyList<PageTask> Tasks => System.Array.Empty<PageTask>();

		/// <summary>Answer a question ABOUT THIS SCREEN, or null to let the Ask layer have it.</summary>
		/// <remarks>
		/// Null is the normal answer. A page claims a question only when the words plainly mean the
		/// thing this screen is: a page that answered generously would quietly take questions the
		/// Ask layer answers better, and its refusals would look like the product's.
		/// </remarks>
		Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
			=> Task.FromResult<PageAnswer?>(null);

		/// <summary>Does this screen hold the SUBJECT this sentence names, by name?</summary>
		/// <remarks>
		/// A SECOND, MUCH NARROWER QUESTION THAN AnswerAsync, and it exists because of one report.
		/// Asked «دكتور احمد زكريا» at the reception desk, the router sent the sentence to
		/// the appointments screen, which answered «لا مواعيد اليوم» — true of the day, and
		/// nothing to do with the man, who was in paediatrics with his clinic open and who the
		/// very next question listed. The name in the sentence was dropped by every layer that
		/// touched it.
		///
		/// So a screen may say «that person is MINE». Not "I could answer this" — that is
		/// AnswerAsync and almost every screen says yes to it by reciting its own figures. This
		/// is "the sentence names a record I hold", which is evidence, and it is allowed to
		/// outrank the router for exactly that reason.
		///
		/// FALSE IS THE DEFAULT AND COSTS NOTHING. A page that does not implement it changes in
		/// no way, and a page that does must look the name up for real — claiming on a word like
		/// «دكتور» rather than on a name would make this a worse router, not a better one.
		/// </remarks>
		Task<bool> ClaimsAsync(string question, AskScope scope, CancellationToken ct = default)
			=> Task.FromResult(false);
	}

	/// ONE THING THE ASSISTANT CAN DO ON A PAGE, in the person's place.
	/// <summary>HOW MUCH OF THIS CAN BE TAKEN BACK — declared, so the confirm step can say so.</summary>
	/// <remarks>
	/// The confirm card currently asks the same question for every act: here is what I will do,
	/// shall I. But "change this scan's priority to urgent" and "dispense this controlled drug"
	/// are not the same question, and asking them in the same words trains people to press yes —
	/// which is the whole failure mode a confirm step exists to prevent. Approval fatigue is not
	/// a user problem; it is caused by confirming trivia in the same voice as the irreversible.
	///
	/// Three tiers, because the product genuinely has three and not more:
	///
	/// · <b>Reversible</b> — the same screen has an act that puts it back. Reassign the bay, move
	///   the stage, change the priority, rewrite the handover note. Confirm plainly and quickly.
	///
	/// · <b>Correctable</b> — it cannot be undone, but there IS a real correction path, and in
	///   this product that path is always a REVERSING ENTRY and never a deletion (the standing
	///   rule: corrections reverse, history stays whole). An invoice, a receipt, a stock
	///   transfer. The confirm must name the correction, not just warn.
	///
	/// · <b>Final</b> — it is in a person's record or it has physically left the building. A
	///   dispensed drug is in the patient's hand; a verified result is on the chart and a doctor
	///   may already have acted on it. Nothing in software undoes these. The confirm says so.
	///
	/// THE DEFAULT IS Final, AND THAT IS DELIBERATE. An act whose author did not think about
	/// reversibility gets the most cautious confirmation, not the least. The cost of being wrong
	/// in this direction is one extra sentence to read; in the other direction it is a drug
	/// dispensed behind a button that looked like changing a priority.
	/// </remarks>
	public enum PageUndo
	{
		/// The same screen can put it back.
		Reversible,
		/// Not undoable, but a reversing entry corrects it and history stays whole.
		Correctable,
		/// In someone's record, or gone. Software does not take it back.
		Final,
	}

	/// <summary>How a surface says its authority is ABOUT THE CALLER: <c>Action => PageAuthority.Self("employee-request")</c>.</summary>
	/// <remarks>
	/// The gate then asks the module that action with the caller as the subject instead of with no subject.
	/// For a self-service right that is the only honest question — HR refuses "employee-request" about
	/// nobody, on purpose — and it can widen nothing: the answer is the one the self-service screen gets.
	/// </remarks>
	public static class PageAuthority
	{
		public const string SelfPrefix = "self:";
		public static string Self(string action) => SelfPrefix + action;
		public static bool IsSelf(string action, out string bare)
		{
			if (action != null && action.StartsWith(SelfPrefix, StringComparison.Ordinal))
			{ bare = action.Substring(SelfPrefix.Length); return true; }
			bare = action ?? "";
			return false;
		}
	}

	public interface IPageAction
	{
		string Page { get; }

		/// <summary>What confirming this costs if it was a mistake. See <see cref="PageUndo"/>.</summary>
		/// <remarks>
		/// Defaulted to the most cautious value, never to the most convenient. Every act in the
		/// product declares its own, so none is sitting on this default by accident — but the
		/// default has to be Final so that the NEXT one, written in a hurry, is safe before
		/// anybody reviews it.
		/// </remarks>
		PageUndo Undo => PageUndo.Final;

		/// <summary>OTHER SCREENS THIS ACT ALSO BELONGS ON.</summary>
		/// <remarks>
		/// Checking a patient in is the front desk's act, and it is also the act a nurse on a ward
		/// needs at the moment the patient walks past them. Rather than copy it onto every screen —
		/// or give every screen every act — an act names the pages it belongs on. The AUTHORITY does
		/// not change: it is still gated by the module action it declares, so reaching it from the
		/// ward widens nobody's permission, it only saves the walk.
		/// </remarks>
		IReadOnlyCollection<string> AlsoOn => System.Array.Empty<string>();

		/// Stable key, e.g. "frontdesk.arrive".
		string Key { get; }
		string Module { get; }

		/// THE AUTHORITY THIS ACT NEEDS — the same one the screen's own button needs, never "read".
		/// A screen whose Save is gated by "book" must not have an assistant that books under the
		/// permission to look at the page.
		string Action { get; }

		AskText Title { get; }
		/// Shown as a chip the person can press instead of typing, so the catalogue is discoverable.
		AskText Example { get; }

		/// <summary>THE SAME JOB DONE BY HAND, step by step — what to press and in what order.</summary>
		/// <remarks>
		/// An assistant that only knows how to do the work itself is no use to somebody learning the
		/// product, and no use at all when they want to understand what they are about to confirm.
		///
		/// THESE STEPS ARE NOT DOCUMENTATION AND MUST NOT READ LIKE IT. Written prose about a screen
		/// drifts the moment the screen changes and nothing fails — which is the worst kind of wrong,
		/// because it stays confident. So a step says only what this act already KNOWS to be true:
		/// the screen it runs on, the authority it needs, the fields it will refuse without. The
		/// surrounding answer derives the screen and the permission from the declarations rather
		/// than repeating them here, so the only thing that can go stale is the order of presses —
		/// and a test pins that every act which claims steps still points at a registered page.
		///
		/// Empty is a legitimate answer: it means "there is no by-hand path worth describing",
		/// and the procedure layer says so rather than inventing one.
		/// </remarks>
		IReadOnlyList<AskText> Steps => System.Array.Empty<AskText>();
		/// Words that select this act while no model is wired. Deterministic: a word on no list
		/// selects nothing, and nothing is approximated.
		IReadOnlyCollection<string> Keywords { get; }

		/// <summary>WHAT THIS ACT NEEDS READ OUT OF A SENTENCE, in words rather than in regexes.</summary>
		/// <remarks>
		/// Declaring nothing is the default and costs nothing: the act reads its own sentence exactly
		/// as it always did. Declaring a field asks the reading layer to label that part of the
		/// sentence for it — see PageReading, and the grounding rule that governs what it is allowed
		/// to hand back. An act that declares fields must still work when it is handed none of them.
		/// </remarks>
		IReadOnlyList<PageField> Reads => System.Array.Empty<PageField>();

		/// Read-only. Works out what would be written and what is wrong with it; writes nothing.
		Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default);

		/// <summary>The same, with the sentence already read into the fields this act declared.</summary>
		/// <remarks>
		/// THE DEFAULT IGNORES THE READING ENTIRELY, which is what makes this safe to add to an
		/// interface that twenty acts implement: an act which has not opted in behaves identically,
		/// and an act which has is handed PageReading.Nothing whenever there is no engine. There is
		/// no arrangement of this layer in which an act gets a worse answer than it had before.
		/// </remarks>
		Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default) => PlanAsync(question, scope, ct);

		/// Runs a plan this same action produced. Called only after the person confirmed it and
		/// only after the gate re-checked the authority.
		Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);
	}

	/// The gate. Resolves the company, finds the page, checks the authority, then delegates — the
	/// same five steps AskService takes, because a second way of deciding authority is a second way
	/// of getting it wrong.
	public interface IPageAssistant
	{
		Task<PageReport> ReportAsync(string page, CancellationToken ct = default);

		/// The acts this caller may actually run here, already filtered by their authority, so an
		/// act they cannot run is never offered to them.
		Task<IReadOnlyList<IPageAction>> ActionsAsync(string page, CancellationToken ct = default);

		/// <summary>May this caller read this screen's assistant at all?</summary>
		/// <remarks>
		/// The same five steps as everything else here, asked without running anything — for the
		/// screens that have to LIST pages rather than ask them. It is exposed so that such a
		/// screen re-derives the authority through this gate instead of writing a second copy of
		/// it, which is how two ways of deciding the same thing start to disagree.
		/// </remarks>
		Task<bool> MayReadAsync(string page, CancellationToken ct = default);

		/// <summary>"Did you mean…": the other reading's screen, said under an answer from a different one; null when none.</summary>
		/// <remarks>
		/// When the two catalogue orders disagree (ScreenChoice.Uncertain), one of the two is right in 17 of 21 measured
		/// cases — so an answer from the first is followed by the second's name, when the asker may open it.
		/// </remarks>
		async Task<AskText?> AlsoAsync(ScreenChoice choice, string? answeredBy, CancellationToken ct = default)
		{
			if (!choice.Uncertain || choice.Alternative is not string alt || alt == ScreenChooser.None) return null;
			if (string.Equals(alt, answeredBy, StringComparison.OrdinalIgnoreCase)) return null;
			if (TitleOf(alt) is not AskText title || !await MayReadAsync(alt, ct)) return null;
			return AskText.Of($"وإن كان سؤالك عن «{title.Ar}»، فاسألني عنها بالاسم.",
				$"If you meant “{title.En}”, ask me about it by name.");
		}

		/// <summary>«ما هذه الشاشة؟» — the screen introduced from its own declaration, or null.</summary>
		/// <remarks>Null when the sentence is anything else, or the caller may not read this screen.</remarks>
		Task<AskText?> IntroduceAsync(string page, string question, CancellationToken ct = default);

		/// <summary>The sentence cut into several acts of this screen, or null when it names one (or none).</summary>
		/// <remarks>Every part is an act by the same closed matcher; each is planned and confirmed on its own.</remarks>
		Task<IReadOnlyList<string>?> StepsAsync(string page, string question, CancellationToken ct = default);

		/// <summary>The sentence cut into ordered steps, each on the screen whose act it names (AI-5).</summary>
		/// <remarks>
		/// Null when the sentence names one job, or when any part has no screen this caller may use —
		/// then it is not a chain, and the single planner has it. The default keeps every part on this
		/// screen, which is exactly what StepsAsync already promised.
		/// </remarks>
		async Task<IReadOnlyList<PageStep>?> ChainAsync(string page, string question, CancellationToken ct = default)
		{
			var parts = await StepsAsync(page, question, ct);
			if (parts == null) return null;
			var steps = new List<PageStep>();
			foreach (var part in parts) steps.Add(new PageStep(steps.Count + 1, parts.Count, page, part));
			return steps;
		}

		/// <summary>Plans one step of a chain, carrying what the step before it made, and keeps the rest behind it.</summary>
		/// <remarks>Nothing is written. The default plans the words alone and carries nothing.</remarks>
		Task<PagePlan> PlanStepAsync(PageStep step, IReadOnlyList<PageStep> then, PageDone? before,
			CancellationToken ct = default) => PlanAsync(step.Page, step.Said, ct);

		/// <summary>A person picked on a step's card: that step re-planned, with the steps behind it still waiting.</summary>
		/// <remarks>Null when the sentence is not a pick this caller was offered on a step of a chain. The default holds no chains.</remarks>
		Task<PagePlan?> ResumeAsync(string question, CancellationToken ct = default) => Task.FromResult<PagePlan?>(null);

		/// Free text in, a PLAN out. Nothing is written.
		Task<PagePlan> PlanAsync(string page, string question, CancellationToken ct = default);

		/// Runs a plan by its id, after re-deriving the authority from scratch.
		Task<PageDone> RunAsync(string planId, CancellationToken ct = default);

		/// What this screen can say about itself, or null when the question is not its own.
		Task<PageAnswer?> AnswerAsync(string page, string question, CancellationToken ct = default);

		/// <summary>Does THIS screen hold the subject the sentence names? See IPageAi.ClaimsAsync.</summary>
		Task<bool> ClaimsAsync(string page, string question, CancellationToken ct = default);

		/// <summary>Is the sentence asking about this screen's STATE, rather than anything else?</summary>
		/// <remarks>
		/// True for «في حاجة محتاجة مني» and for a question naming one of the screen's own
		/// subjects; false for «تقدر تفيدني في تصميم التقرير». Used to decide whether a report is
		/// a fair answer, because a report answers one question and only one.
		/// </remarks>
		Task<bool> AsksAboutScreenAsync(string page, string question, CancellationToken ct = default);

		/// <summary>What the MODEL makes of this sentence — the kind, and what it is about.</summary>
		/// <remarks>
		/// Asked before the vocabularies, and Unknown whenever the model is cold, unreachable or
		/// unsure — in which case everything behind this works exactly as it did. The model picks
		/// from the registered catalogue only and holds no authority; see PageRouter.
		/// </remarks>
		Task<PageRoute> ReadAsync(string page, string question, CancellationToken ct = default);

		/// <summary>The screen this question is really about, when it is not this one.</summary>
		/// <remarks>
		/// Null when the question belongs here, or belongs nowhere this product knows.
		///
		/// EXISTS BECAUSE THE CHAT HAD NOWHERE TO PUT AN OFF-TOPIC QUESTION. Asked «محتاج تقرير
		/// مبيعات» on an inventory screen, the conversation handed the local model the INVENTORY
		/// report as its only context, and the model did the only thing it could with it: it
		/// paraphrased it. The owner asked about sales and was read the stock figures back.
		///
		/// Grounding a model on a report and asking it something the report cannot answer does not
		/// produce a refusal. It produces a confident summary of the wrong thing — which is the
		/// defect this whole layer keeps finding in new places.
		/// </remarks>
		Task<PageBelonging?> BelongsElsewhereAsync(string page, string question, CancellationToken ct = default);

		/// <summary>The act on another screen this instruction names, and that screen — or null.</summary>
		/// <remarks>Only acts and screens the caller may use; nothing is planned or run. See PageAssistant.</remarks>
		Task<PageBelonging?> ActElsewhereAsync(string? page, string question, CancellationToken ct = default);

		/// <summary>Is this sentence asking HOW, rather than asking a figure or giving an order?</summary>
		/// <remarks>
		/// Checked BEFORE the ask-versus-act weighing and short-circuiting it, because a how-to is
		/// not a weaker version of either: «ازاي اسجل فاتورة مشتريات» contains the whole buying
		/// vocabulary and will always out-weigh anything if it is allowed into that contest, which
		/// is exactly how it came back as "4 orders are open, worth 6,635.00".
		/// </remarks>
		Task<bool> ReadsAsHowToAsync(string page, string question, CancellationToken ct = default);

		/// <summary>How the work is done — the screen, the authority, and the steps.</summary>
		/// <remarks>
		/// Assembled from declarations the running system already depends on, never from prose
		/// written beside the code. Only acts this caller may run are named. See PageProcedure.
		/// </remarks>
		Task<PageProcedureAnswer> HowToAsync(string page, string question, CancellationToken ct = default);

		/// <summary>Does this sentence read more like a QUESTION than like an act on this screen?</summary>
		/// <remarks>
		/// The caller uses it to decide which to TRY first, never to refuse either. See
		/// PageAssistant for why filing order is not an answer to the overlap.
		/// </remarks>
		Task<bool> ReadsAsQuestionAsync(string page, string question, CancellationToken ct = default);

		/// <summary>Does this screen's own catalogue POSITIVELY name an act for this sentence?</summary>
		/// <remarks>
		/// NOT THE OPPOSITE OF ReadsAsQuestionAsync, and the difference is the whole point of it.
		/// That one answers "which of the two says more", and says ACT for a sentence where BOTH say
		/// nothing — a tie at zero. This one answers "did a declared phrase of a declared act
		/// actually match", which is evidence rather than the absence of it.
		///
		/// IT EXISTS BECAUSE THE MODEL OVERRULED THE CATALOGUE, TWICE, DETERMINISTICALLY.
		/// «افتح ملف لست اسمها هدى العجمي Huda Alajmi الرقم المدني 287051200123 مواليد
		/// 3/5/1990» — a person at a reception desk opening a file, with the name, the civil id and
		/// the date of birth all in it — was classified Ask, routed to the billing screen, and
		/// answered «82 open bills, 20726.31 KWD outstanding». Asked again, the same. «افتح ملف»
		/// is a declared phrase of the register act; the question vocabulary scored nothing on that
		/// sentence. The catalogue knew, and was not asked.
		///
		/// A match of at least TWO words is required, the same bar the how-to layer uses, so one
		/// stray word cannot conjure an act out of a sentence that was plainly a question.
		/// </remarks>
		Task<bool> NamesAnActAsync(string page, string question, CancellationToken ct = default);

		/// <summary>This screen's answer, and failing that ANY screen's — each under its own gate.</summary>
		/// <remarks>
		/// A QUESTION IS NOT LOCKED TO THE SCREEN SOMEBODY HAPPENS TO BE STANDING ON. «كام روشتة في
		/// الصيدلية؟» has an exact answer and a person at the reception desk is entitled to it; the
		/// first build refused it because the pharmacy's page was only asked on the pharmacy's
		/// screen. That is not a boundary the permission model draws, so it is not one to invent:
		/// every page re-derives its OWN module and action here exactly as if it had been opened,
		/// and a page whose permission this caller lacks simply does not answer.
		///
		/// Own screen first, always — the same words mean the screen's own subject where it has one.
		/// </remarks>
		Task<PageAnswer?> AnswerAnywhereAsync(string page, string question, CancellationToken ct = default);

		/// <summary>Which screen's data answers this question, chosen by meaning on the local engine (ScreenChooser).
		/// Ran = false when there is no engine; Page = null when the engine said no screen answers it.</summary>
		Task<ScreenChoice> ChooseScreenAsync(string? page, string question, CancellationToken ct = default);

		/// <summary>A screen's own title, for naming where an answer came from.</summary>
		AskText? TitleOf(string? page);
	}

	/// <summary>A screen that owns a subject, and the way to it.</summary>
	public sealed record PageBelonging(string Page, AskText Title, AskText Where, string Url, int Weight)
	{
		/// Set when what belongs elsewhere is an INSTRUCTION: the act on that screen it names.
		public string? Act { get; init; }
		public AskText? ActTitle { get; init; }
	}

	/// WHERE A PLAN WAITS BETWEEN BEING SHOWN AND BEING CONFIRMED.
	///
	/// Keyed by the authenticated user as well as the plan id, exactly as IAskConversation is: the
	/// id travels through the browser and is therefore attacker-controlled, and binding it to the
	/// signed-in identity makes a guessed one reach nothing. It expires, because a plan confirmed
	/// twenty minutes after it was made was made against a board that has since moved on.
	public interface IPagePlanStore
	{
		void Keep(PagePlan plan);
		PagePlan? Take(string? planId);
	}
}
