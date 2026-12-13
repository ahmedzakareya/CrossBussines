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
	// MOVING AN EXAM THROUGH THE IMAGING DEPARTMENT — the three steps that are paperwork, and the
	// two that are not.
	//
	// SIGNING A REPORT IS NOT HERE. HospitalRadiologyService.SignAsync takes the findings and the
	// impression and locks them; it is a radiologist putting their name to what an image shows, and
	// the text is the whole act. An assistant that offered «وقّع التقرير» would either sign an empty
	// template or sign words it had no business composing. Writing the report (SaveReportAsync) is
	// absent for the same reason, one step earlier.
	//
	// WHAT IS HERE is the movement the board exists to show — the patient arrived, the scan started,
	// the scan finished — plus the one record that must exist and cannot be typed by a machine: that
	// somebody was TOLD about a critical finding. Each calls the method the screen's own button
	// calls, so the room rules ("this room is in maintenance", "the room is scanning another
	// patient"), the automatic room choice and the report template are the department's.
	//
	// THE ROOM IS NOT GUESSED WHEN THE SENTENCE NAMES ONE, and not invented when it does not: the
	// service already picks the shortest queue of the right modality, which is a better choice than
	// anything this layer could make, so it is left to do it.
	// =================================================================================================

	public abstract class RadiologyActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected RadiologyActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => RadiologyPage.PageKey;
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

		/// <summary>Final unless an act says otherwise. See EmergencyActionBase for why this
		/// is virtual with a cautious default, and why the default is not a classification.</summary>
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

		protected static readonly AskText FieldExam = AskText.Of("الفحص", "Exam");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldState = AskText.Of("الحالة", "State");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.RadQueue, AskVocabulary.RadRooms);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		private static bool NameMatches(string typed, HospitalRadRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.PatientName) + " " + ArabicText.Fold(r.PatientNameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>The exam this act is about — or a problem, or the rows it could be.</summary>
		protected async Task<(HospitalRadRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, Func<HospitalRadRow, bool> eligible,
			AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var all = await RadiologyPage.Svc(Sp).WorklistAsync(ctx, null, null, ct);
			var open = all.Where(eligible).ToList();

			// The accession number first, matched with its separators off — it is printed on the
			// request in the person's hand and it cannot be two patients.
			var byCode = all.FirstOrDefault(r => ArabicText.SaysCode(question, r.AccessionNo)
				|| ArabicText.SaysCode(question, r.Mrn));
			if (byCode != null)
				return eligible(byCode)
					? (byCode, null, none)
					: (null, AskText.Of(
						$"الفحص {byCode.AccessionNo} ({byCode.PatientName}) حالته: {RadiologyPage.Stage(byCode.Status).Ar}.",
						$"Exam {byCode.AccessionNo} ({RadiologyPage.PatientName(byCode, false)}) is {RadiologyPage.Stage(byCode.Status).En}."), none);

			var typed = string.Join(" ", ArabicText.Words(Subject(question)).Where(w => !w.All(char.IsDigit)));

			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي فحص تقصد؟", "Which exam?"), Offer(open, question));

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => string.Join(" ", ArabicText.Words(Subject(s)).Where(w => !w.All(char.IsDigit))), s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من فحص يطابق «{typed}». اختر الفحص:",
					$"More than one exam matches “{typed}”. Choose which:"), Offer(byName, question));

			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0)
				return (null, AskText.Of(
					$"لا يوجد فحص لـ«{typed}» في الحالة المطلوبة. أقرب ما وجدت: {elsewhere[0].AccessionNo} — {RadiologyPage.Stage(elsewhere[0].Status).Ar}.",
					$"No exam for “{typed}” is in the right state. The nearest: {elsewhere[0].AccessionNo} — {RadiologyPage.Stage(elsewhere[0].Status).En}."), none);

			return (null, AskText.Of($"لم أجد فحصًا يطابق «{typed}».", $"No exam matches “{typed}”."), none);
		}

		/// The rows as things to press — urgent first, each re-asking the whole sentence with the code.
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalRadRow> rows, string asked) =>
			rows.OrderByDescending(r => r.Priority == HospitalLabPriority.Stat)
				.ThenBy(r => r.OrderedAt)
				.Take(12)
				.Select(r => new PageChoice(
					Label: RadiologyPage.PatientName(r, IsAr),
					Detail: r.AccessionNo + " · " + RadiologyPage.ExamName(r, IsAr) + " · " + r.Modality,
					Photo: r.PatientPhoto ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.AccessionNo,
					Initials: HospitalUi.Initials(r.PatientName)))
				.ToList();

		protected PagePlanField PatientField(HospitalRadRow r) => new(
			"patient", FieldPatient, RadiologyPage.PatientName(r, IsAr),
			Photo: r.PatientPhoto ?? string.Empty,
			Detail: r.Mrn,
			Initials: HospitalUi.Initials(r.PatientName));

		protected PagePlanField ExamField(HospitalRadRow r) => new(
			"exam", FieldExam,
			r.AccessionNo + " · " + RadiologyPage.ExamName(r, IsAr),
			Detail: string.Join(" · ", new[]
			{
				r.Modality, r.RoomCode,
				r.Priority == HospitalLabPriority.Stat ? (IsAr ? "عاجل" : "Stat") : null,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		/// <summary>The contrast warning, as a problem under its own field — never a quiet pass.</summary>
		/// <remarks>
		/// It does not BLOCK, because the radiographer may well have cleared it with the referrer
		/// and the screen's own button does not block either. It is said, loudly, under a field of
		/// its own, so nobody confirms a scan without having read it.
		/// </remarks>
		protected static PagePlanField? ContrastField(HospitalRadRow r) => !r.ContrastAlert ? null
			: new PagePlanField("contrast", AskText.Of("تنبيه صبغة", "Contrast alert"),
				IsAr ? "يحتاج مراجعة قبل التصوير" : "review before scanning",
				Warning: AskText.Of(
					"هذا الفحص يستخدم صبغة، وفي ملف المريض ما يستدعي المراجعة قبلها. راجع الملف أو الطبيب الطالب قبل التأكيد.",
					"This exam uses contrast and the patient's file carries something to review before it. Check the file or the referring doctor before confirming."));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("orderId"), out var id) ? id : null;

		protected static string Url(int id) => "/Hospital/Radiology?order=" + id.ToString(CultureInfo.InvariantCulture);
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "سالم وصل للأشعة" — the patient is at the department and gets a room.
	// -------------------------------------------------------------------------------------------------
	public sealed class RadArriveAction : RadiologyActionBase
	{
		public RadArriveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "rad.arrive";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «الأشعة».",
				"From the menu: Hospital → Diagnostics → “Radiology”."),
			AskText.Of("ابحث عن الفحص في قائمة اليوم بالاسم أو برقم الطلب.",
				"Find the exam in today's list by name or request number."),
			AskText.Of("اضغط «وصل». يُخبر هذا القسم بأن المريض صار موجودًا فعلًا وينتظر.",
				"Press “Arrived”. This tells the department the patient is physically here and waiting."),
		};
		public override string Action => HospitalActions.Rad;
		public override AskText Title => AskText.Of("تسجيل وصول للأشعة", "Mark arrived at radiology");
		public override AskText Example => AskText.Of("سالم وصل للأشعة", "Salem has arrived at radiology");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"وصل للاشعة", "وصل", "سجل وصول", "حضر", "جه", "موجود", "استلمته",
			"arrived", "has arrived", "is here", "mark arrived", "check in",
		};

		private static bool Eligible(HospitalRadRow r) => r.Status == HospitalRadStatus.Scheduled;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا يوجد فحص مجدول ينتظر وصول مريضه.", "No scheduled exam is waiting for its patient."), ct);
			if (problem != null) return Blocked(FieldExam, problem, choices);

			var fields = new List<PagePlanField>
			{
				PatientField(row!), ExamField(row!),
				new("state", FieldState, IsAr ? RadiologyPage.Stage(row!.Status).Ar : RadiologyPage.Stage(row!.Status).En),
				// THE ROOM IS THE DEPARTMENT'S CHOICE, NOT THIS LAYER'S, and the plan says so rather
				// than naming a room it has not actually reserved.
				new("room", AskText.Of("الغرفة", "Room"), IsAr
					? "يختارها النظام: أقصر طابور بين غرف هذا النوع العاملة"
					: "chosen by the system: the shortest queue among working rooms of this modality"),
				new("act", FieldAct, IsAr
					? "تصبح حالة الفحص: وصل المريض، ويُسجَّل الوقت واسمك، ويدخل طابور غرفته."
					: "The exam becomes Arrived, with the time and your name, and joins its room's queue."),
			};
			if (ContrastField(row) is { } c) fields.Add(c);

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل وصول {row.PatientName} لفحص {RadiologyPage.ExamName(row, true)} ({row.AccessionNo}).",
					$"{RadiologyPage.PatientName(row, false)} will be marked as arrived for {RadiologyPage.ExamName(row, false)} ({row.AccessionNo})."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			// roomId null: the service picks the shortest queue of the right modality.
			var r = await RadiologyPage.Svc(Sp).ArriveAsync(ctx, id, null, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّل وصول مريض الفحص {acc}.", $"The patient for exam {acc} is marked arrived."),
					null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم يُسجَّل الوصول: {r.Error}", $"Not marked: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "ابدأ تصوير ..." — the machine starts.
	// -------------------------------------------------------------------------------------------------
	public sealed class RadStartScanAction : RadiologyActionBase
	{
		public RadStartScanAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "rad.start";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «الأشعة».",
				"From the menu: Hospital → Diagnostics → “Radiology”."),
			AskText.Of("افتح فحص المريض الذي وصل.",
				"Open the exam for a patient who has arrived."),
			AskText.Of("اضغط «بدء». يُسجَّل الوقت، ومنه يُحسب زمن الفحص وزمن انتظار المريض.",
				"Press “Start”. The time is recorded, and both the scan time and the patient's wait are measured from it."),
		};
		public override string Action => HospitalActions.Rad;
		public override AskText Title => AskText.Of("بدء تصوير", "Start a scan");
		public override AskText Example => AskText.Of("ابدأ تصوير 24-000123", "Start scan 24-000123");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"ابدا التصوير", "ابدا تصوير", "بدء التصوير", "دخل الغرفة", "على الجهاز", "ابدا",
			"start scan", "start the scan", "begin scan", "into the room", "start",
		};

		private static bool Eligible(HospitalRadRow r) => r.Status == HospitalRadStatus.Arrived;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا يوجد مريض وصل وينتظر التصوير.", "No arrived patient is waiting to be scanned."), ct);
			if (problem != null) return Blocked(FieldExam, problem, choices);

			var fields = new List<PagePlanField>
			{
				PatientField(row!), ExamField(row!),
				new("state", FieldState, IsAr ? RadiologyPage.Stage(row!.Status).Ar : RadiologyPage.Stage(row!.Status).En),
				new("act", FieldAct, IsAr
					? "تصبح حالة الفحص: تحت التصوير، ويُسجَّل وقت البدء واسمك. الغرفة تُحجز لهذا المريض وحده."
					: "The exam becomes Scanning, with the start time and your name. The room is held for this patient alone."),
			};
			if (ContrastField(row) is { } c) fields.Add(c);

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيبدأ تصوير {row.PatientName} — {RadiologyPage.ExamName(row, true)} ({row.AccessionNo})"
						+ (string.IsNullOrWhiteSpace(row.RoomCode) ? "." : $" في الغرفة {row.RoomCode}."),
					$"The scan for {RadiologyPage.PatientName(row, false)} — {RadiologyPage.ExamName(row, false)} ({row.AccessionNo})"
						+ (string.IsNullOrWhiteSpace(row.RoomCode) ? " will start." : $" will start in room {row.RoomCode}.")),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			// "This room is in maintenance" and "the room is scanning another patient" are the
			// department's own refusals and are repeated as they are.
			var r = await RadiologyPage.Svc(Sp).StartScanAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"بدأ تصوير الفحص {acc}.", $"Scan {acc} started."), null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم يبدأ التصوير: {r.Error}", $"Not started: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 3. "خلص تصوير ..." — the machine is free and the report is owed.
	// -------------------------------------------------------------------------------------------------
	public sealed class RadEndScanAction : RadiologyActionBase
	{
		public RadEndScanAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "rad.end";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «الأشعة».",
				"From the menu: Hospital → Diagnostics → “Radiology”."),
			AskText.Of("افتح الفحص الذي بدأ.",
				"Open the scan that is in progress."),
			AskText.Of("اضغط «إنهاء». يصير الجهاز متاحًا لمن بعده، ويذهب الفحص إلى طابور التقرير.",
				"Press “Finish”. The machine becomes available for the next patient and the exam moves to the reporting queue."),
		};
		public override string Action => HospitalActions.Rad;
		public override AskText Title => AskText.Of("إنهاء تصوير", "Finish a scan");
		public override AskText Example => AskText.Of("خلص تصوير 24-000123", "Finish scan 24-000123");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"خلص التصوير", "انتهى التصوير", "خلصت التصوير", "طلع من الغرفة", "انهي التصوير", "خلص",
			"finish scan", "end scan", "scan done", "finished", "out of the room",
		};

		private static bool Eligible(HospitalRadRow r) => r.Status == HospitalRadStatus.Scanning;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا يوجد تصوير جارٍ.", "No scan is in progress."), ct);
			if (problem != null) return Blocked(FieldExam, problem, choices);

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سينتهي تصوير {row!.PatientName} ({row.AccessionNo}) وتُفرَّغ الغرفة، ويصبح الفحص في انتظار التقرير.",
					$"The scan for {RadiologyPage.PatientName(row!, false)} ({row.AccessionNo}) will end, the room is freed, and the exam awaits its report."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), ExamField(row),
					new("state", FieldState, IsAr ? RadiologyPage.Stage(row.Status).Ar : RadiologyPage.Stage(row.Status).En),
					// SAYING WHAT THIS DOES NOT DO. Finishing a scan does not report it, and the
					// doctor who asked for it still sees nothing until somebody signs.
					new("act", FieldAct, IsAr
						? "تصبح حالة الفحص: ينتظر التقرير، وتُفتح مسودة التقرير من قالب الفحص."
							+ " الطبيب الطالب لا يرى شيئًا قبل توقيع التقرير."
						: "The exam becomes Awaiting report and a draft opens from the exam's template."
							+ " The referring doctor sees nothing until the report is signed."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			var r = await RadiologyPage.Svc(Sp).EndScanAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"انتهى تصوير الفحص {acc}.", $"Scan {acc} finished."), null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم يُسجَّل الانتهاء: {r.Error}", $"Not recorded: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 4. "اجعل ... عاجلًا" — moving an exam up the queue, which is a decision with a name on it.
	// -------------------------------------------------------------------------------------------------
	public sealed class RadPriorityAction : RadiologyActionBase
	{
		public RadPriorityAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "rad.priority";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «الأشعة».",
				"From the menu: Hospital → Diagnostics → “Radiology”."),
			AskText.Of("افتح الفحص من قائمة اليوم.",
				"Open the exam from today's list."),
			AskText.Of("غيّر الأولوية (عادي، عاجل، حرج). يتغيّر الترتيب في الطابور لكل القسم فورًا.",
				"Change the priority (routine, urgent, critical). The order of the queue changes for the whole department immediately."),
			AskText.Of("هذه الخطوة الوحيدة هنا التي تعود كما كانت: غيّرها مرة أخرى فتعود.",
				"This is the one step here that simply goes back: set it again and it is as it was."),
		};

		/// <summary>A priority is a field. Setting it again is the whole of putting it back.</summary>
		public override PageUndo Undo => PageUndo.Reversible;
		public override string Action => HospitalActions.Rad;
		public override AskText Title => AskText.Of("تغيير أولوية فحص", "Change an exam's priority");
		public override AskText Example => AskText.Of("اجعل فحص سالم عاجلًا", "Make Salem's exam stat");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اجعله عاجل", "خليه عاجل", "عاجل", "استعجل", "مستعجل", "قدمه", "اولوية", "روتيني",
			"stat", "urgent", "routine", "priority", "bump", "expedite",
		};

		private static readonly (string Code, string[] Words)[] Levels =
		{
			(HospitalLabPriority.Stat, new[] { "عاجل", "عاجلا", "فورا", "حالا", "stat", "immediately" }),
			(HospitalLabPriority.Urgent, new[] { "مستعجل", "مستعجلا", "urgent", "expedite" }),
			(HospitalLabPriority.Routine, new[] { "روتيني", "عادي", "routine", "normal" }),
		};

		private static bool Eligible(HospitalRadRow r) => r.Status != HospitalRadStatus.Signed;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var said = ArabicLexicon.Said(question);
			var level = Levels.FirstOrDefault(l => l.Words.Any(w => ArabicLexicon.Weigh(said, w) > 0));

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا يوجد فحص مفتوح.", "No open exam."), ct);
			if (problem != null) return Blocked(FieldExam, problem, choices);

			if (level.Code == null)
				return Blocked(AskText.Of("الأولوية", "Priority"), AskText.Of(
					"أي أولوية؟ اكتبها في الجملة: عاجل، مستعجل، أو روتيني.",
					"Which priority? Say it in the sentence: stat, urgent or routine."),
					null, PatientField(row!), ExamField(row!));

			if (string.Equals(row!.Priority, level.Code, StringComparison.OrdinalIgnoreCase))
				return Blocked(AskText.Of("الأولوية", "Priority"), AskText.Of(
					$"الفحص {row.AccessionNo} أولويته بالفعل {Say(level.Code).Ar}.",
					$"Exam {row.AccessionNo} is already {Say(level.Code).En}."),
					null, PatientField(row), ExamField(row));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستتغيّر أولوية فحص {row.PatientName} ({row.AccessionNo}) من {Say(row.Priority).Ar} إلى {Say(level.Code).Ar}.",
					$"The priority of {RadiologyPage.PatientName(row, false)}'s exam ({row.AccessionNo}) will change from {Say(row.Priority).En} to {Say(level.Code).En}."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), ExamField(row),
					new("from", AskText.Of("الأولوية الآن", "Priority now"), IsAr ? Say(row.Priority).Ar : Say(row.Priority).En),
					new("to", AskText.Of("ستصبح", "Will become"), IsAr ? Say(level.Code).Ar : Say(level.Code).En),
					// WHAT THIS COSTS SOMEBODY ELSE. Moving one exam up moves every other one down,
					// and a confirmation that hides that is asking for half a decision.
					new("act", FieldAct, level.Code == HospitalLabPriority.Stat
						? (IsAr ? "يتقدَّم هذا الفحص على كل ما في الطابور، فيتأخر غيره بالمقابل."
								: "This exam jumps the whole queue, which puts every other one behind it.")
						: (IsAr ? "يُعاد ترتيب الفحص في الطابور حسب أولويته الجديدة."
								: "The exam is re-ordered in the queue by its new priority.")),
				},
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
					["priority"] = level.Code,
				},
			};
		}

		private static AskText Say(string p) => p switch
		{
			HospitalLabPriority.Stat => AskText.Of("عاجل", "stat"),
			HospitalLabPriority.Urgent => AskText.Of("مستعجل", "urgent"),
			_ => AskText.Of("روتيني", "routine"),
		};

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			var pri = plan.Parameters.GetValueOrDefault("priority") ?? "";
			var r = await RadiologyPage.Svc(Sp).SetPriorityAsync(ctx, id, pri, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"تغيّرت أولوية الفحص {acc}.", $"Priority of exam {acc} changed."), null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم تتغيّر الأولوية: {r.Error}", $"Not changed: {r.Error}"), r.Error);
		}
	}
}
