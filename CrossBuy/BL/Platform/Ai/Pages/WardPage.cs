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
	// THE WARD, READ ALOUD — a nurse's board, where the question is always "what is late".
	//
	// A nursing shift is a clock with people attached to it. The board already draws every dose in
	// its hour and every task against its patient, and the two things a nurse asks between rooms
	// are "what is overdue" and "what is due in this hour" — both of which are sums across a grid
	// that is laid out by hour, which is the worst possible shape to add up by eye.
	//
	// AN OVERDUE DOSE IS NAMED WITH ITS PATIENT AND ITS BED. «ثلاث جرعات متأخرة» sends somebody to
	// look for them; «بنادول لسالم، سرير ٤، متأخرة ساعة» sends them to the room. The page carries
	// the bed because that is the coordinate a ward actually navigates by.
	//
	// AN ALLERGY IS SAID OUT LOUD. The board shows it per row and so does this: a summary that
	// lists doses and omits that this patient cannot have penicillin reads as "nothing else here".
	//
	// THE WARD IS PICKED THE WAY THE SCREEN PICKS IT — the first ward when the sentence names none,
	// and by name or code when it does. Nothing here invents a ward the person is not looking at.
	// =================================================================================================
	public sealed class WardPage : IPageAi
	{
		public const string PageKey = "hospital.ward";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public WardPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الجناح", "Ward");

		/// <summary>Where this screen is in the menu, and the way to it.</summary>
		/// <remarks>
		/// THIRTEEN HOSPITAL SCREENS DECLARED NEITHER OF THESE, and the seven screens outside
		/// the hospital declared both. So every how-to answer about the hospital named no
		/// place and offered no link: the layer worked and had nothing to say. Taken from
		/// MainMenu.Hospital() rather than written from memory — a path somebody cannot find
		/// is worse than no path, because they go looking and blame themselves.
		/// </remarks>
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Hospital", "Nursing");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.WardDoses, AskVocabulary.WardPatients, AskVocabulary.WardTasks, AskVocabulary.WardMilk };   // sg115: the mothers' milk

		internal static HospitalNursingService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalNursingService>(sp);

		internal static string WardName(HospitalWardOption w, bool isAr) =>
			w.Code + " — " + (isAr ? w.Name : (string.IsNullOrWhiteSpace(w.NameEn) ? w.Name : w.NameEn!));

		internal static AskText ShiftText(string shift) => shift switch
		{
			HospitalShift.Day => AskText.Of("وردية الصباح", "the day shift"),
			HospitalShift.Evening => AskText.Of("وردية المساء", "the evening shift"),
			HospitalShift.Night => AskText.Of("وردية الليل", "the night shift"),
			_ => AskText.Of(shift, shift),
		};

		/// <summary>The ward the sentence names, or the one the screen would have opened on.</summary>
		/// <remarks>
		/// The SAME default as the controller: the first ward. A sentence that names no ward is
		/// about the ward in front of the person, and guessing a different one would answer a
		/// question nobody asked with numbers from a floor they are not standing on.
		/// </remarks>
		internal static HospitalWardOption? Pick(IReadOnlyList<HospitalWardOption> wards, string? question)
		{
			if (wards.Count == 0) return null;
			if (!string.IsNullOrWhiteSpace(question))
			{
				var said = ArabicLexicon.Said(question);
				foreach (var w in wards)
					if (ArabicText.SaysCode(question, w.Code)
						|| ArabicLexicon.Weigh(said, w.Name) > 0
						|| (!string.IsNullOrWhiteSpace(w.NameEn) && ArabicLexicon.Weigh(said, w.NameEn!) > 0))
						return w;
			}
			return wards[0];
		}

		/// Every dose on the board that is late, newest trouble last — with the patient it belongs to.
		internal static List<(HospitalWardPatient P, HospitalMarLine L, HospitalMarDose D)> Overdue(HospitalNursingBoard b) =>
			b.Patients
				.SelectMany(p => p.Lines.SelectMany(l => l.Doses
					.Where(d => d.Entry == null && d.State == HospitalNursingRules.Overdue)
					.Select(d => (P: p, L: l, D: d))))
				.OrderBy(x => x.D.DueAt)
				.ToList();

		internal static List<(HospitalWardPatient P, HospitalMarLine L, HospitalMarDose D)> DueNow(HospitalNursingBoard b) =>
			b.Patients
				.SelectMany(p => p.Lines.SelectMany(l => l.Doses
					.Where(d => d.Entry == null && d.State == HospitalNursingRules.Due)
					.Select(d => (P: p, L: l, D: d))))
				.OrderBy(x => x.D.DueAt)
				.ToList();

		/// SQL-129: verbal and telephone orders the prescribing doctor has not signed yet, oldest first.
		internal static List<(HospitalWardPatient P, HospitalMedOrder O)> UnsignedVerbal(HospitalNursingBoard b) =>
			b.Patients
				.SelectMany(p => p.Lines.Select(l => l.Order).Where(o => o.OrderMode != null && o.SignedAt == null).Select(o => (P: p, O: o)))
				.OrderBy(x => x.O.CreatedAt)
				.ToList();

		private static string Who(HospitalNursingBoard b, int? employeeId) =>
			employeeId is int id && b.People.TryGetValue(id, out var n) ? n : "—";

		internal static List<(HospitalWardPatient P, HospitalNursingTask T)> OpenTasks(HospitalNursingBoard b, DateTime nowUtc) =>
			b.Patients
				.SelectMany(p => p.Tasks.Where(t => t.DoneAt == null).Select(t => (P: p, T: t)))
				.OrderBy(x => x.T.DueAt)
				.ToList();

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var wards = await svc.WardsAsync(ctx, ct);
			var ward = Pick(wards, null);
			if (ward == null)
				return PageReport.Refuse(AskRefusal.NotUnderstood,
					AskText.Of("لا توجد أجنحة معرَّفة بعد.", "No wards are set up yet."));

			var board = await svc.BoardAsync(ctx, ward.Id, now, ct);
			if (board == null)
				return PageReport.Refuse(AskRefusal.NotUnderstood,
					AskText.Of("لا يمكن قراءة لوح هذا الجناح.", "This ward's board could not be read."));

			var overdue = Overdue(board);
			var due = DueNow(board);
			var tasks = OpenTasks(board, now);
			var lateTasks = tasks.Where(x => x.T.DueAt <= now).ToList();
			var allergic = board.Patients.Where(p => !string.IsNullOrWhiteSpace(p.Allergies)).ToList();
			var unsigned = UnsignedVerbal(board);   // SQL-129
			var lateSign = unsigned.Where(x => HospitalVerbalOrderRules.SignLate(x.O, board.VerbalSignHours, now)).ToList();
			var toAccept = board.Patients.Where(p => p.HandoverIn != null && p.HandoverIn.AcceptedAt == null).ToList();   // SQL-131
			var unstableIn = toAccept.Where(p => p.HandoverIn!.Severity == HospitalHandoverSeverity.Unstable).ToList();

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("patients", AskText.Of("مرضى الجناح", "Patients in the ward"), N(board.Patients.Count)),
				new("overdue", AskText.Of("جرعات متأخرة", "Doses overdue"), N(overdue.Count), overdue.Count > 0),
				new("dueNow", AskText.Of("جرعات مستحقة الآن", "Doses due now"), N(due.Count), due.Count > 0),
				new("tasks", AskText.Of("مهام مفتوحة", "Open tasks"), N(tasks.Count), lateTasks.Count > 0),
				new("lateTasks", AskText.Of("مهام فات موعدها", "Tasks past due"), N(lateTasks.Count), lateTasks.Count > 0),
				new("allergies", AskText.Of("مرضى لديهم حساسية", "Patients with allergies"), N(allergic.Count), allergic.Count > 0),
				new("handoverToAccept", AskText.Of("تسليمات مرضى لم تُستلم بعد", "Patient handovers not yet accepted"), N(toAccept.Count), unstableIn.Count > 0),
				new("verbalUnsigned", AskText.Of("أوامر شفهية تنتظر توقيع الطبيب", "Verbal orders awaiting the doctor's signature"), N(unsigned.Count), lateSign.Count > 0),
				// SQL-135: whether a late dose is given with its reason here, and after how many minutes
				new("lateDoseReason", AskText.Of("سبب الجرعة المتأخرة", "Reason for a late dose"),
					board.LateReasonMinutes is int lm ? (isAr ? $"مطلوب بعد {N(lm)} دقيقة من موعدها" : $"required {N(lm)} minutes past its time") : (isAr ? "غير مطلوب" : "not required")),
				new("shift", AskText.Of("الوردية", "Shift"), isAr ? ShiftText(board.Shift).Ar : ShiftText(board.Shift).En),
				new("handover", AskText.Of("تسليم الوردية", "Shift handover"),
					board.Handover == null || string.IsNullOrWhiteSpace(board.Handover.Note)
						? (isAr ? "لم يُكتب" : "not written")
						: (isAr ? "مكتوب" : "written"),
					board.Handover == null || string.IsNullOrWhiteSpace(board.Handover.Note)),
			};

			var findings = new List<PageFinding>();
			foreach (var x in overdue.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"جرعة متأخرة: {x.L.Order.Drug} لـ{x.P.Name} (سرير {x.P.Bed}) — كانت مستحقة منذ {PageSay.Wait(Late(x.D.DueAt, now)).Ar}.",
					$"Overdue dose: {x.L.Order.Drug} for {NameEn(x.P)} (bed {x.P.Bed}) — due {PageSay.Wait(Late(x.D.DueAt, now)).En} ago.")));
			if (overdue.Count > 3)
				findings.Add(new PageFinding(AskText.Of(
					$"وجرعات متأخرة أخرى: {PageSay.Ar(overdue.Count - 3, Doses)}.",
					$"And more overdue doses: {PageSay.En(overdue.Count - 3, "dose", "doses")}.")));
			if (lateTasks.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"فات موعدها: {PageSay.Ar(lateTasks.Count, Tasks)}؛ أقدمها «{lateTasks[0].T.Title}» لـ{lateTasks[0].P.Name}.",
					$"Past due: {PageSay.En(lateTasks.Count, "task", "tasks")}; the oldest is “{lateTasks[0].T.Title}” for {NameEn(lateTasks[0].P)}.")));
			if (unstableIn.Count > 0)
			{
				string more = (unstableIn.Count - 1).ToString(CultureInfo.InvariantCulture);
				string moreAr = unstableIn.Count > 1 ? "، ومعه " + more + " آخرون." : ".", moreEn = unstableIn.Count > 1 ? ", and " + more + " more." : ".";
				findings.Add(new PageFinding(AskText.Of(
					$"مريض غير مستقر لم يُستلم تسليمه: {unstableIn[0].Name} (سرير {unstableIn[0].Bed})" + moreAr,
					$"An unstable patient whose handover is not accepted yet: {NameEn(unstableIn[0])} (bed {unstableIn[0].Bed})" + moreEn)));
			}
			if (lateSign.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"أوامر شفهية فات موعد توقيعها: {lateSign.Count.ToString(CultureInfo.InvariantCulture)}؛ أقدمها {lateSign[0].O.Drug} لـ{lateSign[0].P.Name}، وعلى الطبيب {Who(board, lateSign[0].O.OrderedByEmployeeId)} أن يوقّعه.",
					$"Verbal orders past their signing time: {lateSign.Count.ToString(CultureInfo.InvariantCulture)}; the oldest is {lateSign[0].O.Drug} for {NameEn(lateSign[0].P)}, to be signed by Dr {Who(board, lateSign[0].O.OrderedByEmployeeId)}.")));
			if (board.Handover == null || string.IsNullOrWhiteSpace(board.Handover.Note))
				findings.Add(new PageFinding(AskText.Of(
					$"لم يُكتب تسليم {ShiftText(board.Shift).Ar} بعد.",
					$"The handover note for {ShiftText(board.Shift).En} has not been written yet.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"الجناح منضبط: لا جرعة متأخرة ولا مهمة فات موعدها.",
					"The ward is clear: no overdue dose and no task past due."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"{WardName(ward, true)}: {PageSay.Ar(board.Patients.Count, PageSay.Patients)}"
						+ (overdue.Count > 0 ? $"، و{PageSay.Ar(overdue.Count, Doses)} متأخرة" : "، ولا جرعة متأخرة")
						+ (due.Count > 0 ? $"، و{PageSay.Ar(due.Count, Doses)} مستحقة هذه الساعة." : "."),
					$"{WardName(ward, false)}: {PageSay.En(board.Patients.Count, "patient", "patients")}"
						+ (overdue.Count > 0 ? $", {PageSay.En(overdue.Count, "dose", "doses")} overdue" : ", nothing overdue")
						+ (due.Count > 0 ? $", {PageSay.En(due.Count, "dose", "doses")} due this hour." : ".")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalMedOrders", "HospitalMarEntries", "HospitalNursingTasks", "HospitalAdmissions" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			if (AskVocabulary.Of(AskVocabulary.NeedsAttention).Any(p => ArabicLexicon.Weigh(said, p) > 0))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء متأخر الآن.", "Nothing is late right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// sg115: the mothers' milk kept on the unit - the soonest use-by first, a bag past it said as one to discard
			if (AskVocabulary.Of(AskVocabulary.WardMilk).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return await MilkAnswerAsync(ctx, isAr, ct);

			bool asksDoses = AskVocabulary.Of(AskVocabulary.WardDoses).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksTasks = AskVocabulary.Of(AskVocabulary.WardTasks).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksWard = AskVocabulary.Of(AskVocabulary.WardPatients).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksDoses && !asksTasks && !asksWard) return null;

			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var wards = await svc.WardsAsync(ctx, ct);
			var ward = Pick(wards, question);
			if (ward == null) return null;
			var board = await svc.BoardAsync(ctx, ward.Id, now, ct);
			if (board == null) return null;

			if (asksTasks) return TaskRows(board, ward, now, isAr);
			if (asksDoses) return DoseRows(board, ward, now, isAr);
			return PatientRows(board, ward, now, isAr);
		}

		/// sg115: the bags of mothers' milk kept on the unit. Past its use-by comes first and says discard; then the hours left.
		private async Task<PageAnswer?> MilkAnswerAsync(CrossBuy.Models.Platform.BusinessContext ctx, bool isAr, CancellationToken ct)
		{
			var now = DateTime.UtcNow;
			var unit = await ActivatorUtilities.CreateInstance<HospitalMilkService>(_sp).UnitAsync(ctx, now, ct);
			if (unit == null) return null;
			int past = unit.Kept.Count(k => k.Past), soon = unit.Kept.Count(k => !k.Past && k.HoursLeft <= 12);
			string When(DateTime d) => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			string StorageAr(string s) => s == HospitalMilkStorage.Frozen ? "مجمّد" : s == HospitalMilkStorage.Thawed ? "مُذاب" : "مبرّد";
			string StorageEn(string s) => s == HospitalMilkStorage.Frozen ? "frozen" : s == HospitalMilkStorage.Thawed ? "thawed" : "in the fridge";
			var facts = unit.Kept.Take(10).Select(k => isAr
				? $"{k.BagNo} — {k.Baby} ({k.BabyMrn}): {StorageAr(k.Storage)}، " + (k.Past ? $"انتهت صلاحيته {When(k.UseBy)}: يُتلف." : $"يُستعمل قبل {When(k.UseBy)}.")
				: $"{k.BagNo} — {(string.IsNullOrWhiteSpace(k.BabyEn) ? k.Baby : k.BabyEn)} ({k.BabyMrn}): {StorageEn(k.Storage)}, " + (k.Past ? $"past its use-by {When(k.UseBy)}: discard it." : $"use by {When(k.UseBy)}.")).ToList();
			if (unit.Overrides > 0)
				facts.Add(isAr ? $"رضعات بلا مسح في آخر {HospitalMilkRules.OverrideDays} أيام: {unit.Overrides}." : $"Feeds without the scan in the last {HospitalMilkRules.OverrideDays} days: {unit.Overrides}.");
			return new PageAnswer
			{
				Answered = true,
				Spoken = unit.Kept.Count == 0
					? AskText.Of("لا يوجد كيس حليب أم محفوظ الآن.", "No bag of mothers' milk is kept right now.")
					: AskText.Of($"أكياس حليب الأم المحفوظة: {unit.Kept.Count}؛ انتهت صلاحيتها: {past}؛ تنتهي خلال 12 ساعة: {soon}.",
						$"Bags of mothers' milk kept: {unit.Kept.Count}; past their use-by: {past}; expiring within 12 hours: {soon}."),
				Facts = facts,
			};
		}

		private static PageAnswer DoseRows(HospitalNursingBoard board, HospitalWardOption ward, DateTime now, bool isAr)
		{
			var overdue = Overdue(board);
			var due = DueNow(board);
			// LATE FIRST, ALWAYS. A list that mixes them is a list somebody has to sort in their head
			// while holding a drug trolley.
			var rows = overdue.Concat(due).Take(25).Select(x => new PagePerson(
				Name: isAr ? x.P.Name : NameEn(x.P),
				Detail: string.Join(" · ", new[]
				{
					x.L.Order.Drug,
					x.L.Order.Dose,
					isAr ? $"سرير {x.P.Bed}" : $"bed {x.P.Bed}",
					x.D.State == HospitalNursingRules.Overdue
						? (isAr ? $"متأخرة {PageSay.Wait(Late(x.D.DueAt, now)).Ar}" : $"overdue by {PageSay.Wait(Late(x.D.DueAt, now)).En}")
						: (isAr ? "مستحقة الآن" : "due now"),
					string.IsNullOrWhiteSpace(x.P.Allergies) ? null : (isAr ? $"حساسية: {x.P.Allergies}" : $"allergies: {x.P.Allergies}"),
				}.Where(s => !string.IsNullOrWhiteSpace(s))),
				Photo: x.P.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(x.P.Name),
				Url: "/Hospital/Nursing?ward=" + ward.Id.ToString(CultureInfo.InvariantCulture))).ToList();

			var facts = new List<string>();
			if (overdue.Count > 0)
			{
				var worst = overdue[0];
				facts.Add(isAr
					? $"أكثرها تأخرًا: {worst.L.Order.Drug} لـ{worst.P.Name} (سرير {worst.P.Bed}) منذ {PageSay.Wait(Late(worst.D.DueAt, now)).Ar}."
					: $"The latest: {worst.L.Order.Drug} for {NameEn(worst.P)} (bed {worst.P.Bed}), {PageSay.Wait(Late(worst.D.DueAt, now)).En} ago.");
			}
			if (due.Count > 0)
				facts.Add(isAr
					? $"مستحقة هذه الساعة: {PageSay.Ar(due.Count, Doses)}."
					: $"Due this hour: {PageSay.En(due.Count, "dose", "doses")}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = rows.Count == 0
					? AskText.Of("لا جرعة متأخرة ولا مستحقة الآن.", "No dose is overdue or due right now.")
					: AskText.Of(
						$"متأخرة {PageSay.Ar(overdue.Count, Doses)}، ومستحقة الآن {PageSay.Ar(due.Count, Doses)}.",
						$"{PageSay.En(overdue.Count, "dose", "doses")} overdue, {PageSay.En(due.Count, "dose", "doses")} due now."),
				Notes = AskText.Of(
					"تسجيل الجرعة يتم على السرير بمسح السوار والعبوة — لا يُسجَّل من هنا.",
					"A dose is recorded at the bedside by scanning the wristband and the pack — not from here."),
				People = rows,
			};
		}

		private static PageAnswer TaskRows(HospitalNursingBoard board, HospitalWardOption ward, DateTime now, bool isAr)
		{
			var tasks = OpenTasks(board, now);
			var rows = tasks.Take(25).Select(x => new PagePerson(
				Name: isAr ? x.P.Name : NameEn(x.P),
				Detail: string.Join(" · ", new[]
				{
					x.T.Title,
					isAr ? $"سرير {x.P.Bed}" : $"bed {x.P.Bed}",
					x.T.DueAt <= now
						? (isAr ? $"فات موعدها بـ{PageSay.Wait(Late(x.T.DueAt, now)).Ar}" : $"past due by {PageSay.Wait(Late(x.T.DueAt, now)).En}")
						: (isAr ? $"بعد {PageSay.Wait(Late(now, x.T.DueAt)).Ar}" : $"in {PageSay.Wait(Late(now, x.T.DueAt)).En}"),
				}.Where(s => !string.IsNullOrWhiteSpace(s))),
				Photo: x.P.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(x.P.Name),
				Url: "/Hospital/Nursing?ward=" + ward.Id.ToString(CultureInfo.InvariantCulture))).ToList();

			int late = tasks.Count(x => x.T.DueAt <= now);
			var facts = new List<string>();
			if (late > 0)
				facts.Add(isAr ? $"فات موعدها: {PageSay.Ar(late, Tasks)}." : $"Past due: {PageSay.En(late, "task", "tasks")}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = rows.Count == 0
					? AskText.Of("لا مهام مفتوحة في هذا الجناح.", "No open tasks in this ward.")
					: AskText.Of($"مفتوحة: {PageSay.Ar(tasks.Count, Tasks)}.",
						$"{PageSay.En(tasks.Count, "open task", "open tasks")}."),
				People = rows,
			};
		}

		private static PageAnswer PatientRows(HospitalNursingBoard board, HospitalWardOption ward, DateTime now, bool isAr)
		{
			var rows = board.Patients.Take(30).Select(p =>
			{
				int od = p.Lines.SelectMany(l => l.Doses).Count(d => d.Entry == null && d.State == HospitalNursingRules.Overdue);
				int tk = p.Tasks.Count(t => t.DoneAt == null);
				return new PagePerson(
					Name: isAr ? p.Name : NameEn(p),
					Detail: string.Join(" · ", new[]
					{
						isAr ? $"سرير {p.Bed}" : $"bed {p.Bed}",
						p.Mrn,
						od > 0 ? (isAr ? $"متأخرة {PageSay.Ar(od, Doses)}" : $"{PageSay.En(od, "dose", "doses")} overdue") : null,
						tk > 0 ? (isAr ? $"مفتوحة {PageSay.Ar(tk, Tasks)}" : $"{PageSay.En(tk, "task", "tasks")} open") : null,
						string.IsNullOrWhiteSpace(p.Allergies) ? null : (isAr ? $"حساسية: {p.Allergies}" : $"allergies: {p.Allergies}"),
					}.Where(s => !string.IsNullOrWhiteSpace(s))),
					Photo: p.Photo ?? string.Empty,
					Initials: HospitalUi.Initials(p.Name),
					Url: "/Hospital/Nursing?ward=" + ward.Id.ToString(CultureInfo.InvariantCulture));
			}).ToList();

			var facts = new List<string>();
			var allergic = board.Patients.Where(p => !string.IsNullOrWhiteSpace(p.Allergies)).ToList();
			if (allergic.Count > 0)
				facts.Add(isAr
					? $"لديهم حساسية مسجَّلة: {PageSay.Ar(allergic.Count, PageSay.Patients)} — راجعها قبل أي دواء."
					: $"With recorded allergies: {PageSay.En(allergic.Count, "patient", "patients")} — check before any medicine.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = rows.Count == 0
					? AskText.Of($"لا مرضى في {WardName(ward, true)}.", $"No patients in {WardName(ward, false)}.")
					: AskText.Of($"في {WardName(ward, true)}: {PageSay.Ar(board.Patients.Count, PageSay.Patients)}.",
						$"In {WardName(ward, false)}: {PageSay.En(board.Patients.Count, "patient", "patients")}."),
				People = rows,
			};
		}

		private static string NameEn(HospitalWardPatient p) =>
			string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn;

		private static int Late(DateTime fromUtc, DateTime toUtc) =>
			Math.Max(0, (int)(DateTime.SpecifyKind(toUtc, DateTimeKind.Utc) - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);

		internal static readonly PageSay.ArNoun Doses = new("لا جرعات", "جرعة واحدة", "جرعتان", "جرعات", "جرعة");
		internal static readonly PageSay.ArNoun Tasks = new("لا مهام", "مهمة واحدة", "مهمتان", "مهام", "مهمة");
	}
}
