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
	// MOVING A PATIENT THROUGH THE EMERGENCY DEPARTMENT — and the two things this will not do.
	//
	// TRIAGE IS NOT HERE. HospitalEmergencyService.TriageAsync takes a severity level and a set of
	// vital signs, and the level is the single most consequential number anybody records in this
	// hospital: it decides who is seen first. It is arrived at by looking at the patient and by
	// measuring them, not by reading a sentence somebody typed about them. An assistant that
	// offered «افرز المريض ٣» would be inventing the one judgement the whole board is sorted by.
	//
	// CLOSING A VISIT IS NOT HERE EITHER. A visit closes with an OUTCOME — discharged, admitted,
	// transferred, died, left without being seen — and each of those is a clinical decision with
	// consequences that outlive the shift. HospitalEmergencyRules.CloseRefusal already guards the
	// sequence; what it cannot guard is somebody picking the wrong outcome because it was the
	// easiest word to type.
	//
	// WHAT IS HERE is the movement the board exists to show: putting somebody in a bay, and moving
	// them along the lane. Both call the service the board's own buttons call, so the lane rules,
	// the "triage first" refusal, the door-to-doctor stamp and the optimistic-concurrency guard are
	// the department's and are not restated here.
	// =================================================================================================

	public abstract class EmergencyActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected EmergencyActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => EmergencyPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The same authority the board's own buttons need. The page reads under `read`; moving a
		/// patient is not reading.
		public string Action => HospitalActions.Admit;
		public abstract string Key { get; }

		/// <summary>The by-hand path. Empty until the act writes one — and 27 of 30 never did.</summary>
		/// <remarks>
		/// VIRTUAL so an act can fill it in. It is a default interface member on IPageAction,
		/// which a derived class cannot override unless the base restates it — so for the whole
		/// hospital this was silently unfillable, and every how-to answer about it came back
		/// "Here is how:" followed by nothing at all.
		/// </remarks>
		public virtual IReadOnlyList<AskText> Steps => System.Array.Empty<AskText>();

		/// <summary>Final unless an act says otherwise — see <see cref="PageUndo"/>.</summary>
		/// <remarks>
		/// VIRTUAL, NOT ABSTRACT, AND THE DEFAULT IS THE CAUTIOUS ONE. Made abstract, every act
		/// would have to answer, and an author in a hurry answers with whatever compiles — which
		/// is how a drug ends up dispensed behind a button that confirms like a priority change.
		/// Left virtual, silence means Final, and silence is safe.
		///
		/// SO AN ACT ON THIS DEFAULT IS NOT A CLASSIFIED ACT. The ones that declare a tier were
		/// placed by reading what they actually write. The rest are conservative, not decided:
		/// marking a patient arrived is plainly undoable in practice and sits here anyway,
		/// because nothing I read proved WHICH act puts it back. That is a question for somebody
		/// who knows the ward, and overstating the cost of an act is the harmless direction to
		/// be wrong in while they answer it.
		/// </remarks>
		public virtual PageUndo Undo => PageUndo.Final;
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
		protected static readonly AskText FieldVisit = AskText.Of("الزيارة", "Visit");
		protected static readonly AskText FieldLane = AskText.Of("المسار", "Lane");
		protected static readonly AskText FieldBay = AskText.Of("الخليج", "Bay");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>What is left of the sentence once the act's own words are taken out.</summary>
		protected string Subject(string question, params string[] alsoDrop)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.ErBoard, AskVocabulary.ErUntriaged);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var w in alsoDrop)
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		/// <summary>Does the sentence name this person — by their file name, or by the label an
		/// unidentified arrival was given?</summary>
		private static bool NameMatches(string typed, HospitalErRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			// AN UNKNOWN PATIENT IS NAMED BY THEIR LABEL, which is how the department refers to
			// them out loud until somebody finds a wallet. Leaving the label out would make the
			// patients with no file the only ones nobody could reach by speaking.
			var have = string.Join(" ", new[]
			{
				ArabicText.Fold(r.PatientName ?? ""), ArabicText.Fold(r.PatientNameEn ?? ""),
				ArabicText.Fold(r.Visit.UnknownLabel ?? ""),
			}).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>The visit this act is about — or a problem, or the rows it could be.</summary>
		protected async Task<(HospitalErRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, Func<HospitalErRow, bool> eligible,
			AskText emptyHint, CancellationToken ct, params string[] alsoDrop)
		{
			var none = Array.Empty<PageChoice>();
			var all = await EmergencyPage.Svc(Sp).BoardAsync(ctx, DateTime.UtcNow, null, ct);
			var open = all.Where(eligible).ToList();

			// The visit number and the file number, matched against the whole sentence and with
			// their separators off — a printed code folds into two words and never compares equal.
			var byCode = all.FirstOrDefault(r => ArabicText.SaysCode(question, r.Visit.VisitNo)
				|| (r.Mrn != null && ArabicText.SaysCode(question, r.Mrn)));
			if (byCode != null)
				return eligible(byCode) ? (byCode, null, none) : (null, Why(byCode), none);

			var typed = string.Join(" ", ArabicText.Words(Subject(question, alsoDrop))
				.Where(w => !w.All(char.IsDigit)));

			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي مريض تقصد؟", "Which patient?"), Offer(open, question));

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => string.Join(" ", ArabicText.Words(Subject(s, alsoDrop)).Where(w => !w.All(char.IsDigit))), s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من حالة تطابق «{typed}». اختر الحالة:",
					$"More than one case matches “{typed}”. Choose which:"), Offer(byName, question));

			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0) return (null, Why(elsewhere[0]), none);

			return (null, AskText.Of(
				$"لا أحد في الطوارئ يطابق «{typed}».",
				$"Nobody in the emergency department matches “{typed}”."), none);
		}

		/// Why this one is not a case this act can touch — the lane it is actually in.
		private static AskText Why(HospitalErRow r) => AskText.Of(
			$"{EmergencyPage.Who(r, true)} ({r.Visit.VisitNo}) حالته: {EmergencyPage.Lane(r.Visit.Stage).Ar}.",
			$"{EmergencyPage.Who(r, false)} ({r.Visit.VisitNo}) is {EmergencyPage.Lane(r.Visit.Stage).En}.");

		/// The rows as things to press — in the board's own order, sickest and longest-waiting
		/// first, and each re-asking the whole sentence with the visit number.
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalErRow> rows, string asked) =>
			rows.OrderBy(r => r.Visit.Esi ?? 9)
				.ThenByDescending(r => r.WaitMinutes)
				.Take(12)
				.Select(r => new PageChoice(
					Label: EmergencyPage.Who(r, IsAr),
					Detail: r.Visit.VisitNo + " · " + EmergencyPage.EsiText(r.Visit.Esi, IsAr)
						+ (string.IsNullOrWhiteSpace(r.Bay) ? "" : " · " + r.Bay),
					Photo: r.Photo ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.Visit.VisitNo,
					Initials: HospitalUi.Initials(EmergencyPage.Who(r, true))))
				.ToList();

		protected PagePlanField PatientField(HospitalErRow r) => new(
			"patient", FieldPatient, EmergencyPage.Who(r, IsAr),
			Problem: r.Visit.PatientId == null
				? AskText.Of("هذه الحالة بلا ملف بعد — لا يمكن مراجعة حساسيتها ولا تاريخها.",
					"This case has no file yet — allergies and history cannot be checked.")
				: null,
			Photo: r.Photo ?? string.Empty,
			Detail: r.Mrn,
			Initials: HospitalUi.Initials(EmergencyPage.Who(r, true)));

		protected PagePlanField VisitField(HospitalErRow r) => new(
			"visit", FieldVisit,
			r.Visit.VisitNo + " · " + EmergencyPage.EsiText(r.Visit.Esi, IsAr),
			Detail: string.Join(" · ", new[]
			{
				IsAr ? EmergencyPage.Lane(r.Visit.Stage).Ar : EmergencyPage.Lane(r.Visit.Stage).En,
				IsAr ? $"منذ {PageSay.Wait(r.WaitMinutes).Ar}" : PageSay.Wait(r.WaitMinutes).En,
				r.Bay,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("visitId"), out var id) ? id : null;
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "حط سالم في خليج ٣" — a patient into a bay.
	// -------------------------------------------------------------------------------------------------
	public sealed class ErBayAction : EmergencyActionBase
	{
		public ErBayAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "er.bay";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← الطوارئ ← «لوحة الطوارئ».",
				"From the menu: Hospital → Emergency → “Emergency board”."),
			AskText.Of("ابحث عن الحالة في اللوح بالاسم أو برقم الحالة.",
				"Find the case on the board by name or case number."),
			AskText.Of("اختر خليجًا شاغرًا. لا يُعرض المشغول — فاللوح هو الذي يقرّر الشاغر لا أنت.",
				"Choose a free bay. Occupied bays are not offered — the board decides what is free, not you."),
			AskText.Of("وإن وضعته في خليج خاطئ فضعه في الصحيح مباشرة؛ فهذا يُصحَّح بإعادة التعيين.",
				"If you put them in the wrong bay, simply assign the right one — this is corrected by reassigning."),
		};

		/// <summary>Assigning a bay is reassigning a bay: the same screen does it again with a different bay.</summary>
		public override PageUndo Undo => PageUndo.Reversible;
		public override AskText Title => AskText.Of("وضع مريض في خليج", "Put a patient in a bay");
		public override AskText Example => AskText.Of("حط سالم في خليج 3", "Put Salem in bay 3");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"حط في خليج", "ضع في خليج", "خليج", "سرير الطوارئ", "انقل الى خليج", "ادخله خليج",
			"bay", "put in bay", "move to bay", "assign bay",
		};

		private static bool Eligible(HospitalErRow r) => r.Visit.Stage != HospitalErStage.Closed;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var svc = EmergencyPage.Svc(Sp);
			var bays = await svc.BaysAsync(ctx, true, ct);

			// THE BAY IS READ OFF THE SENTENCE FIRST AND ITS WORDS ARE THEN SUBTRACTED FROM THE
			// NAME. «حط سالم في خليج ٣» has a number in it that is not a file number and a word
			// («خليج») that is not part of anybody's name.
			var bay = bays.FirstOrDefault(b => ArabicText.SaysCode(question, b.Bay.Code))
				?? bays.FirstOrDefault(b => NamesBay(question, b));

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد حالة مفتوحة في الطوارئ.", "No open emergency case."), ct,
				bay?.Bay.Code ?? "", bay?.Bay.Name ?? "", bay?.Bay.NameEn ?? "");
			if (problem != null) return Blocked(FieldPatient, problem, choices);

			if (bay == null)
				return Blocked(FieldBay, AskText.Of(
					"أي خليج؟ اكتب رقمه أو اسمه في الجملة. المتاح الآن: "
						+ Free(bays, true),
					"Which bay? Say its number or name in the sentence. Free now: " + Free(bays, false)),
					null, PatientField(row!), VisitField(row!));

			// OCCUPIED IS A FACT, NOT A FAILURE AFTER THE FACT. The service refuses it too; this
			// says so under the field, before anybody confirms anything.
			if (bay.VisitId != null && bay.VisitId != row!.Visit.ID)
				return Blocked(FieldBay, AskText.Of(
					$"الخليج {BayName(bay, true)} مشغول بمريض آخر. المتاح الآن: " + Free(bays, true),
					$"Bay {BayName(bay, false)} has another patient in it. Free now: " + Free(bays, false)),
					null, PatientField(row!), VisitField(row!));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُنقل {EmergencyPage.Who(row!, true)} إلى الخليج {BayName(bay, true)}.",
					$"{EmergencyPage.Who(row!, false)} will be moved to bay {BayName(bay, false)}."),
				Fields = new List<PagePlanField>
				{
					PatientField(row!), VisitField(row!),
					new("bay", FieldBay, BayName(bay, IsAr),
						Detail: string.IsNullOrWhiteSpace(row!.Bay) ? null
							: (IsAr ? $"كان في {row.Bay}" : $"was in {row.Bay}")),
					new("act", FieldAct, IsAr
						? "يُسجَّل الخليج على الزيارة ويظهر المريض فيه على اللوح. لا يتغيّر مساره ولا فرزه."
						: "The bay is recorded on the visit and the patient shows there on the board. The lane and the triage level do not change."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["visitId"] = row.Visit.ID.ToString(CultureInfo.InvariantCulture),
					["visitNo"] = row.Visit.VisitNo,
					["bayId"] = bay.Bay.ID.ToString(CultureInfo.InvariantCulture),
					["bayName"] = BayName(bay, IsAr),
				},
			};
		}

		private static bool NamesBay(string question, HospitalErBayRow b)
		{
			var said = ArabicLexicon.Said(question);
			return (!string.IsNullOrWhiteSpace(b.Bay.Name) && ArabicLexicon.Weigh(said, b.Bay.Name) > 0)
				|| (!string.IsNullOrWhiteSpace(b.Bay.NameEn) && ArabicLexicon.Weigh(said, b.Bay.NameEn!) > 0);
		}

		private static string BayName(HospitalErBayRow b, bool isAr) =>
			b.Bay.Code + " — " + (isAr ? b.Bay.Name : (string.IsNullOrWhiteSpace(b.Bay.NameEn) ? b.Bay.Name : b.Bay.NameEn!));

		/// Which bays are actually free — listed, because "which bay?" with no list is a question
		/// the person has to go and look up the answer to.
		private static string Free(IReadOnlyList<HospitalErBayRow> bays, bool isAr)
		{
			var free = bays.Where(b => b.VisitId == null).Select(b => b.Bay.Code).Take(10).ToList();
			return free.Count == 0 ? (isAr ? "لا يوجد خليج شاغر" : "none") : string.Join("، ", free);
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("bayId"), out var bayId))
				return new PageDone(false, AskText.Of("خليج غير صالح.", "Invalid bay."), "bad_bay");

			var bay = plan.Parameters.GetValueOrDefault("bayName") ?? "";
			var r = await EmergencyPage.Svc(Sp).BayAsync(ctx, id, bayId, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"نُقل المريض إلى الخليج {bay}.", $"The patient is in bay {bay}."),
					null, r.Id, "/Hospital/Emergency")
				: new PageDone(false, AskText.Of($"لم يتم النقل: {r.Error}", $"Not moved: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "ادخل سالم للعلاج عند د. أحمد" — along the board.
	// -------------------------------------------------------------------------------------------------
	public sealed class ErMoveAction : EmergencyActionBase
	{
		public ErMoveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "er.move";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← الطوارئ ← «لوحة الطوارئ».",
				"From the menu: Hospital → Emergency → “Emergency board”."),
			AskText.Of("افتح الحالة من اللوح.",
				"Open the case from the board."),
			AskText.Of("اختر المرحلة الجديدة (فرز، كشف، ملاحظة، خروج…) والطبيب إن احتاجت المرحلة إليه.",
				"Choose the new stage (triage, assessment, observation, discharge…) and the doctor if that stage needs one."),
			AskText.Of("يتحدّث اللوح لكل الموجودين فورًا، ويبدأ وقت المرحلة من الآن.",
				"The board updates for everybody immediately, and the clock on the new stage starts now."),
		};

		/// <summary>The board moves a patient between stages in both directions.</summary>
		public override PageUndo Undo => PageUndo.Reversible;
		public override AskText Title => AskText.Of("تحريك حالة على اللوح", "Move a case along the board");
		public override AskText Example => AskText.Of("ادخل سالم للعلاج عند د. أحمد زكريا", "Move Salem into treatment with Dr Ahmed Zakarya");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"حرك", "انقل", "ادخل", "خله", "رجع", "للعلاج", "للملاحظة", "للانتظار", "للقرار",
			"move", "send to", "take to", "into treatment", "to observation", "to waiting", "to disposition",
		};

		/// How each lane is actually asked for. The lane words are also subtracted from the name,
		/// so «ادخل سالم للعلاج» does not go looking for a patient called «سالم للعلاج».
		private static readonly (string Stage, string[] Words)[] LaneWords =
		{
			(HospitalErStage.Treatment, new[] { "العلاج", "علاج", "غرفة العلاج", "treatment", "treat" }),
			(HospitalErStage.Observation, new[] { "الملاحظة", "ملاحظة", "المراقبة", "observation", "observe" }),
			(HospitalErStage.Waiting, new[] { "الانتظار", "انتظار", "صالة الانتظار", "waiting", "wait" }),
			(HospitalErStage.Disposition, new[] { "القرار", "قرار", "التصرف", "الخروج", "disposition", "decision" }),
		};

		private static bool Eligible(HospitalErRow r) => r.Visit.Stage != HospitalErStage.Closed;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var said = ArabicLexicon.Said(question);
			var lane = LaneWords.FirstOrDefault(l => l.Words.Any(w => ArabicLexicon.Weigh(said, w) > 0));

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد حالة مفتوحة في الطوارئ.", "No open emergency case."), ct,
				lane.Words ?? Array.Empty<string>());
			if (problem != null) return Blocked(FieldPatient, problem, choices);

			if (lane.Stage == null)
				return Blocked(FieldLane, AskText.Of(
					"إلى أين؟ اكتبها في الجملة: الانتظار، العلاج، الملاحظة، أو القرار.",
					"Where to? Say it in the sentence: waiting, treatment, observation or disposition."),
					null, PatientField(row!), VisitField(row!));

			// EVERY REFUSAL THE SERVICE WOULD GIVE, GIVEN HERE INSTEAD — before the confirmation,
			// under the field it belongs to. The service still checks all of them; this only makes
			// sure nobody is asked to confirm something that was never going to happen.
			if (row!.Visit.Stage == HospitalErStage.Triage && row.Visit.Esi == null)
				return Blocked(FieldLane, AskText.Of(
					"لم يُفرز هذا المريض بعد. الفرز يُسجَّل على الشاشة بمستواه وعلاماته الحيوية، ثم يتحرك على اللوح.",
					"This patient has not been triaged. Triage is recorded on the screen with its level and vital"
						+ " signs, and the case moves afterwards."),
					null, PatientField(row), VisitField(row));

			if (!HospitalEmergencyRules.CanMove(row.Visit.Stage, lane.Stage,
					row.Visit.SeenAt != null || lane.Stage == HospitalErStage.Treatment))
				return Blocked(FieldLane, AskText.Of(
					$"لا يمكن النقل من «{EmergencyPage.Lane(row.Visit.Stage).Ar}» إلى «{EmergencyPage.Lane(lane.Stage).Ar}».",
					$"A case cannot go from “{EmergencyPage.Lane(row.Visit.Stage).En}” to “{EmergencyPage.Lane(lane.Stage).En}”."),
					null, PatientField(row), VisitField(row));

			// INTO TREATMENT A PATIENT NEEDS A DOCTOR, and this is where door-to-doctor stops. The
			// doctor already on the visit counts; otherwise the sentence has to name one.
			int? doctorId = null;
			string? doctorName = row.Doctor;
			if (lane.Stage == HospitalErStage.Treatment && row.Visit.PractitionerId == null)
			{
				var (did, dname) = await DoctorIn(ctx, question, ct);
				if (did == null)
					return Blocked(AskText.Of("الطبيب", "Doctor"), AskText.Of(
						"مَن الطبيب الذي يستلم المريض؟ اكتب اسمه في الجملة.",
						"Which doctor takes the patient? Name them in the sentence."),
						null, PatientField(row), VisitField(row));
				doctorId = did;
				doctorName = dname;
			}

			var fields = new List<PagePlanField>
			{
				PatientField(row), VisitField(row),
				new("lane", FieldLane, IsAr ? EmergencyPage.Lane(lane.Stage).Ar : EmergencyPage.Lane(lane.Stage).En,
					Detail: IsAr ? $"كان: {EmergencyPage.Lane(row.Visit.Stage).Ar}" : $"was: {EmergencyPage.Lane(row.Visit.Stage).En}"),
			};
			if (lane.Stage == HospitalErStage.Treatment)
				fields.Add(new PagePlanField("doctor", AskText.Of("الطبيب", "Doctor"), doctorName,
					Detail: row.Visit.SeenAt == null
						? (IsAr ? "هذه أول مرة يستلمه فيها طبيب — سيُسجَّل زمن «من الباب للطبيب»"
								: "the first doctor to take this patient — door-to-doctor is stamped now")
						: null));
			fields.Add(new PagePlanField("act", FieldAct, IsAr
				? "تنتقل الحالة إلى هذا المسار على اللوح، ويُسجَّل الطبيب عليها إن ذُكر."
				: "The case moves to that lane on the board, and the doctor is recorded on it when one was named."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سينتقل {EmergencyPage.Who(row, true)} إلى «{EmergencyPage.Lane(lane.Stage).Ar}»"
						+ (lane.Stage == HospitalErStage.Treatment && doctorName != null ? $" عند {doctorName}." : "."),
					$"{EmergencyPage.Who(row, false)} will move to “{EmergencyPage.Lane(lane.Stage).En}”"
						+ (lane.Stage == HospitalErStage.Treatment && doctorName != null ? $" with {doctorName}." : ".")),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["visitId"] = row.Visit.ID.ToString(CultureInfo.InvariantCulture),
					["visitNo"] = row.Visit.VisitNo,
					["stage"] = lane.Stage,
					["doctorId"] = doctorId?.ToString(CultureInfo.InvariantCulture),
				},
			};
		}

		/// <summary>The doctor the sentence names, from the department's own active list.</summary>
		/// <remarks>
		/// Matched over the practitioners this company has, so a name that is not one of them finds
		/// nothing rather than being written down as free text. The service checks the id again.
		/// </remarks>
		private async Task<(int? Id, string? Name)> DoctorIn(BusinessContext ctx, string question, CancellationToken ct)
		{
			var said = ArabicLexicon.Said(question);
			var docs = await EmergencyPage.DoctorsAsync(Sp, ctx, ct);
			(int Id, string Name, int Score) best = (0, "", 0);
			foreach (var d in docs)
			{
				int score = Math.Max(
					ArabicLexicon.Weigh(said, d.Name),
					string.IsNullOrWhiteSpace(d.NameEn) ? 0 : ArabicLexicon.Weigh(said, d.NameEn!));
				if (score > best.Score) best = (d.Id, IsAr ? d.Name : (d.NameEn ?? d.Name), score);
			}
			return best.Score > 0 ? (best.Id, best.Name) : (null, null);
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var stage = plan.Parameters.GetValueOrDefault("stage") ?? "";
			int? doctorId = int.TryParse(plan.Parameters.GetValueOrDefault("doctorId"), out var d) ? d : null;
			var r = await EmergencyPage.Svc(Sp).MoveAsync(ctx, id, stage, doctorId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of(
						$"انتقلت الحالة إلى «{EmergencyPage.Lane(stage).Ar}».",
						$"The case moved to “{EmergencyPage.Lane(stage).En}”."),
					null, r.Id, "/Hospital/Emergency")
				: new PageDone(false, AskText.Of($"لم تنتقل الحالة: {r.Error}", $"Not moved: {r.Error}"), r.Error);
		}
	}
}
