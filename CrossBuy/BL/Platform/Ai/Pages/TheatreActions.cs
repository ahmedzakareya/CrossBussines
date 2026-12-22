using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// MOVING AN OPERATION — and the one thing in this hospital it would be worst to let a sentence do.
	//
	// TICKING THE SURGICAL SAFETY CHECKLIST IS NOT HERE. HospitalTheatreService.CheckAsync marks an
	// item of the WHO checklist: the patient's identity was confirmed, the consent is signed, the
	// swabs were counted. Each tick is a person standing in the theatre stating that they have
	// physically checked something, and the checklist exists precisely because people who were sure
	// have been wrong. A tick that can be produced by typing is not a check; it is the paperwork of
	// a check, with the check removed. The theatre ticks it in the theatre, on the case card.
	//
	// BOOKING IS NOT HERE EITHER. A booking is a theatre, a surgeon, an anaesthetist, a date, a
	// start and a duration, and the service's own refusals ("the surgeon is in another operation at
	// that time") exist because getting any of them wrong costs a room and a team a whole slot.
	//
	// WHAT IS HERE is the movement a list actually needs said out loud:
	//   · START — and this is the act that EARNS the assistant its place, because its refusal names
	//     the missing checklist items instead of saying "complete the checklist".
	//   · FINISH — which also bills the operation, and the plan says so.
	//   · CANCEL — which takes a reason, because an empty cancellation tells the next person nothing.
	// =================================================================================================

	public abstract class TheatreActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected TheatreActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => TheatrePage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public abstract string Action { get; }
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

		protected static readonly AskText FieldCase = AskText.Of("العملية", "Operation");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldChecks = AskText.Of("قائمة التحقق", "Safety checklist");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");
		protected static readonly AskText NotInstalled = AskText.Of(
			"وحدة العمليات غير مثبَّتة على قاعدة البيانات هذه.",
			"The theatres module is not installed on this database.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.TheatreList, AskVocabulary.TheatreChecklist);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", ArabicText.Words(string.Join(" ", kept)).Where(w => !w.All(char.IsDigit))).Trim();
		}

		private static bool NameMatches(string typed, HospitalTheatreCase c)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			// The PROCEDURE counts as a name: «ابدأ عملية المرارة» names the operation, which is how
			// a theatre refers to a case when the patient's name is not the thing in hand.
			var have = string.Join(" ", new[]
			{
				ArabicText.Fold(c.PatientName), ArabicText.Fold(c.PatientNameEn ?? ""),
				ArabicText.Fold(c.Case.Name), ArabicText.Fold(c.Case.NameEn ?? ""),
			}).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>The case this act is about — or a problem, or the rows it could be.</summary>
		protected async Task<(HospitalTheatreCase? Row, HospitalTheatreDay? Day, AskText? Problem, IReadOnlyList<PageChoice> Choices)>
			FindAsync(BusinessContext ctx, string question, PageReading reading, Func<HospitalTheatreCase, bool> eligible,
				AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var now = DateTime.UtcNow;
			var (today, _, _) = FrontDeskPage.Clock(now);
			var (when, _) = AppointmentsPage.DayIn(question, today);
			var (day, ready) = await TheatrePage.Svc(Sp).DayAsync(ctx, when, ct);
			if (!ready || day == null) return (null, null, NotInstalled, none);

			var open = day.Cases.Where(eligible).ToList();

			var byCode = day.Cases.FirstOrDefault(c => ArabicText.SaysCode(question, c.Case.CaseNo)
				|| ArabicText.SaysCode(question, c.Mrn));
			if (byCode != null)
				return eligible(byCode)
					? (byCode, day, null, none)
					: (null, day, AskText.Of(
						$"العملية {byCode.Case.CaseNo} ({byCode.PatientName}) حالتها: {TheatrePage.StatusText(byCode.Case.Status).Ar}.",
						$"Case {byCode.Case.CaseNo} ({TheatrePage.PatientName(byCode, false)}) is {TheatrePage.StatusText(byCode.Case.Status).En}."), none);

			var typed = Subject(question);
			if (typed.Length < 2)
				return open.Count == 0
					? (null, day, emptyHint, none)
					: (null, day, AskText.Of("أي عملية تقصد؟", "Which operation?"), Offer(open, day, question));

			var byName = open.Where(c => NameMatches(typed, c)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => Subject(s), s => open.Where(c => NameMatches(s, c)).ToList());
			if (byName.Count == 1) return (byName[0], day, null, none);
			if (byName.Count > 1)
				return (null, day, AskText.Of(
					$"أكثر من عملية تطابق «{typed}». اختر العملية:",
					$"More than one operation matches “{typed}”. Choose which:"), Offer(byName, day, question));

			var elsewhere = day.Cases.Where(c => NameMatches(typed, c)).ToList();
			if (elsewhere.Count > 0)
				return (null, day, AskText.Of(
					$"لا توجد عملية لـ«{typed}» في الحالة المطلوبة. أقرب ما وجدت: {elsewhere[0].Case.CaseNo} — {TheatrePage.StatusText(elsewhere[0].Case.Status).Ar}.",
					$"No operation for “{typed}” is in the right state. The nearest: {elsewhere[0].Case.CaseNo} — {TheatrePage.StatusText(elsewhere[0].Case.Status).En}."), none);

			return (null, day, AskText.Of($"لم أجد عملية تطابق «{typed}».", $"No operation matches “{typed}”."), none);
		}

		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalTheatreCase> rows, HospitalTheatreDay day, string asked) =>
			rows.OrderBy(c => c.Case.StartMinute).Take(12).Select(c => new PageChoice(
				Label: TheatrePage.PatientName(c, IsAr),
				Detail: TheatrePage.Hhmm(c.Case.StartMinute) + " · " + TheatrePage.CaseName(c, IsAr)
					+ " · " + (day.Rooms.FirstOrDefault(r => r.Id == c.Case.RoomId)?.Number ?? ""),
				Photo: c.PatientPhoto ?? string.Empty,
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + c.Case.CaseNo,
				Initials: HospitalUi.Initials(c.PatientName))).ToList();

		protected PagePlanField PatientField(HospitalTheatreCase c) => new(
			"patient", FieldPatient, TheatrePage.PatientName(c, IsAr),
			Photo: c.PatientPhoto ?? string.Empty,
			Detail: c.Mrn,
			Initials: HospitalUi.Initials(c.PatientName));

		protected PagePlanField CaseField(HospitalTheatreCase c, HospitalTheatreDay day) => new(
			"case", FieldCase,
			c.Case.CaseNo + " · " + TheatrePage.CaseName(c, IsAr),
			Detail: string.Join(" · ", new[]
			{
				TheatrePage.Hhmm(c.Case.StartMinute),
				day.Rooms.FirstOrDefault(r => r.Id == c.Case.RoomId)?.Number,
				c.Surgeon?.Name,
				IsAr ? TheatrePage.StatusText(c.Case.Status).Ar : TheatrePage.StatusText(c.Case.Status).En,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		/// <summary>The checklist, said by NAME — complete, or exactly what is missing.</summary>
		/// <remarks>
		/// This is the field the whole act is worth having for. The service's refusal is "Complete
		/// the checklist before induction", which is true and sends somebody to go and read six
		/// lines on a screen. Naming the two that are missing is the difference between a message
		/// and an instruction.
		/// </remarks>
		protected PagePlanField ChecklistField(List<string> missing) => missing.Count == 0
			? new PagePlanField("checks", FieldChecks, IsAr ? "مكتملة" : "complete")
			: new PagePlanField("checks", FieldChecks,
				IsAr ? "ناقصة" : "incomplete",
				AskText.Of(
					"لا تبدأ قبل اكتمالها. ناقص: " + string.Join("، ", missing) + ". تُعلَّم في الغرفة على بطاقة العملية.",
					"It cannot start until this is complete. Missing: " + string.Join(", ", missing)
						+ ". It is ticked in the theatre on the case card."));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("caseId"), out var id) ? id : null;

		protected async Task<PageDone> MoveAsync(string to, PagePlan plan, CancellationToken ct)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("no") ?? "";
			var (_, _, local) = FrontDeskPage.Clock(DateTime.UtcNow);
			var input = new HospitalSurgeryMoveInput { To = to, Reason = plan.Parameters.GetValueOrDefault("reason") };
			var r = await TheatrePage.Svc(Sp).MoveAsync(ctx, id, input, ctx.EmployeeId, local, ct);
			return r.Ok
				? new PageDone(true, Done(to, no), null, r.Id, "/Hospital/Theatre")
				: new PageDone(false, AskText.Of($"لم تتغيّر حالة العملية: {r.Error}", $"Not moved: {r.Error}"), r.Error);
		}

		private static AskText Done(string to, string no) => to switch
		{
			HospitalSurgeryStatus.InProgress => AskText.Of($"بدأت العملية {no}.", $"Operation {no} has started."),
			HospitalSurgeryStatus.Done => AskText.Of($"انتهت العملية {no}.", $"Operation {no} is finished."),
			_ => AskText.Of($"أُلغيت العملية {no}.", $"Operation {no} is cancelled."),
		};
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "ابدأ عملية ..." — induction, and the refusal that names what is missing.
	// -------------------------------------------------------------------------------------------------
	public sealed class TheatreStartAction : TheatreActionBase
	{
		public TheatreStartAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "theatre.start";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «جدول العمليات».",
				"From the menu: Hospital → Inpatient → “Theatre schedule”."),
			AskText.Of("افتح العملية من جدول اليوم.",
				"Open the operation from today's schedule."),
			AskText.Of("اضغط «بدء». يُسجَّل وقت البدء ويُبنى عليه حساب وقت الغرفة والفريق.",
				"Press “Start”. The start time is recorded and the theatre's and team's time are calculated from it."),
		};
		/// The service gates a start on `consult` — the clinical permission, not the booking one.
		public override string Action => HospitalActions.Consult;
		public override AskText Title => AskText.Of("بدء عملية", "Start an operation");
		public override AskText Example => AskText.Of("ابدأ عملية سالم", "Start Salem's operation");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"ابدا العملية", "ابدا عملية", "بدء العملية", "دخل الغرفة", "ادخل العملية", "تخدير", "ابدا",
			"start", "start the operation", "induce", "knife to skin", "begin",
		};

		private static bool Eligible(HospitalTheatreCase c) => c.Case.Status == HospitalSurgeryStatus.Planned;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, day, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد عملية مجدولة لم تبدأ.", "No planned operation is waiting to start."), ct);
			if (problem != null) return Blocked(FieldCase, problem, choices);

			var missing = TheatrePage.MissingBeforeStart(row!, IsAr, day!.FullChecklist);
			var fields = new List<PagePlanField>
			{
				PatientField(row!), CaseField(row!, day!),
				ChecklistField(missing),
			};
			if (missing.Count == 0)
				fields.Add(new PagePlanField("act", FieldAct, IsAr
					? "تصبح حالة العملية: جارية، ويُسجَّل وقت البدء واسمك، وتُحجز الغرفة لها."
						+ " المخدِّر والموافقة والأدوات المعقَّمة تُفحص مرة أخرى قبل الحفظ."
					: "The operation becomes In progress, the start time and your name are recorded and the theatre is held."
						+ " The anaesthetic assessment, the consent and the sterile set are checked again before it saves."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستبدأ عملية {row!.PatientName} ({TheatrePage.CaseName(row, true)}) في {day!.Rooms.FirstOrDefault(r => r.Id == row.Case.RoomId)?.Number}.",
					$"{TheatrePage.PatientName(row!, false)}'s operation ({TheatrePage.CaseName(row, false)}) will start in {day!.Rooms.FirstOrDefault(r => r.Id == row.Case.RoomId)?.Number}."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["caseId"] = row.Case.ID.ToString(CultureInfo.InvariantCulture),
					["no"] = row.Case.CaseNo,
				},
			};
		}

		public override Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> MoveAsync(HospitalSurgeryStatus.InProgress, plan, ct);
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "خلصت عملية ..." — the patient leaves, and the operation is charged.
	// -------------------------------------------------------------------------------------------------
	public sealed class TheatreFinishAction : TheatreActionBase
	{
		public TheatreFinishAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "theatre.finish";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «جدول العمليات».",
				"From the menu: Hospital → Inpatient → “Theatre schedule”."),
			AskText.Of("افتح العملية الجارية.",
				"Open the operation that is under way."),
			AskText.Of("اضغط «إنهاء». تصير الغرفة متاحة لمن بعدها ويذهب المريض إلى الإفاقة.",
				"Press “Finish”. The theatre becomes available for the next case and the patient moves to recovery."),
		};
		public override string Action => HospitalActions.Consult;
		public override AskText Title => AskText.Of("إنهاء عملية", "Finish an operation");
		public override AskText Example => AskText.Of("خلصت عملية سالم", "Salem's operation is finished");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"خلصت العملية", "انتهت العملية", "انهي العملية", "طلع من الغرفة", "خرج من العمليات", "خلصت",
			"finish", "finished", "operation done", "out of theatre", "close the case",
		};

		private static bool Eligible(HospitalTheatreCase c) => c.Case.Status == HospitalSurgeryStatus.InProgress;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, day, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد عملية جارية.", "No operation is in progress."), ct);
			if (problem != null) return Blocked(FieldCase, problem, choices);

			// THE CLOSING HALF OF THE CHECKLIST — the count and the specimens. These are the two
			// that stop something being left inside a patient, and they are checked here by name
			// for the same reason the induction four are.
			var missing = TheatrePage.MissingBeforeClose(row!, IsAr, day!.FullChecklist);
			var fields = new List<PagePlanField>
			{
				PatientField(row!), CaseField(row!, day!),
				missing.Count == 0
					? new PagePlanField("checks", FieldChecks, IsAr ? "مكتملة" : "complete")
					: new PagePlanField("checks", FieldChecks, IsAr ? "ناقصة" : "incomplete",
						AskText.Of(
							"لا تُغلق قبل اكتمالها. ناقص: " + string.Join("، ", missing) + ".",
							"It cannot close until this is complete. Missing: " + string.Join(", ", missing) + ".")),
			};
			if (missing.Count == 0)
				// SAYING THAT IT BILLS. Finishing an operation adds its charge to the patient's
				// bill, and a confirmation that mentions only the clinical half is a half-truth
				// about an act that reaches the ledger.
				fields.Add(new PagePlanField("act", FieldAct, IsAr
					? "تصبح حالة العملية: انتهت، ويُسجَّل وقت الخروج، وتُضاف قيمة العملية إلى فاتورة المريض"
						+ " (فاتورة الإقامة إن كان منوَّمًا)."
					: "The operation becomes Finished, the end time is recorded, and its charge is added to the patient's bill"
						+ " (the stay's bill if they are admitted)."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستنتهي عملية {row!.PatientName} ({TheatrePage.CaseName(row, true)}) وتُحمَّل على فاتورته.",
					$"{TheatrePage.PatientName(row!, false)}'s operation ({TheatrePage.CaseName(row, false)}) will be finished and billed."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["caseId"] = row.Case.ID.ToString(CultureInfo.InvariantCulture),
					["no"] = row.Case.CaseNo,
				},
			};
		}

		public override Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> MoveAsync(HospitalSurgeryStatus.Done, plan, ct);
	}

	// -------------------------------------------------------------------------------------------------
	// 3. "الغِ عملية ... — المريض مريض" — a slot given back, with a reason attached to it.
	// -------------------------------------------------------------------------------------------------
	public sealed class TheatreCancelAction : TheatreActionBase
	{
		public TheatreCancelAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "theatre.cancel";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «جدول العمليات».",
				"From the menu: Hospital → Inpatient → “Theatre schedule”."),
			AskText.Of("افتح العملية من الجدول واضغط «إلغاء».",
				"Open the operation from the schedule and press “Cancel”."),
			AskText.Of("اكتب السبب. يُفرِغ الإلغاء وقت الغرفة والفريق، فيُقرأ السبب بعد ذلك في مراجعة الاستغلال.",
				"Give the reason. A cancellation frees theatre and team time, so the reason is read later in utilisation review."),
			AskText.Of("هذا للعملية التي لم تبدأ. أما العملية التي بدأت فتُقفَل بالإنهاء مع ملاحظاتها، لا بالإلغاء.",
				"This is for an operation that has not started. One that has begun is closed by finishing it with its notes, not by cancelling."),
		};
		/// Cancelling is gated on `book`, not `consult` — the service says so, because giving a
		/// theatre slot back is a scheduling decision rather than a clinical one.
		public override string Action => HospitalActions.Book;
		public override AskText Title => AskText.Of("إلغاء عملية", "Cancel an operation");
		public override AskText Example => AskText.Of("الغِ عملية سالم — ارتفاع ضغط", "Cancel Salem's operation — blood pressure");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"الغ العملية", "الغاء العملية", "الغ", "اجل العملية", "شيل العملية",
			// «مش هتتعمل» IS GONE. A KEYWORD MUST NOT DONATE A WORD THAT NAMES NOTHING.
			//
			// «ازاي اعمل حاجة مش موجودة خالص» — deliberate nonsense — came back with confident,
			// precise steps for CANCELLING AN OPERATION. Measured, this act was offered on exactly
			// two words: «عمل», where the sentence's «اعمل» met «العملية», and «مش», donated by
			// this keyword. «مش» is a bare negation. It appears in any sentence denying anything
			// and says nothing whatever about cancelling an operation, so it handed a coincidence
			// the weight of somebody naming the job.
			//
			// Handing somebody precise instructions for the wrong operation is worse than saying
			// the product does not do it — they will go and follow them.
			//
			// Nothing is lost: «الغ العملية», «الغاء العملية», «اجل العملية» and «شيل العملية»
			// all carry the request, and every one of them names the operation.
			"cancel", "cancel the operation", "called off", "postpone", "scratch",
		};

		private static bool Eligible(HospitalTheatreCase c) => c.Case.Status == HospitalSurgeryStatus.Planned;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, day, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد عملية مجدولة يمكن إلغاؤها.", "No planned operation can be cancelled."), ct);
			if (problem != null) return Blocked(FieldCase, problem, choices);

			// THE REASON IS WHAT THE CANCELLATION IS FOR. A theatre list is reviewed afterwards to
			// find out why slots were lost, and "cancelled" with nothing beside it answers nothing.
			// The service refuses an empty one too; this refuses it earlier, under the field.
			var reason = Reason(question, row!);
			if (string.IsNullOrWhiteSpace(reason))
				return Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
					$"لماذا تُلغى؟ اكتب السبب في الجملة: «الغِ عملية {row!.Case.CaseNo} — ارتفاع الضغط».",
					$"Why is it cancelled? Say the reason in the sentence: “Cancel operation {row!.Case.CaseNo} — blood pressure”."),
					null, PatientField(row), CaseField(row, day!));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُلغى عملية {row.PatientName} ({TheatrePage.CaseName(row, true)}) الساعة {TheatrePage.Hhmm(row.Case.StartMinute)}، بسبب: {reason}.",
					$"{TheatrePage.PatientName(row, false)}'s operation ({TheatrePage.CaseName(row, false)}) at {TheatrePage.Hhmm(row.Case.StartMinute)} will be cancelled, because: {reason}."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), CaseField(row, day!),
					new("reason", AskText.Of("السبب", "Reason"), reason),
					new("act", FieldAct, IsAr
						? $"تصبح حالة العملية: ملغاة، بسببك ووقتك، وتُفرَّغ الغرفة ويتحرر الفريق"
							+ $" ({PageSay.Wait(row.Case.DurationMinutes).Ar} من وقت الغرفة)."
						: $"The operation becomes Cancelled with your reason and the time, and the theatre and team are freed"
							+ $" ({PageSay.Wait(row.Case.DurationMinutes).En} of theatre time)."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["caseId"] = row.Case.ID.ToString(CultureInfo.InvariantCulture),
					["no"] = row.Case.CaseNo,
					["reason"] = reason,
				},
			};
		}

		/// The words after the dash or colon — kept verbatim, because a reason is a record.
		private string Reason(string question, HospitalTheatreCase row)
		{
			var text = (question ?? "").Trim();
			int cut = text.IndexOfAny(new[] { '—', '-', ':', '：', '؛' });
			if (cut >= 0 && cut + 1 < text.Length)
			{
				var tail = text[(cut + 1)..].Trim();
				if (tail.Length >= 3) return tail;
			}
			var left = Subject(question);
			var drop = (ArabicText.Fold(row.PatientName) + " " + ArabicText.Fold(row.PatientNameEn ?? "") + " "
						+ ArabicText.Fold(row.Case.Name)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
						.ToHashSet(StringComparer.Ordinal);
			var kept = ArabicText.Words(left).Where(w => !drop.Contains(w)).ToList();
			return kept.Count >= 2 ? string.Join(" ", kept) : "";
		}

		public override Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> MoveAsync(HospitalSurgeryStatus.Cancelled, plan, ct);
	}
}
