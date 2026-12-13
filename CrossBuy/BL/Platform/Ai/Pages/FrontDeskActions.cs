using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE DESK'S OWN WORK, DONE BY THE ASSISTANT.
	//
	// Three acts, because three are what the desk repeats all day: mark somebody arrived, give a
	// walk-in the next free slot, and write off a no-show. Each one calls the SAME service method
	// the screen's own button calls — MoveAsync, WalkInAsync — so the queue number, the follow-up
	// rule, the idempotency and the audit are the screen's, not a second implementation of them.
	// If the desk's rules change, these change with them because they are the same code.
	//
	// RESOLVING THE PATIENT IS THE WHOLE RISK, AND IT IS WHERE THIS IS DELIBERATELY TIMID.
	// The patient is found with HospitalFrontDeskService.SearchAsync — the desk's own search box,
	// scoring name, file number, civil id, phone and today's queue number. Then:
	//   · nothing found      → the plan says so UNDER the patient field and stops;
	//   · more than one close match → it stops and names them, and does NOT pick the highest score.
	// The second is the important one. A reception desk is exactly where two people share a name,
	// and an assistant that resolves a tie by confidence will one day admit the wrong patient to
	// the wrong clinic. A tie is a question, not a ranking.
	// =================================================================================================

	/// Shared machinery for the desk's acts: the services, the clock, and the patient lookup.
	public abstract class FrontDeskActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected FrontDeskActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => FrontDeskPage.PageKey;

		/// The desk's acts belong on every hospital screen: a nurse who meets the patient on the
		/// ward should not have to walk to the counter to mark them arrived. Same authority, same
		/// plan-and-confirm — only the walk is saved.
		public IReadOnlyCollection<string> AlsoOn => new[] { HospitalPage.PageKey };
		public string Module => EntityRegistry.ScopeHospital;
		/// BOOK, NOT READ. The screen's own buttons for these acts are gated by "book"; an assistant
		/// that moved the queue under the permission to look at it would be a way around the gate.
		public string Action => HospitalActions.Book;

		public abstract string Key { get; }

		/// <summary>The by-hand path. Empty until the act writes one — and 27 of 30 never did.</summary>
		/// <remarks>
		/// VIRTUAL so an act can fill it in. It is a default interface member on IPageAction,
		/// which a derived class cannot override unless the base restates it — so for the whole
		/// hospital this was silently unfillable, and every how-to answer about it came back
		/// "Here is how:" followed by nothing at all.
		/// </remarks>
		public virtual IReadOnlyList<AskText> Steps => System.Array.Empty<AskText>();
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }

		/// <summary>WHAT THESE ACTS ASK TO HAVE READ. Restated here, not inherited: Reads is a
		/// default interface member, so a derived class cannot override one the base never named.</summary>
		public virtual IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		/// <summary>Without a reading — exactly what these acts did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldClinic = AskText.Of("العيادة والطبيب", "Clinic and doctor");
		protected static readonly AskText FieldWhen = AskText.Of("الموعد", "Appointment");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");

		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		/// <summary>THE WORDS THAT ARE LEFT once the act's own words are taken out — the subject.</summary>
		/// <remarks>
		/// Extraction by subtraction, the same way AskRequest.Question describes: strip the words
		/// that selected the act, strip the particles, and what remains is who this is about. It is
		/// never used to build a query; it is handed to the desk's search, which matches it against
		/// patients the caller is already permitted to see.
		///
		/// BY STEM, BUT KEEPING THE ORIGINAL SPELLING. The decision uses the same stems the matcher
		/// just used — so «سجـل» with a tatweel, «المريض» with its article and «وسجلت» with both are
		/// all recognised as the act's own words — while the word that SURVIVES is kept exactly as it
		/// was typed, because what survives is a person's name and a name is searched for literally.
		/// Stripping it as a substring of the raw text was the earlier bug: the matcher succeeded on
		/// the folded form while the subtraction ran on the unfolded one, so the whole sentence was
		/// searched for as a patient.
		/// </remarks>
		protected string Subject(string question)
		{
			// The act's own words, plus everything the book says is never part of a name. Built from
			// the vocabulary rather than from a second list beside it — two lists of the same words
			// drift, and the drift shows up as a patient called «المريض سالم».
			var drop = AskVocabulary.NotANameStems();
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in Split(question))
			{
				var stem = ArabicLexicon.NameSafeStem(ArabicText.Fold(raw));
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		/// <summary>The words of a sentence, keeping each one's ORIGINAL spelling.</summary>
		/// <remarks>
		/// ArabicText.Words would be the obvious call, but it returns the FOLDED words and what
		/// survives this is a person's NAME — which is searched for literally. So the sentence is
		/// cut on the same boundaries the folding uses, by asking the question of each character
		/// rather than by listing separators: a table of invisible separators written as literal
		/// characters is a line nobody can review, which is exactly how this broke once already.
		/// </remarks>
		private static IEnumerable<string> Split(string? question)
		{
			var text = question ?? string.Empty;
			var word = new System.Text.StringBuilder();
			foreach (var ch in text)
			{
				bool isGap = char.IsWhiteSpace(ch) || ch == ' '
					|| ch is >= '​' and <= '‏'    // zero-width family and the bidi marks
					|| ch is >= '‪' and <= '‮'    // embeddings and overrides
					|| ch is >= '⁦' and <= '⁩'    // isolates
					|| ch == '﻿';                      // byte-order mark
				if (isGap)
				{
					if (word.Length > 0) { yield return word.ToString(); word.Clear(); }
				}
				else word.Append(ch);
			}
			if (word.Length > 0) yield return word.ToString();
		}



		/// AN APPOINTMENT'S STATE IN WORDS, NOT ITS CODE. "Arrived" is a stored value, and letting it
		/// through into an Arabic sentence («حالته Arrived») is the same leak as showing a column name
		/// to a receptionist. The screen's own pills already translate it; so does this.
		///
		/// IT IS THE APPOINTMENTS TABLE, NOT A SECOND ONE. This was a copy of
		/// <see cref="AppointmentsPage.StatusText"/> differing only in its no-show wording, so the
		/// two could drift — and they did: the de-gendering sweep had to be applied twice. The one
		/// wording that genuinely differed («مسجَّل أنه لم يحضر») was gendered anyway, which is why
		/// keeping the copy bought nothing.
		protected static AskText StatusText(string? status) =>
			AppointmentsPage.StatusText(status ?? "");

		/// The reader's language, for the one plan line that is prose rather than a stored value.
		protected static bool isAr => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>An age in Arabic, with the noun the NUMBER actually governs.</summary>
		/// <remarks>
		/// «٧ سنة» is wrong, and it is the kind of wrong a reader notices immediately. Arabic inflects
		/// the counted noun by the count: one is سنة, two is سنتان, three to ten take the plural
		/// سنوات, and eleven upwards goes back to the singular. A product whose Arabic is Fusha
		/// cannot concatenate a number and a noun and hope.
		/// </remarks>
		protected static string Years(int n) => n switch
		{
			1 => "سنة واحدة",
			2 => "سنتان",
			>= 3 and <= 10 => $"{n} سنوات",
			_ => $"{n} سنة",
		};

		/// <summary>Is <paramref name="a"/> a better answer about WHO than <paramref name="b"/>?</summary>
		/// <remarks>
		/// Better means: it names somebody when the other named nobody; or it names ONE person
		/// clearly where the other was a tie. A higher top score alone is not enough — the question
		/// a desk is asking is "which one person", so the gap to the runner-up is the measure.
		/// </remarks>
		private static bool Better(IReadOnlyList<HospitalDeskCandidate> a, IReadOnlyList<HospitalDeskCandidate> b)
		{
			if (a.Count == 0) return false;
			if (b.Count == 0) return true;
			static int Gap(IReadOnlyList<HospitalDeskCandidate> x) =>
				x.Count == 1 ? int.MaxValue : x[0].Score - x[1].Score;
			int ga = Gap(a), gb = Gap(b);
			if (ga >= Decisive && gb < Decisive) return true;   // one is decided, the other is a tie
			if (gb >= Decisive) return false;                   // never trade a decided answer away
			return a[0].Score > b[0].Score;
		}

		/// <summary>Of these candidates, the ones whose name carries EVERY word that was typed.</summary>
		/// <remarks>
		/// Only applied from two words up: one word cannot be narrowed by itself, and narrowing it
		/// would throw away the tolerance a counter needs. Falls back to the whole list when
		/// nothing matches every word, so this can remove noise and never an answer.
		/// </remarks>
		private static IReadOnlyList<HospitalDeskCandidate> BothWords(
			string typed, IReadOnlyList<HospitalDeskCandidate> hits)
		{
			var want = ArabicText.Fold(typed).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count < 2) return hits;

			var kept = hits.Where(h =>
			{
				var have = (ArabicText.Fold(h.Name) + " " + ArabicText.Fold(h.NameEn ?? ""))
					.Split(' ', StringSplitOptions.RemoveEmptyEntries)
					.Select(ArabicLexicon.NameSafeStem)
					.ToHashSet(StringComparer.Ordinal);
				return want.All(have.Contains);
			}).ToList();
			return kept.Count > 0 ? kept : hits;
		}

		/// The gap at which a name has picked one person rather than several. The same ten points
		/// the tie test below uses — one number, so the two cannot disagree about what a tie is.
		private const int Decisive = 10;

		/// The same words with a leading particle taken off each — «لسالم» → «سالم», «وأحمد» → «أحمد».
		/// Only from a word long enough to survive it, so a two-letter fragment never reaches a search.
		private static string Unprefixed(string s)
		{
			var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i < parts.Length; i++)
			{
				var w = parts[i];
				if (w.Length > 3 && (w[0] == 'ل' || w[0] == 'و' || w[0] == 'ب' || w[0] == 'ف'))
					parts[i] = w[1..];
			}
			return string.Join(" ", parts);
		}

		protected static string Hhmm(int minute) =>
			(minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);

		/// A patient, or a PROBLEM to put under the patient field — and, when the name was shared, the
		/// people it could be, as things to PRESS.
		/// <param name="question">The sentence this lookup searches — the act may already have taken
		/// its own parts out of it (the walk-in removes the doctor before looking for the patient).</param>
		/// <param name="original">
		/// THE SENTENCE THE PERSON ACTUALLY TYPED, which is what a CHOICE re-asks.
		/// It is a separate parameter because the two genuinely differ: the walk-in strips the
		/// doctor's name out before searching for the patient, so rebuilding the choice from the
		/// search text dropped the doctor and the act then asked for a doctor the person had
		/// already named. Null means the two are the same.
		/// </param>
		protected async Task<(HospitalDeskCandidate? Who, AskText? Problem, IReadOnlyList<PageChoice> Choices, string Typed)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, DateTime todayLocal, CancellationToken ct,
			string? original = null)
		{
			var asked = string.IsNullOrWhiteSpace(original) ? question : original!;
			var none = Array.Empty<PageChoice>();
			var typed = Subject(question);
			if (typed.Length < 2)
				return (null, AskText.Of(
					"لم تذكر المريض. اكتب الاسم أو رقم الملف أو الرقم المدني أو رقم الدور.",
					"You did not name the patient. Give a name, a file number, a civil id or a queue number."), none, typed);

			// ARABIC PREFIXES ATTACH TO THE WORD, so a particle cannot be removed as a word of its
			// own. «زيارة فورية لسالم» leaves "لسالم".
			//
			// BOTH SPELLINGS ARE SEARCHED AND THE BETTER ANSWER WINS — not "try the second one only
			// when the first finds nothing". The desk's name score is tolerant, so "لنورة فهد" DID
			// return people: badly, as a tie between several, while "نورة فهد" names one of them
			// outright. A fallback that waits for zero results never runs in that case and the
			// person is asked to choose between strangers.
			//
			// Trying both is also why the prefix is never simply stripped: «لمياء» searched as
			// «مياء» would be somebody else, and here the as-typed spelling keeps its own result and
			// wins any tie.
			var desk = FrontDeskPage.Desk(Sp);

			// A FILE NUMBER IN THE SENTENCE DECIDES IT, AND IT IS READ BEFORE ANY NAME SCORING.
			//
			// This is what makes pressing a name in the list work. The choice re-asks the SAME
			// sentence with the patient's file number added — so «زيارة فورية لسالم عند د. أحمد»
			// comes back whole, with the doctor still in it, and only the patient pinned. The first
			// version rebuilt the question from the act's keyword and the number alone, which threw
			// away every other thing the person had said: the owner picked his patient and was then
			// told he had not named a doctor, about a doctor he had named before he pressed.
			//
			// Scored search cannot do this job: a number that is a file number here is a civil id
			// or a queue number somewhere else, and «أحمد» scores against it too. So the token that
			// carries a digit is matched against the file number EXACTLY, and only an exact hit (or
			// a lone result) settles it — anything else falls through to the name as before.
			var numbered = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.FirstOrDefault(w => w.Any(char.IsDigit));
			if (numbered != null)
			{
				var exact = await desk.SearchAsync(ctx, numbered, todayLocal, 8, ct);
				// THE FILE NUMBER COMPARED WITHOUT ITS SEPARATORS. «MRN-100033» folds to «mrn 100033»
				// — two words — so comparing it against the digit token «100033» was never once
				// true; every hit here came from the lone-result fallback underneath, which is luck
				// rather than a match. ArabicText.SaysCode takes the separators off both sides.
				var one = exact.FirstOrDefault(h => ArabicText.SaysCode(numbered, h.Mrn)
					|| ArabicText.SaysCode(typed, h.Mrn));
				if (one != null) return (one, null, none, numbered);
				if (exact.Count == 1) return (exact[0], null, none, numbered);
			}

			var hits = await desk.SearchAsync(ctx, typed, todayLocal, 8, ct);
			var bare = Unprefixed(typed);
			if (bare != typed)
			{
				var alt = await desk.SearchAsync(ctx, bare, todayLocal, 8, ct);
				if (Better(alt, hits)) { hits = alt; typed = bare; }
			}
			if (hits.Count == 0)
				return (null, AskText.Of(
					$"لم أجد مريضًا يطابق «{typed}».",
					$"No patient matches “{typed}”."), none, typed);

			// TWO WORDS MEAN BOTH WORDS. The desk's score is tolerant by design — it has to be, for
			// a half-remembered name at a counter — so «أحمد زكريا» came back with every أحمد in
			// the register, each one looking like a person with that name. Shown as a list of
			// people to choose between, a loose match is not merely noisy: it invites somebody to
			// pick the wrong patient from a row of strangers who all look like the right answer.
			// So when every typed word appears in a name, only those names are offered; when none
			// does, the tolerant list is still there rather than a dead end.
			hits = BothWords(typed, hits);

			// AND WHERE THAT STILL LEFT A ROOM FULL OF STRANGERS, THE NAME THE SENTENCE GAVE.
			// The desk's index is deliberately tolerant, so «سجّل وصول سالم في عيادة الأسنان» can
			// come back with every سالم in the register — the speciality went into the search as
			// though it were part of his name. Searching again on what the person actually named
			// resolves it, and only a search that lands on exactly one person is taken.
			// See PageSubject.Narrow: a single hit above is never disturbed.
			if (hits.Count != 1 && PageSubject.Words((reading ?? PageReading.Nothing).Said(PageSubject.PatientKey)) is string named)
			{
				var cleaned = Subject(named);
				if (cleaned.Length >= 2 && !string.Equals(cleaned, typed, StringComparison.Ordinal))
				{
					var narrowed = BothWords(cleaned, await desk.SearchAsync(ctx, cleaned, todayLocal, 8, ct));
					if (narrowed.Count == 1) { hits = narrowed; typed = cleaned; }
				}
			}

			// A SHARED NAME IS A CHOICE, NOT A DEAD END.
			//
			// This used to answer «أكثر من مريض يطابق «سالم» … حدِّد برقم الملف», which asks for the
			// one thing the person at the counter does not have — they have the name they were told.
			// The owner read that reply as the assistant not understanding him, and he was right to:
			// an answer that can only be acted on by knowing something you do not know is a refusal
			// wearing a suggestion's clothes. So every candidate comes back as something to PRESS,
			// and pressing it re-asks the same act with the FILE NUMBER, which resolves to one row.
			//
			// It also fixes a second fault he hit. The three names shown were the first three by
			// score, and the man he meant — whose FIRST name was the word he typed — was not among
			// them. The list is no longer truncated to three, and the ones whose name STARTS with
			// what was typed are lifted to the front, because that is what a person means by a name.
			var top = hits[0];
			var rival = hits.Skip(1).FirstOrDefault();
			if (rival != null && top.Score - rival.Score < Decisive)
			{
				var folded = ArabicText.Fold(typed);
				var ordered = hits
					.OrderByDescending(h => ArabicText.Fold(h.Name).StartsWith(folded, StringComparison.Ordinal))
					.ThenByDescending(h => h.Score)
					.ToList();
				// A ROW OF PEOPLE, WITH THEIR FACES. A list of similar names with no photographs is the
				// exact moment the wrong patient is picked; the desk's own search box shows the face for
				// the same reason. No photo on file draws their initials, never a stranger's icon.
				var choices = ordered.Select(h => new PageChoice(
					Label: h.Name,
					// The age carries its unit. A bare trailing number on a row of names reads as a
					// score or an id, which is the one thing it must not be mistaken for here.
					Detail: h.Mrn + (h.Age is int a ? (isAr ? $" · {Years(a)}" : $" · age {a}") : ""),
					Photo: h.Photo ?? string.Empty,
					// THE WHOLE SENTENCE, PLUS THE FILE NUMBER. Not the act's keyword and the number:
					// that version dropped the doctor, the clinic and anything else the person had
					// already said, and the act then blocked asking for what they had just typed.
					Question: asked.Trim() + " " + h.Mrn,
					Initials: HospitalUi.Initials(h.Name))).ToList();

				return (null, AskText.Of(
					$"أكثر من مريض اسمه «{typed}». اختر مَن تقصد:",
					$"More than one patient is called “{typed}”. Choose which one:"), choices, typed);
			}
			return (top, null, none, typed);
		}

		protected static PagePlan Blocked(AskText label, AskText problem, AskText? summary = null, params PagePlanField[] before)
			=> Blocked(label, problem, Array.Empty<PageChoice>(), summary, before);

		protected static PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice> choices,
			AskText? summary = null, params PagePlanField[] before)
			=> new()
			{
				Page = FrontDeskPage.PageKey,
				Summary = summary,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices,
			};
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "سجّل وصول ..." — the arrival, which is what the desk does most.
	// -------------------------------------------------------------------------------------------------
	public sealed class FrontDeskArriveAction : FrontDeskActionBase
	{
		public FrontDeskArriveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "frontdesk.arrive";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «مكتب الاستقبال».",
				"From the menu: Hospital → Patients & front desk → “Front desk”."),
			AskText.Of("يجب أن يكون للمريض موعد اليوم. فإن لم يكن له موعد فهذا ليس تسجيل وصول، بل زيارة فورية.",
				"The patient must already have an appointment today. With no appointment this is not a check-in — it is a walk-in."),
			AskText.Of("ابحث عنه في طابور اليوم بالاسم أو برقم الملف واضغط «وصل».",
				"Find them in today's list by name or medical record number and press “Arrived”."),
			AskText.Of("يدخل في طابور الطبيب فورًا، ويبدأ وقت انتظاره من هذه اللحظة.",
				"They join the doctor's queue immediately, and their waiting time starts from that moment."),
		};
		public override AskText Title => AskText.Of("تسجيل وصول مريض", "Check a patient in");
		public override AskText Example => AskText.Of("سجّل وصول نورة السالم", "Check in Noura Al-Salem");
		// FROM THE BOOK, NOT FROM A LIST HERE. Every phrasing of "the patient is here" lives in
		// AskVocabulary, and the stemmer covers each one's inflections, so this never grows again.
		public override IReadOnlyCollection<string> Keywords => AskVocabulary.Of(AskVocabulary.Arrival);

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var (who, problem, choices, _) = await FindAsync(ctx, question, reading, today, ct);
			if (problem != null) return Blocked(FieldPatient, problem, choices);

			var patient = new PagePlanField("patient", FieldPatient, who!.Name,
				Photo: who.Photo ?? string.Empty,
				Detail: who.Mrn + (who.Age is int pa ? (isAr ? $" · {Years(pa)}" : $" · age {pa}") : ""),
				Initials: HospitalUi.Initials(who.Name));

			if (who.TodayAppointmentId is not int appt)
				return Blocked(FieldWhen, AskText.Of(
					$"{who.Name} ليس له موعد اليوم، فلا وصول يُسجَّل. تُحجز له زيارة فورية بدل ذلك.",
					$"{who.NameEn ?? who.Name} has no appointment today, so there is no arrival to record."
					+ " Book a walk-in instead."), null, patient);

			if (who.TodayStatus is HospitalAppointmentStatus.Arrived or HospitalAppointmentStatus.InRoom
				or HospitalAppointmentStatus.Done)
				return Blocked(FieldWhen, AskText.Of(
					$"وصول {who.Name} مسجَّل بالفعل" + (who.QueueNumber is int q ? $" ودوره رقم {q}." : "."),
					$"{who.NameEn ?? who.Name} is already checked in"
					+ (who.QueueNumber is int q2 ? $", queue number {q2}." : ".")), null, patient);

			if (who.TodayStatus == HospitalAppointmentStatus.Cancelled)
				return Blocked(FieldWhen, AskText.Of(
					$"موعد {who.Name} اليوم ملغى.",
					$"{who.NameEn ?? who.Name}'s appointment today is cancelled."), null, patient);

			// The board row for the appointment, so the plan can name the clinic and the time the
			// person is about to confirm rather than just an id.
			var desk = FrontDeskPage.Desk(Sp);
			var row = (await desk.BoardAsync(ctx, today, minute, now, ct)).FirstOrDefault(r => r.A.Id == appt);

			var fields = new List<PagePlanField>
			{
				patient,
				new("clinic", FieldClinic, row?.Doctor ?? "—", null,
					Photo: row?.DoctorPhoto ?? string.Empty, Detail: row?.Department,
					Initials: HospitalUi.Initials(row?.Doctor)),
				new("when", FieldWhen, row == null ? "—" : Hhmm(row.A.StartMinute) + (row.Late ? " (متأخر)" : "")),
				new("act", FieldAct, isAr ? "تغيير حالة الموعد إلى: وصل، مع إعطاء رقم دور" : "The appointment becomes Arrived, and a queue number is issued"),
			};

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل وصول {who.Name} ({who.Mrn})"
						+ (row == null ? "" : $" إلى {row.Department ?? row.Doctor} موعد {Hhmm(row.A.StartMinute)}")
						+ "، ويأخذ رقم دوره.",
					$"{who.NameEn ?? who.Name} ({who.Mrn}) will be checked in"
						+ (row == null ? "" : $" to {row.Department ?? row.Doctor}, {Hhmm(row.A.StartMinute)}")
						+ ", and will be given a queue number."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["appointmentId"] = appt.ToString(CultureInfo.InvariantCulture),
					["patientName"] = who.Name,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("appointmentId"), out var appt))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var r = await FrontDeskPage.Desk(Sp).MoveAsync(ctx, appt, HospitalAppointmentStatus.Arrived,
				ctx.EmployeeId, DateTime.UtcNow, ct);
			var name = plan.Parameters.GetValueOrDefault("patientName") ?? "";
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّل وصول {name}.", $"{name} is checked in."), null, r.Id, "/Hospital/FrontDesk")
				: new PageDone(false, AskText.Of(
					$"لم يُسجَّل الوصول: {r.Error}", $"Not checked in: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "زيارة فورية عند د. ..." — the walk-in.
	// -------------------------------------------------------------------------------------------------
	public sealed class FrontDeskWalkInAction : FrontDeskActionBase
	{
		public FrontDeskWalkInAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "frontdesk.walkin";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «مكتب الاستقبال».",
				"From the menu: Hospital → Patients & front desk → “Front desk”."),
			AskText.Of("يجب أن يكون للمريض ملف بالفعل. فإن كانت هذه أول مرة يأتي فيها، فافتح له ملفًا أولاً من «تسجيل مريض».",
				"The patient must already have a file. If this is their first visit, open one first from “Register patient”."),
			AskText.Of("اختار الطبيب بالاسم — الزيارة الفورية بتتحجز على طبيب بعينه لأنها بتاخد وقت من جدوله.",
				"Name the doctor — a walk-in is booked against one doctor because it takes a slot out of that doctor's day."),
			AskText.Of("يعطيك النظام أقرب وقت شاغر لديه. فإن لم يوجد وقت، فلن يخترع واحدًا.",
				"The system offers the earliest genuinely free slot that doctor has. If there is none, it will not invent one."),
		};
		public override AskText Title => AskText.Of("حجز زيارة فورية", "Book a walk-in");
		public override AskText Example => AskText.Of(
			"زيارة فورية لنورة السالم عند د. أحمد زكريا", "Walk-in for Noura Al-Salem with Dr Ahmed Zakarya");
		public override IReadOnlyCollection<string> Keywords => AskVocabulary.Of(AskVocabulary.WalkIn);

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var now = DateTime.UtcNow;
			var (today, _, local) = FrontDeskPage.Clock(now);

			// THE DOCTOR IS MATCHED THE OTHER WAY ROUND: does a doctor's stored name appear in what
			// was typed? Subtraction cannot separate a doctor's name from a patient's, and a list of
			// words to strip would never be complete.
			var doctors = await Sp.GetRequiredService<HospitalOutpatientService>().PractitionersAsync(ctx, ct);
			var folded = ArabicText.Fold(question);
			var doctor = doctors
				.Where(d => Mentioned(folded, d.Row.Name) || Mentioned(folded, d.Row.NameEn))
				.OrderByDescending(d => (d.Row.Name ?? "").Length)
				.FirstOrDefault();

			// The patient is whatever is left after the doctor's name is taken out too.
			var withoutDoctor = doctor == null ? question : Strip(question, doctor.Row.Name, doctor.Row.NameEn);
			var (who, problem, choices, _) = await FindAsync(ctx, withoutDoctor, reading, today, ct, question);
			if (problem != null) return Blocked(FieldPatient, problem, choices);

			var patient = new PagePlanField("patient", FieldPatient, who!.Name,
				Photo: who.Photo ?? string.Empty,
				Detail: who.Mrn + (who.Age is int pa ? (isAr ? $" · {Years(pa)}" : $" · age {pa}") : ""),
				Initials: HospitalUi.Initials(who.Name));

			if (doctor == null)
				return Blocked(FieldClinic, AskText.Of(
					"لم تذكر الطبيب. الزيارة الفورية تُحجز على طبيب بعينه لأنها تأخذ وقتًا من جدوله.",
					"You did not name the doctor. A walk-in is booked against one doctor because it takes"
					+ " a slot out of that doctor's day."), null, patient);

			var slots = await FrontDeskPage.Desk(Sp).WalkInSlotsAsync(ctx, local, now, ct);
			var mine = slots.FirstOrDefault(s => s.Doctor.Row.ID == doctor.Row.ID);
			int nowMinute = local.Hour * 60 + local.Minute;
			var slot = mine == null ? null : HospitalFrontDeskRules.WalkInSlot(mine.Free, nowMinute);

			var doctorField = new PagePlanField("doctor", FieldClinic, doctor.Row.Name,
				Photo: doctor.PhotoPath ?? string.Empty,
				Detail: doctor.Department?.Name,
				Initials: HospitalUi.Initials(doctor.Row.Name));

			if (slot == null)
				return Blocked(FieldWhen, AskText.Of(
					$"لم يبقَ لدى {doctor.Row.Name} وقت شاغر اليوم.",
					$"{doctor.Row.NameEn ?? doctor.Row.Name} has no free slot left today."), null, patient, doctorField);

			var fields = new List<PagePlanField>
			{
				patient,
				doctorField,
				new("when", FieldWhen, Hhmm(slot.Value) + (mine!.Waiting > 0 ? $" — أمامه {mine.Waiting} في الانتظار" : "")),
				new("act", FieldAct, isAr ? "موعد جديد اليوم في هذا الوقت، ثم تسجيل وصول فورًا" : "A new appointment today at that time, then an immediate check-in"),
			};

			return new PagePlan
			{
				Page = Page,
				// NO PRONOUN FOR THE PATIENT. "وصولها" is feminine and the patient may be anyone, so
				// the sentence is built without a gendered pronoun rather than guessing at one from a
				// name. The same reason the prefix «لـ» is avoided: it renders with a tatweel against
				// an Arabic name and reads as a typo.
				Summary = AskText.Of(
					$"ستُحجز زيارة فورية: {who.Name} ({who.Mrn}) عند {doctor.Row.Name} الساعة {Hhmm(slot.Value)}،"
						+ " ويُسجَّل الوصول في الوقت نفسه.",
					$"A walk-in will be booked for {who.NameEn ?? who.Name} ({who.Mrn}) with"
						+ $" {doctor.Row.NameEn ?? doctor.Row.Name} at {Hhmm(slot.Value)}, and checked in at the same time."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["patientId"] = who.PatientId.ToString(CultureInfo.InvariantCulture),
					["practitionerId"] = doctor.Row.ID.ToString(CultureInfo.InvariantCulture),
					["startMinute"] = slot.Value.ToString(CultureInfo.InvariantCulture),
					["patientName"] = who.Name,
				},
			};
		}

		private static bool Mentioned(string foldedQuestion, string? name)
		{
			if (string.IsNullOrWhiteSpace(name)) return false;
			// Every word of the stored name, so "أحمد زكريا" is found in "عند د. أحمد زكريا" but a
			// bare "أحمد" does not pull in a different Ahmed.
			var parts = ArabicText.Fold(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length == 0) return false;
			int matched = parts.Count(p => p.Length > 2 && foldedQuestion.Contains(p, StringComparison.Ordinal));
			return matched >= Math.Min(2, parts.Length);
		}

		private static string Strip(string question, params string?[] names)
		{
			var text = question;
			foreach (var n in names.Where(n => !string.IsNullOrWhiteSpace(n)))
				foreach (var part in n!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length > 2))
					text = System.Text.RegularExpressions.Regex.Replace(text,
						System.Text.RegularExpressions.Regex.Escape(part), " ");
			return text;
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("patientId"), out var pid)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("practitionerId"), out var did))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			int? start = int.TryParse(plan.Parameters.GetValueOrDefault("startMinute"), out var sm) ? sm : null;

			var now = DateTime.UtcNow;
			var (_, _, local) = FrontDeskPage.Clock(now);
			// visitType stays null: the service decides new-or-follow-up from the patient's own last
			// thirty days (H271). An assistant guessing it would overrule a rule written for this.
			var r = await FrontDeskPage.Desk(Sp).WalkInAsync(ctx, pid, did, null, ctx.EmployeeId, now, local, ct, start);
			var name = plan.Parameters.GetValueOrDefault("patientName") ?? "";
			return r.Ok
				? new PageDone(true, AskText.Of($"حُجزت زيارة فورية: {name} — وسُجِّل الوصول.",
					$"A walk-in is booked for {name} and checked in."), null, r.Id, "/Hospital/FrontDesk")
				: new PageDone(false, AskText.Of($"لم تُحجز الزيارة: {r.Error}", $"Not booked: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 3. "لم يحضر ..." — the no-show.
	// -------------------------------------------------------------------------------------------------
	public sealed class FrontDeskNoShowAction : FrontDeskActionBase
	{
		public FrontDeskNoShowAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "frontdesk.noshow";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «مكتب الاستقبال».",
				"From the menu: Hospital → Patients & front desk → “Front desk”."),
			AskText.Of("هذا للمريض الذي له موعد اليوم ولم يحضر. وليس للمريض الذي أُجّل موعده — فالتأجيل يتم من شاشة المواعيد.",
				"This is for a patient who had an appointment today and did not come. It is not for one who was postponed — that is done on the Appointments screen."),
			AskText.Of("ابحث عنه في طابور اليوم واضغط «لم يحضر».",
				"Find them in today's list and press “No-show”."),
			AskText.Of("يُسحب وقته من جدول الطبيب فيصير متاحًا لغيره، وتبقى الواقعة في تاريخ المريض.",
				"Their slot is released back to the doctor's day for somebody else, and the no-show stays in the patient's history."),
		};
		public override AskText Title => AskText.Of("تسجيل عدم حضور", "Record a no-show");
		public override AskText Example => AskText.Of("لم يحضر خالد المطيري", "Khaled Al-Mutairi did not attend");
		public override IReadOnlyCollection<string> Keywords => AskVocabulary.Of(AskVocabulary.NoShow);

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var (who, problem, choices, _) = await FindAsync(ctx, question, reading, today, ct);
			if (problem != null) return Blocked(FieldPatient, problem, choices);

			var patient = new PagePlanField("patient", FieldPatient, who!.Name,
				Photo: who.Photo ?? string.Empty,
				Detail: who.Mrn + (who.Age is int pa ? (isAr ? $" · {Years(pa)}" : $" · age {pa}") : ""),
				Initials: HospitalUi.Initials(who.Name));

			if (who.TodayAppointmentId is not int appt)
				return Blocked(FieldWhen, AskText.Of(
					$"لا موعد لـ{who.Name} اليوم.", $"{who.NameEn ?? who.Name} has no appointment today."), null, patient);

			if (who.TodayStatus != HospitalAppointmentStatus.Booked)
			{
				var st = StatusText(who.TodayStatus);
				return Blocked(FieldWhen, AskText.Of(
					$"موعد {who.Name} اليوم حالته: {st.Ar}، وعدم الحضور لا يُسجَّل إلا على موعد لم يُسجَّل وصوله.",
					$"{who.NameEn ?? who.Name} is {st.En} today;"
					+ " a no-show is only recorded against an appointment nobody arrived for."), null, patient);
			}

			var row = (await FrontDeskPage.Desk(Sp).BoardAsync(ctx, today, minute, now, ct)).FirstOrDefault(r => r.A.Id == appt);

			// A NO-SHOW BEFORE THE APPOINTMENT TIME IS ALMOST ALWAYS A MISTAKE. It is not refused —
			// the desk may know the patient telephoned — but it is said, under the field, because an
			// assistant that writes it silently writes it on the wrong person's row sooner or later.
			AskText? early = row != null && !row.Late && row.A.StartMinute > minute
				? AskText.Of(
					$"موعده الساعة {Hhmm(row.A.StartMinute)} ولم يحِن بعد. تأكَّد قبل الحفظ.",
					$"Their appointment is at {Hhmm(row.A.StartMinute)} and has not come round yet. Be sure before saving.")
				: null;

			var fields = new List<PagePlanField>
			{
				patient,
				new("clinic", FieldClinic, row?.Doctor ?? "—", null,
					Photo: row?.DoctorPhoto ?? string.Empty, Detail: row?.Department,
					Initials: HospitalUi.Initials(row?.Doctor)),
				new("when", FieldWhen, row == null ? "—" : Hhmm(row.A.StartMinute), early),
				new("act", FieldAct, isAr ? "تغيير حالة الموعد إلى: لم يحضر، وإخلاء الوقت" : "The appointment becomes a no-show, and the slot is released"),
			};

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل عدم حضور {who.Name} ({who.Mrn})"
						+ (row == null ? "" : $" لموعد {Hhmm(row.A.StartMinute)} عند {row.Doctor}") + "، ويُخلى وقته.",
					$"{who.NameEn ?? who.Name} ({who.Mrn}) will be recorded as a no-show"
						+ (row == null ? "" : $" for {Hhmm(row.A.StartMinute)} with {row.DoctorEn ?? row.Doctor}")
						+ ", and the slot released."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["appointmentId"] = appt.ToString(CultureInfo.InvariantCulture),
					["patientName"] = who.Name,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("appointmentId"), out var appt))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var r = await FrontDeskPage.Desk(Sp).MoveAsync(ctx, appt, HospitalAppointmentStatus.NoShow,
				ctx.EmployeeId, DateTime.UtcNow, ct);
			var name = plan.Parameters.GetValueOrDefault("patientName") ?? "";
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّل عدم حضور {name}.", $"{name} is recorded as a no-show."), null, r.Id, "/Hospital/FrontDesk")
				: new PageDone(false, AskText.Of($"لم يُسجَّل: {r.Error}", $"Not recorded: {r.Error}"), r.Error);
		}
	}
}
