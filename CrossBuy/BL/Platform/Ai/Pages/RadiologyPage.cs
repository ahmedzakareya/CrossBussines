using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE IMAGING DEPARTMENT, READ ALOUD — the bench's twin, and not a copy of it.
	//
	// Radiology moves a patient through the same five-stage pipeline the laboratory moves a tube
	// through, so the assistant has the same shape: a report over the department's own worklist and
	// stats, derived answers computed in C#, acts that call the screen's own buttons.
	//
	// WHAT IS DIFFERENT, AND WHY THE PAGE IS NOT SHARED WITH THE LAB:
	//   · THE ROOMS ARE THE CONSTRAINT. A laboratory's work queues against people; imaging queues
	//     against MACHINES, and a machine in maintenance stops a modality outright. "Three CTs
	//     waiting" means nothing without "and the CT room is down", so the rooms are read and said.
	//   · A CONTRAST ALERT IS A FINDING, NOT A COLUMN. The order carries a flag when the exam uses
	//     contrast and the patient has something that argues against it. The screen shows it per
	//     row; a summary that lists waits and omits it reads as "nothing else here".
	//   · AN EXAM IS NAMED BY ITS MODALITY. «كام أشعة مقطعية؟» is a real question with an exact
	//     answer, and it is not «كام طلب؟».
	// =================================================================================================
	public sealed class RadiologyPage : IPageAi
	{
		public const string PageKey = "hospital.radiology";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public RadiologyPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The same gate as the screen. The acts carry `rad` and `radreport`, where it differs.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الأشعة", "Radiology");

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
		private static readonly Screen Me = Screen.At("Hospital", "Radiology");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.LabCritical, AskVocabulary.RadQueue, AskVocabulary.RadRooms, AskVocabulary.RadMachine };

		internal static HospitalRadiologyService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalRadiologyService>(sp);

		internal static AskText Stage(string status) => status switch
		{
			HospitalRadStatus.Scheduled => AskText.Of("مجدولة، لم يصل المريض", "scheduled, patient not arrived"),
			HospitalRadStatus.Arrived => AskText.Of("وصل المريض وينتظر التصوير", "arrived, waiting to be scanned"),
			HospitalRadStatus.Scanning => AskText.Of("تحت التصوير", "being scanned"),
			HospitalRadStatus.Reporting => AskText.Of("انتهى التصوير وينتظر التقرير", "scanned, awaiting the report"),
			HospitalRadStatus.Signed => AskText.Of("التقرير موقَّع", "reported and signed"),
			_ => AskText.Of(status, status),
		};

		internal static string ExamName(HospitalRadRow r, bool isAr) =>
			isAr ? r.Name : (string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn);

		internal static string PatientName(HospitalRadRow r, bool isAr) =>
			isAr ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn);

		private static int Mins(DateTime fromUtc, DateTime nowUtc) =>
			Math.Max(0, (int)(nowUtc - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var s = await svc.StatsAsync(ctx, DateTime.Today.ToUniversalTime(), ct);
			var work = await svc.WorklistAsync(ctx, null, null, ct);
			var open = work.Where(r => r.Status != HospitalRadStatus.Signed).ToList();
			var rooms = await svc.RoomBoardAsync(ctx, open, ct);

			int stat = open.Count(r => r.Priority == HospitalLabPriority.Stat);
			var contrast = open.Where(r => r.ContrastAlert).ToList();
			var down = rooms.Where(c => c.Room.InMaintenance || !c.Room.IsActive).ToList();
			int todayAll = s.TodayByModality.Values.Sum();
			var priors = await PriorStateAsync(_sp, ctx.CompanyId, now, ct);   // p110: earlier studies from the archive

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("criticals", AskText.Of("نتائج حرجة بلا تبليغ", "Critical, not acknowledged"),
					N(s.OpenCriticals), s.OpenCriticals > 0),
				new("toReport", AskText.Of("تنتظر التقرير", "Awaiting a report"), N(s.AwaitingReport), s.AwaitingReport > 0),
				new("today", AskText.Of("فحوص اليوم", "Exams today"), N(todayAll)),
				new("stat", AskText.Of("عاجلة مفتوحة", "Stat and open"), N(stat), stat > 0),
				new("contrast", AskText.Of("تنبيه صبغة", "Contrast alerts"), N(contrast.Count), contrast.Count > 0),
				new("roomsDown", AskText.Of("غرف متوقفة", "Rooms out of service"), N(down.Count), down.Count > 0),
				new("priorsStuck", AskText.Of("فحوص سابقة لم تُحضَر", "Earlier studies not brought"), N(priors.Failed + priors.Waiting), priors.Failed + priors.Waiting > 0),
			};
			// The pipeline, in the department's own order, so the tiles say where work is stuck.
			foreach (var st in HospitalRadStatus.All)
				figures.Add(new PageFigure("st_" + st, Stage(st), N(work.Count(r => r.Status == st))));

			var findings = new List<PageFinding>();
			if (s.OpenCriticals > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"نتائج حرجة لم يُبلَّغ عنها الطبيب بعد: {PageSay.Ar(s.OpenCriticals, PageSay.Results)} — هذه أول ما يُعمل.",
					$"Critical results not yet acknowledged: {PageSay.En(s.OpenCriticals, "result", "results")} — these come first.")));
			// A STOPPED MACHINE OUTRANKS A LONG QUEUE, because the queue is a consequence of it.
			foreach (var c in down.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"الغرفة {c.Room.Code} ({c.Room.Modality}) متوقفة"
						+ (c.Queue > 0 ? $"، وأمامها {PageSay.Ar(c.Queue, Exams)} في الانتظار." : "."),
					$"Room {c.Room.Code} ({c.Room.Modality}) is out of service"
						+ (c.Queue > 0 ? $", with {PageSay.En(c.Queue, "exam", "exams")} queued on it." : "."))));
			if (contrast.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"عليها تنبيه صبغة يحتاج مراجعة قبل التصوير: {PageSay.Ar(contrast.Count, Exams)}؛ أولها لـ{contrast[0].PatientName}.",
					$"Carrying a contrast alert to review before scanning: {PageSay.En(contrast.Count, "exam", "exams")}; the first is {PatientName(contrast[0], false)}'s.")));
			if (stat > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"عاجل وما زال مفتوحًا: {PageSay.Ar(stat, Exams)}.",
					$"Stat and still open: {PageSay.En(stat, "exam", "exams")}.")));
			if (s.AwaitingReport > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"صُوِّرت وتنتظر التقرير: {PageSay.Ar(s.AwaitingReport, Exams)}؛ الطبيب لا يرى شيئًا قبل التوقيع.",
					$"Scanned and awaiting a report: {PageSay.En(s.AwaitingReport, "exam", "exams")}; the doctor sees nothing until it is signed.")));
			// p110: an earlier study the archive did not send - the staff asked for it and it is not in the file
			if (priors.Failed > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"فحوص سابقة تعذّر إحضارها من أرشيف الصور خلال سبعة أيام: {PageSay.Ar(priors.Failed, Exams)}؛ يُعاد طلبها من بطاقة الأرشيف في الطلب.",
					$"Earlier studies the image archive could not send in the last seven days: {PageSay.En(priors.Failed, "study", "studies")}; ask again from the archive card on the order.")));
			if (priors.Waiting > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"فحوص سابقة تنتظر إعادة المحاولة لأن أرشيف الصور لم يُجب: {PageSay.Ar(priors.Waiting, Exams)}.",
					$"Earlier studies waiting for another try because the image archive did not answer: {PageSay.En(priors.Waiting, "study", "studies")}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"القسم منضبط: لا نتيجة حرجة معلّقة، ولا غرفة متوقفة.",
					"The department is clear: nothing critical pending and no room out of service."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					(s.OpenCriticals > 0 ? $"تنتظر التبليغ: {PageSay.Ar(s.OpenCriticals, PageSay.Results)} حرجة. " : "")
						+ $"اليوم {PageSay.Ar(todayAll, Exams)}، و{PageSay.Ar(s.AwaitingReport, Exams)} تنتظر التقرير.",
					(s.OpenCriticals > 0 ? $"{PageSay.En(s.OpenCriticals, "critical result awaits", "critical results await")} acknowledgement. " : "")
						+ $"{PageSay.En(todayAll, "exam", "exams")} today, {PageSay.En(s.AwaitingReport, "awaiting a report", "awaiting reports")}."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalRadOrders", "HospitalRadRooms", "HospitalPatients", "HospitalRadPriorStudies" },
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
						? AskText.Of("لا شيء يستدعي تدخُّلًا الآن.", "Nothing needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// THE PICTURES (GAP-1/1b). «كم صورة في RAD-000010؟», «كم سلسلة DICOM؟» — answered from the order's
			// own files, grouped the way the order shows them (one tile per DICOM series).
			// p110: EARLIER STUDIES FROM THE IMAGE ARCHIVE - before the pictures, because «أرشيف الصور» says «الصور».
			// Read from what was brought; the archive itself is never asked from here (no record number leaves).
			// p116: WHAT THE MACHINE SAID - before the archive and the pictures: «حفظ صوره» says «صور».
			// p119a: THE ULTRASOUND MACHINE'S MEASUREMENTS - before what the machine said: «قياسات الجهاز» says «الجهاز».
			if (AsksMeasure(question))
				return await MeasureAsync(question, ctx, isAr, ct);

			if (AsksMachine(question))
				return await MachineAsync(question, ctx, isAr, ct);

			if (AsksPriors(question))
				return await PriorsAsync(question, ctx, isAr, ct);

			if (AsksImages(question))
				return await ImagesAsync(question, ctx, isAr, ct);

			bool asksCritical = AskVocabulary.Of(AskVocabulary.LabCritical).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksRooms = AskVocabulary.Of(AskVocabulary.RadRooms).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksQueue = AskVocabulary.Of(AskVocabulary.RadQueue).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksCritical && !asksRooms && !asksQueue) return null;

			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var work = await svc.WorklistAsync(ctx, null, null, ct);
			var open = work.Where(r => r.Status != HospitalRadStatus.Signed).ToList();

			// A CRITICAL FINDING IS ANSWERED EVEN WHEN THERE IS NONE. "Nobody" is the answer somebody
			// worried came here for, and silence is not it.
			if (asksCritical)
			{
				var crit = work.Where(r => r.CriticalOpen).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = crit.Count == 0
						? AskText.Of("لا توجد نتيجة حرجة تنتظر التبليغ.", "No critical result is waiting to be reported.")
						: AskText.Of($"تنتظر التبليغ: {PageSay.Ar(crit.Count, PageSay.Results)} حرجة.",
							$"{PageSay.En(crit.Count, "critical result is", "critical results are")} waiting to be reported."),
					People = crit.Select(r => Row(r, now, isAr)).ToList(),
				};
			}

			// THE MACHINES. A queue nobody can clear because the room is down is a different problem
			// from a queue nobody has got to yet, and the two are told apart here.
			if (asksRooms)
			{
				var rooms = await svc.RoomBoardAsync(ctx, open, ct);
				var people = rooms.Select(c => new PagePerson(
					Name: c.Room.Code + " · " + c.Room.Modality,
					Detail: string.Join(" · ", new[]
					{
						isAr ? c.Room.Name : (string.IsNullOrWhiteSpace(c.Room.NameEn) ? c.Room.Name : c.Room.NameEn),
						c.Room.InMaintenance || !c.Room.IsActive
							? (isAr ? "متوقفة" : "out of service")
							: (isAr ? "تعمل" : "working"),
						c.Current != null
							? (isAr ? $"تصوّر الآن: {c.Current.PatientName}" : $"scanning: {PatientName(c.Current, false)}")
							: (isAr ? "فارغة الآن" : "free now"),
						c.Queue > 0 ? (isAr ? $"في الانتظار {PageSay.Ar(c.Queue, Exams)}" : $"{PageSay.En(c.Queue, "exam", "exams")} queued") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: string.Empty,
					Initials: c.Room.Code.Length >= 2 ? c.Room.Code[..2] : c.Room.Code,
					Url: "/Hospital/Radiology")).ToList();

				var facts = new List<string>();
				var busiest = rooms.OrderByDescending(c => c.Queue).FirstOrDefault();
				if (busiest != null && busiest.Queue > 0)
					facts.Add(isAr
						? $"أطول طابور على الغرفة {busiest.Room.Code}: {PageSay.Ar(busiest.Queue, Exams)}."
						: $"Longest queue is on room {busiest.Room.Code}: {PageSay.En(busiest.Queue, "exam", "exams")}.");
				var free = rooms.FirstOrDefault(c => !c.Room.InMaintenance && c.Room.IsActive && c.Current == null && c.Queue == 0);
				if (free != null)
					facts.Add(isAr ? $"فارغة الآن: الغرفة {free.Room.Code}." : $"Free right now: room {free.Room.Code}.");

				return new PageAnswer
				{
					Answered = true,
					Facts = facts,
					Spoken = people.Count == 0
						? AskText.Of("لا توجد غرف أشعة معرَّفة.", "No radiology rooms are set up.")
						: AskText.Of($"غرف القسم: {PageSay.Ar(people.Count, Rooms)}.",
							$"{PageSay.En(people.Count, "room", "rooms")} in the department."),
					People = people,
				};
			}

			// THE WORKLIST, narrowed to a modality when the sentence names one. «كام أشعة مقطعية»
			// is a different question from «كام طلب», and answering the second is not answering it.
			var modality = ModalityIn(said, open);
			var rows = modality == null ? open
				: open.Where(r => string.Equals(r.Modality, modality, StringComparison.OrdinalIgnoreCase)).ToList();

			var oldest = rows.OrderBy(r => r.OrderedAt).FirstOrDefault();
			var fs = new List<string>();
			if (oldest != null)
				fs.Add(isAr
					? $"أقدم طلب مفتوح: {oldest.PatientName} — {ExamName(oldest, true)} ({oldest.AccessionNo}) منذ {PageSay.Wait(Mins(oldest.OrderedAt, now)).Ar}، حالته {Stage(oldest.Status).Ar}."
					: $"Oldest open exam: {PatientName(oldest, false)} — {ExamName(oldest, false)} ({oldest.AccessionNo}), {PageSay.Wait(Mins(oldest.OrderedAt, now)).En} ago, {Stage(oldest.Status).En}.");
			foreach (var st in HospitalRadStatus.All.Where(x => x != HospitalRadStatus.Signed))
			{
				int n = rows.Count(r => r.Status == st);
				if (n > 0) fs.Add(isAr
					? $"في حالة «{Stage(st).Ar}»: {PageSay.Ar(n, Exams)}."
					: $"{PageSay.En(n, "exam is", "exams are")} {Stage(st).En}.");
			}

			return new PageAnswer
			{
				Answered = true,
				Facts = fs,
				Spoken = rows.Count == 0
					? (modality == null
						? AskText.Of("لا توجد فحوص مفتوحة في القسم.", "No open exams in the department.")
						: AskText.Of($"لا توجد فحوص {modality} مفتوحة.", $"No open {modality} exams."))
					: (modality == null
						? AskText.Of($"مفتوح في الأشعة: {PageSay.Ar(rows.Count, Exams)}.",
							$"{PageSay.En(rows.Count, "open exam", "open exams")} in radiology.")
						: AskText.Of($"مفتوح من {modality}: {PageSay.Ar(rows.Count, Exams)}.",
							$"{PageSay.En(rows.Count, "open", "open")} {modality} {(rows.Count == 1 ? "exam" : "exams")}.")),
				Notes = AskText.Of(
					"هذه قائمة عمل القسم. الصور والتقرير يُفتحان من الطلب نفسه بصلاحيته.",
					"This is the department's worklist. The images and the report open from the order itself, under its own permission."),
				People = rows.Take(25).Select(r => Row(r, now, isAr)).ToList(),
			};
		}

		// ---- p110: the earlier studies brought from the image archive ----------------------------------

		/// Where an assistant read of a patient's file is said to happen, in the access log's Screen column.
		public const string AssistantScreen = HospitalAccessTrailRules.AssistantPrefix + PageKey;

		private static readonly HashSet<string> ArchiveWords = new(StringComparer.Ordinal) { "ارشيف", "الارشيف", "pacs", "archive" };
		private static readonly HashSet<string> EarlierWords = new(StringComparer.Ordinal) { "سابق", "سابقه", "السابق", "السابقه", "earlier", "prior", "priors", "previous" };
		private static readonly HashSet<string> StudyWords = new(StringComparer.Ordinal)
		{
			"فحص", "فحوص", "الفحص", "الفحوص", "دراسه", "دراسات", "الدراسه", "الدراسات", "study", "studies", "exam", "exams", "priors",
		};

		private static bool Has(IEnumerable<string> words, HashSet<string> set) => words.Any(w =>
			set.Contains(w) || (w.Length > 3 && (w[0] is 'ب' or 'و' or 'ل' or 'ف') && (set.Contains(w[1..]) || (w.StartsWith("لل") && set.Contains("ال" + w[2..])))));

		/// <summary>Does the sentence ask about earlier studies from the image archive? Exposed for the tests.</summary>
		/// The archive named is enough; «سابق» alone is not (the previous patient, the previous step) - it needs a study word.
		public static bool AsksPriors(string? question)
		{
			var words = ArabicText.Words(question).Select(w => w.ToLowerInvariant()).ToList();
			return Has(words, ArchiveWords) || (Has(words, EarlierWords) && Has(words, StudyWords));
		}

		// ---- p116: WHAT THE MACHINE SAID about an exam - its reports (MPPS) and its question whether its pictures are
		// kept (Storage Commitment). The radiology permission, as the order's cards; one named order also opens its
		// patient's file through the same gate as the order screen (HospitalRecord), logged as the assistant's read.

		private static readonly HashSet<string> MachineWords = new(StringComparer.Ordinal) { "جهاز", "الجهاز", "اجهزه", "الاجهزه", "machine", "machines", "modality", "device" };
		private static readonly HashSet<string> MachineTalkWords = new(StringComparer.Ordinal)
		{
			"ابلغ", "بلغ", "بلاغ", "البلاغ", "بلاغات", "البلاغات", "حفظ", "حفظت", "تاكيد", "اكد", "يحفظ",
			"reported", "report", "reports", "kept", "keep", "confirm", "confirmed",
		};
		private static readonly HashSet<string> MachineAloneWords = new(StringComparer.Ordinal) { "mpps", "commitment" };

		/// <summary>Does the sentence ask what the imaging machine reported or whether its pictures are kept? Exposed for the tests.</summary>
		/// The machine named with what it said («أبلغ», «حفظ», «تأكيد»), or MPPS / commitment by name; the machine alone
		/// («غرفة الجهاز») is not enough.
		public static bool AsksMachine(string? question)
		{
			var words = ArabicText.Words(question).Select(w => w.ToLowerInvariant()).ToList();
			return Has(words, MachineAloneWords) || (Has(words, MachineWords) && Has(words, MachineTalkWords));
		}

		public static readonly PageSay.ArNoun Reports = new("لا بلاغات", "بلاغ واحد", "بلاغان", "بلاغات", "بلاغًا");
		public static readonly PageSay.ArNoun Questions = new("لا أسئلة", "سؤال واحد", "سؤالان", "أسئلة", "سؤالًا");
		/// after «عن» or «حفظ»: the dual is genitive
		public static readonly PageSay.ArNoun PicturesOf = new("أي صورة", "صورة واحدة", "صورتين", "صور", "صورةً");
		public static readonly PageSay.ArNoun Answers = new("لا ردود", "رد واحد", "ردان", "ردود", "ردًّا");

		private static string Clock(DateTime? utc) => utc is DateTime t
			? "\u2066" + HospitalNursingService.UtcToWard(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToString("HH:mm", CultureInfo.InvariantCulture) + "\u2069" : "—";

		private static AskText StepState(string st) => st switch
		{
			HospitalRadMppsState.InProgress => AskText.Of("جارٍ", "in progress"),
			HospitalRadMppsState.Completed => AskText.Of("اكتمل", "completed"),
			HospitalRadMppsState.Discontinued => AskText.Of("أُوقف", "stopped"),
			HospitalRadMppsState.Refused => AskText.Of("رُفض البلاغ", "report refused"),
			_ => AskText.Of(st, st),
		};

		/// p116b: the order's one-sentence summary. It said «والرد أُرسل الرد» and "answer answered" (the state's own
		/// words after «الرد»/"answer"), and «بلاغات الجهاز لا بلاغات»; each state now has its own clause.
		public static AskText MachineSummary(string no, int steps, int asks, int? lastKept, int lastAsked, string? lastState)
		{
			var ar = $"الطلب ⁦{no}⁩: " + (steps == 0 ? "لم يصل من الجهاز بلاغ عن الفحص" : $"ورد من الجهاز {PageSay.Ar(steps, Reports)} عن الفحص")
				+ (asks == 0 ? "، ولم يسأل عن حفظ الصور" : $"، وورد منه {PageSay.Ar(asks, Questions)} عن حفظ الصور");
			var en = $"{no}: the machine " + (steps == 0 ? "sent no report" : $"sent {PageSay.En(steps, "report", "reports")}")
				+ (asks == 0 ? " and never asked whether its pictures are kept" : $" and asked {(asks == 1 ? "once" : asks == 2 ? "twice" : asks + " times")} whether its pictures are kept");
			if (lastKept is int k)
			{
				ar += $"؛ وفي آخر سؤال أكّد النظام حفظ ⁦{k}⁩ من ⁦{lastAsked}⁩" + lastState switch
				{
					HospitalRadCommitState.Sent => "، ووصل الرد إلى الجهاز",
					HospitalRadCommitState.Queued => "، والرد ينتظر الإرسال",
					HospitalRadCommitState.Unreachable => "، ولم يصل الرد إلى الجهاز",
					HospitalRadCommitState.Refused => "، ورُفض الطلب",
					_ => "",
				};
				en += $"; in the latest question the system confirmed keeping {k} of {lastAsked}" + lastState switch
				{
					HospitalRadCommitState.Sent => ", and the answer reached the machine",
					HospitalRadCommitState.Queued => ", and the answer is waiting to be sent",
					HospitalRadCommitState.Unreachable => ", and the answer did not reach the machine",
					HospitalRadCommitState.Refused => ", and the request was refused",
					_ => "",
				};
			}
			return AskText.Of(ar + ".", en + ".");
		}

		private static AskText AnswerState(string st) => st switch
		{
			HospitalRadCommitState.Queued => AskText.Of("في انتظار الرد", "waiting to answer"),
			HospitalRadCommitState.Sent => AskText.Of("أُرسل الرد", "answered"),
			HospitalRadCommitState.Unreachable => AskText.Of("لم يصل الرد", "not delivered"),
			HospitalRadCommitState.Refused => AskText.Of("رُفض الطلب", "refused"),
			_ => AskText.Of(st, st),
		};

		/// Why an answer did not arrive, in the reader's language; a machine's own status is a code, never translated.
		private static AskText AnswerWhy(string refusal)
		{
			var (key, arg) = HospitalDicomCommitRules.Shown(refusal);
			return key switch
			{
				HospitalDicomCommitRules.Unreachable => AskText.Of("تعذّر الوصول إلى الجهاز", "the machine could not be reached"),
				HospitalDicomCommitRules.NoAddress => AskText.Of("لا عنوان مسجَّل لهذا الجهاز لاستلام الرد", "no address is configured for the machine to hear the answer"),
				HospitalDicomCommitRules.Declined => AskText.Of($"رفض الجهاز الرد (⁦{arg}⁩)", $"the machine refused the answer ({arg})"),
				HospitalDicomCommitRules.TooMany => AskText.Of("أكثر من 500 صورة في طلب واحد", "more than 500 pictures in one request"),
				_ => AskText.Of("انظر بطاقة الطلب", "see the order's card"),
			};
		}

		private async Task<PageAnswer> MachineAsync(string question, CrossBuy.Models.Platform.BusinessContext ctx, bool isAr, CancellationToken ct)
		{
			var how = AskText.Of(
				"التفاصيل في الطلب: بطاقة «ما أبلغ به جهاز الأشعة» وبطاقة «طلب الجهاز تأكيد حفظ صوره». والرد الذي لم يصل يُعاد من البطاقة بزر «أعد الإبلاغ».",
				"The details are on the order: the «Reported by the imaging machine» card and the «The machine asked to confirm its pictures are kept» card. An answer that was not delivered is sent again from the card with «Send the answer again».");
			// the same permission as the cards on the order
			if (!await _sp.GetRequiredService<CrossBuy.BL.IHospitalAccessService>().CanAsync(ctx, CrossBuy.BL.HospitalActions.Rad, null, ct))
				return AccSay.Say(AskText.Of("ما يُبلغ به جهاز الأشعة يحتاج صلاحية الأشعة.", "What the imaging machine reports needs the radiology permission."));
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			int co = ctx.CompanyId;

			// ONE ORDER, NAMED
			if (await OrderNamedAsync(_sp, ctx, question, ct) is var (id, no, _))
			{
				int patientId = await db.HospitalRadOrders.AsNoTracking().Where(r => r.ID == id && r.CompanyId == co).Select(r => r.PatientId).FirstAsync(ct);
				// the order screen's own gate (HospitalRecord): a file that does not open is refused and the refusal logged
				if (!await CrossBuy.BL.Reporting.HospitalDocumentGate.OpensAsync(_sp, db, ctx, patientId, ct))
				{
					await HospitalAccessTrail.RefusedAsync(db, co, ctx.EmployeeId, patientId, HospitalRecordKind.RadOrder, id, AssistantScreen, DateTime.UtcNow, ct);
					return AccSay.Say(AskText.Of($"ملف مريض الطلب ⁦{no}⁩ مقيَّد، ولا يُقرأ من هنا.", $"The file of the patient of {no} is restricted and is not read from here."));
				}
				// a patient's exam is read: the same line the order screen writes, marked as read through the assistant
				await HospitalAccessTrail.ReadAsync(db, co, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen);
				var steps = await db.Set<HospitalRadPerformedStep>().AsNoTracking().Where(x => x.CompanyId == co && x.RadOrderId == id).OrderBy(x => x.ID).ToListAsync(ct);
				var asks = await db.Set<HospitalRadCommitRequest>().AsNoTracking().Where(x => x.CompanyId == co && x.RadOrderId == id).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ID).Take(20).ToListAsync(ct);
				int arrived = await db.Set<HospitalRadImage>().AsNoTracking().CountAsync(x => x.CompanyId == co && x.RadOrderId == id && x.PriorStudyId == null && x.DicomSopInstanceUid != null, ct);
				var facts = new List<string>();
				foreach (var s in steps)
					facts.Add("• " + s.CallingAe + " — " + (isAr
						? $"بلاغ: {StepState(s.State).Ar}، البدء {Clock(s.StartedAt)}" + (s.EndedAt != null ? $"، الانتهاء {Clock(s.EndedAt)}" : "") + (s.ImageCount is int n ? $"، ذكر الجهاز {PageSay.Ar(n, PicturesOf)} ووصل على الطلب ⁦{arrived}⁩" : "")
						: $"report: {StepState(s.State).En}, started {Clock(s.StartedAt)}" + (s.EndedAt != null ? $", ended {Clock(s.EndedAt)}" : "") + (s.ImageCount is int m ? $", the machine reported {PageSay.En(m, "picture", "pictures")} and {arrived} arrived on the order" : "")));
				foreach (var q in asks)
					facts.Add("• " + q.CallingAe + " — " + (isAr
						? $"سؤال عن حفظ {PageSay.Ar(q.RequestedCount, PicturesOf)} ({Clock(q.CreatedAt)}): {AnswerState(q.State).Ar}" + (q.CommittedCount is int k ? $"، أكّد النظام حفظ {(k == 0 ? "لا شيء منها" : PageSay.Ar(k, PicturesOf))}" + (q.FailedCount > 0 ? $"، ولم تُحفظ {PageSay.Ar(q.FailedCount.Value, PicturesOf)}" : "") : "") + (q.Refusal != null && q.State != HospitalRadCommitState.Sent ? "، " + AnswerWhy(q.Refusal).Ar : "")
						: $"asked about {PageSay.En(q.RequestedCount, "picture", "pictures")} ({Clock(q.CreatedAt)}): {AnswerState(q.State).En}" + (q.CommittedCount is int j ? $", the system confirmed keeping {j} of {q.RequestedCount}" : "") + (q.Refusal != null && q.State != HospitalRadCommitState.Sent ? ", " + AnswerWhy(q.Refusal).En : "")));
				var last = asks.FirstOrDefault();
				return new PageAnswer
				{
					Answered = true,
					Spoken = steps.Count == 0 && asks.Count == 0
						? AskText.Of($"لم يُبلغ جهاز الأشعة عن الطلب ⁦{no}⁩ بشيء، ولم يسأل عن حفظ صوره.", $"No imaging machine has reported on {no} or asked whether its pictures are kept.")
						: MachineSummary(no, steps.Count, asks.Count, last?.CommittedCount, last?.RequestedCount ?? 0, last?.State),
					Facts = facts,
					Notes = how,
				};
			}

			// THE DEPARTMENT: answers that did not reach their machine. Accession, machine and time only - no patient is named.
			List<HospitalRadCommitRequest> undelivered;
			try
			{
				undelivered = await db.Set<HospitalRadCommitRequest>().AsNoTracking().Where(x => x.CompanyId == co && x.State == HospitalRadCommitState.Unreachable)
					.OrderByDescending(x => x.UpdatedAt).ThenByDescending(x => x.ID).Take(25).ToListAsync(ct);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				return AccSay.Say(AskText.Of("تعذّرت قراءة أسئلة أجهزة الأشعة الآن.", "The imaging machines' questions could not be read just now."));
			}
			var ids = undelivered.Where(x => x.RadOrderId != null).Select(x => x.RadOrderId!.Value).Distinct().ToList();
			var accs = await db.HospitalRadOrders.AsNoTracking().Where(r => r.CompanyId == co && ids.Contains(r.ID)).Select(r => new { r.ID, r.AccessionNo }).ToDictionaryAsync(r => r.ID, r => r.AccessionNo, ct);
			return new PageAnswer
			{
				Answered = true,
				Spoken = undelivered.Count == 0
					? AskText.Of("لا رد عالقًا: كل ما سألت عنه أجهزة الأشعة أُجيب أو ينتظر دوره.", "No answer is stuck: everything the imaging machines asked was answered or is waiting its turn.")
					: AskText.Of($"ردود لم تصل إلى أجهزة الأشعة: {PageSay.Ar(undelivered.Count, Answers)}.", $"Answers that did not reach the imaging machines: {PageSay.En(undelivered.Count, "answer", "answers")}."),
				Facts = undelivered.Select(x => "• " + (x.RadOrderId is int o && accs.TryGetValue(o, out var acc) ? "\u2066" + acc + "\u2069 " : "") + x.CallingAe + " — " + (isAr ? AnswerWhy(x.Refusal ?? "").Ar : AnswerWhy(x.Refusal ?? "").En) + " (" + Clock(x.UpdatedAt) + ")").ToList(),
				Notes = how,
			};
		}

		// ---- p119a: THE ULTRASOUND MACHINE'S MEASUREMENTS of an exam (HospitalRadMeasureReports, p118). One named order: the
		// applied report per fetus, the machine's gestational age beside the age by the pregnancy's dates and the
		// difference (numbers only, as the card), and the reports kept but not applied with their reasons; read through
		// the card's own reader (HospitalRadMeasureService.PanelAsync), under the radiology permission and the order
		// screen's record gate, logged as the assistant's read. The department: the reports kept but not applied, by
		// order, machine and time - no patient is named.

		private static readonly HashSet<string> MeasureWords = new(StringComparer.Ordinal)
		{
			"قياس", "قياسات", "القياسات", "القياس", "قاس", "يقيس",
			"measure", "measured", "measurement", "measurements",
		};
		private static readonly HashSet<string> MeasureContextWords = new(StringComparer.Ordinal)
		{
			"جهاز", "الجهاز", "اجهزه", "الاجهزه", "موجات", "الموجات", "سونار", "السونار", "جنين", "الجنين", "اجنه", "الاجنه",
			"تقرير", "تقارير", "التقرير", "التقارير", "تطبق", "يطبق", "طبقت",
			"machine", "machines", "ultrasound", "fetus", "fetal", "fetuses", "report", "reports", "applied",
		};
		private static readonly HashSet<string> MeasureAloneWords = new(StringComparer.Ordinal) { "bpd", "efw", "biometry" };

		/// <summary>Does the sentence ask what the ultrasound machine measured? Exposed for the tests.</summary>
		/// A measuring word with the machine, the scan, the fetus or the reports («قياسات الجهاز», «قياسات الجنين»,
		/// «تقارير القياسات»), or BPD / EFW / biometry by name; a measuring word alone («قياس الجرعة») is not enough.
		public static bool AsksMeasure(string? question)
		{
			var words = ArabicText.Words(question).Select(w => w.ToLowerInvariant()).ToList();
			return Has(words, MeasureAloneWords) || (Has(words, MeasureWords) && Has(words, MeasureContextWords));
		}

		public static readonly PageSay.ArNoun Fetuses = new("لا أجنة", "جنين واحد", "جنينان", "أجنة", "جنينًا");
		public static readonly PageSay.ArNoun MeasureReports = new("لا تقارير", "تقرير واحد", "تقريران", "تقارير", "تقريرًا");

		/// A kept report's reason in the reader's language, from the same resource the card reads; its numbers isolated.
		private string MeasureWhy(string refusal)
		{
			var t = _sp.GetService<Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.HospitalResources>>();
			var (key, args) = HospitalRadMeasureText.Shown(refusal);
			return t == null ? refusal : t[key, args.Select(a => (object)("\u2066" + a + "\u2069")).ToArray()].Value;
		}

		/// A code inside a sentence, isolated left-to-right so an Arabic answer keeps its order (LRI…PDI).
		public static string Isolated(string code) => "\u2066" + code + "\u2069";

		/// One fetus's line of the report's block, said: «الجنين 1: » then the measures as one isolated left-to-right run,
		/// so «BPD 92.4 mm، … GA 38+1» reads in its own order inside an Arabic answer. The report's text itself stays plain.
		public static string MeasureLine(string line)
		{
			int at = line.IndexOf(": ", StringComparison.Ordinal);
			if (at < 0) return line;
			string head = line[..at];
			int sp = head.IndexOf(' ');
			return (sp < 0 ? head : head[..(sp + 1)] + Isolated(head[(sp + 1)..])) + ": " + Isolated(line[(at + 2)..]);
		}

		private async Task<PageAnswer> MeasureAsync(string question, CrossBuy.Models.Platform.BusinessContext ctx, bool isAr, CancellationToken ct)
		{
			var how = AskText.Of(
				"التفاصيل في الطلب: بطاقة «قياسات الجهاز». ويضيفها كاتب التقرير إلى النتائج بزر «أدرج في التقرير» ما دام التقرير لم يُعتمد.",
				"The details are on the order: the «Machine measurements» card. The report's writer adds them to the findings with «Insert into the report» while the report is not signed.");
			// the same permission as the cards on the order
			if (!await _sp.GetRequiredService<CrossBuy.BL.IHospitalAccessService>().CanAsync(ctx, CrossBuy.BL.HospitalActions.Rad, null, ct))
				return AccSay.Say(AskText.Of("قياسات جهاز الموجات تحتاج صلاحية الأشعة.", "The ultrasound machine's measurements need the radiology permission."));
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			int co = ctx.CompanyId;

			// ONE ORDER, NAMED
			if (await OrderNamedAsync(_sp, ctx, question, ct) is var (id, no, _))
			{
				var order = await db.HospitalRadOrders.AsNoTracking().FirstAsync(r => r.ID == id && r.CompanyId == co, ct);
				int patientId = order.PatientId;
				// the order screen's own gate (HospitalRecord): a file that does not open is refused and the refusal logged
				if (!await CrossBuy.BL.Reporting.HospitalDocumentGate.OpensAsync(_sp, db, ctx, patientId, ct))
				{
					await HospitalAccessTrail.RefusedAsync(db, co, ctx.EmployeeId, patientId, HospitalRecordKind.RadOrder, id, AssistantScreen, DateTime.UtcNow, ct);
					return AccSay.Say(AskText.Of($"ملف مريض الطلب ⁦{no}⁩ مقيَّد، ولا يُقرأ من هنا.", $"The file of the patient of {no} is restricted and is not read from here."));
				}
				if (order.Modality != HospitalRadModality.Ultrasound)
					return AccSay.Say(AskText.Of($"الطلب ⁦{no}⁩ ليس فحص موجات فوق صوتية، والقياسات تأتي من جهاز الموجات.", $"{no} is not an ultrasound exam; the measurements come from the ultrasound machine."));
				// a patient's exam is read: the same line the order screen writes, marked as read through the assistant
				await HospitalAccessTrail.ReadAsync(db, co, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen);
				var panel = await ActivatorUtilities.CreateInstance<HospitalRadMeasureService>(_sp, Svc(_sp)).PanelAsync(ctx, order, "", ct);
				if (!panel.Ready)
					return AccSay.Say(AskText.Of("تعذّرت قراءة قياسات الجهاز الآن.", "The machine's measurements could not be read just now."));
				var facts = new List<string>();
				var a = panel.Applied;
				if (a != null)
					foreach (var line in HospitalRadMeasureText.Block(a.ID, a.CallingAe, a.ReceivedAt.ToLocalTime(), panel.Measures, isAr).Split('\n').Skip(1))
						facts.Add("• " + MeasureLine(line));
				foreach (var k in panel.Kept)
					facts.Add("• " + Isolated(k.CallingAe) + " — " + (isAr ? "حُفظ ولم يُطبَّق" : "kept, not applied") + $" ({Clock(k.ReceivedAt)}): " + MeasureWhy(k.Refusal!));
				var ga = panel.Measures.Where(m => m.Measure == HospitalRadMeasure.Ga).ToList();
				int fetuses = panel.Measures.Select(m => m.Fetus).Distinct().Count();
				string lang = isAr ? "ar" : "en";
				string age = "";
				if (ga.Count == 1 && panel.GaByDates is int gd)
				{
					int byMachine = (int)ga[0].Value;
					age = isAr
						? $"؛ وعمر الحمل عند الجهاز ⁦{HospitalAntenatalRules.Ga(byMachine)}⁩ وبحسب تواريخ الحمل ⁦{HospitalAntenatalRules.Ga(gd)}⁩، والفرق: {HospitalRadMeasureText.Days(byMachine - gd, lang)}"
						: $"; the gestational age by the machine {HospitalAntenatalRules.Ga(byMachine)}, by the pregnancy's dates {HospitalAntenatalRules.Ga(gd)}, the difference: {HospitalRadMeasureText.Days(byMachine - gd, lang)}";
				}
				string kept = panel.Kept.Count == 0 ? "" : isAr ? $"، وحُفظ ولم يُطبَّق: {PageSay.Ar(panel.Kept.Count, MeasureReports)}" : $", and {PageSay.En(panel.Kept.Count, "report", "reports")} kept but not applied";
				string inReport = !panel.Inserted ? "" : isAr ? "، والقياسات مدرجة في التقرير" : ", and the measurements are in the report";
				return new PageAnswer
				{
					Answered = true,
					Spoken = a == null
						? (panel.Kept.Count == 0
							? AskText.Of($"لم يرسل جهاز الموجات قياسات للطلب ⁦{no}⁩.", $"No ultrasound machine has sent measurements for {no}.")
							: AskText.Of($"لم تُطبَّق قياسات للطلب ⁦{no}⁩{kept}.", $"No measurements were applied to {no}{kept}."))
						: AskText.Of($"قياسات الجهاز للطلب ⁦{no}⁩: {PageSay.Ar(fetuses, Fetuses)}{age}{kept}{inReport}.",
							$"The machine's measurements for {no}: {PageSay.En(fetuses, "fetus", "fetuses")}{age}{kept}{inReport}."),
					Facts = facts,
					Notes = how,
				};
			}

			// THE DEPARTMENT: the reports kept but not applied. Accession, machine and time only - no patient is named.
			List<HospitalRadMeasureReport> keptAll;
			try
			{
				keptAll = await db.Set<HospitalRadMeasureReport>().AsNoTracking().Where(x => x.CompanyId == co && !x.Applied && x.Refusal != null)
					.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.ID).Take(25).ToListAsync(ct);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				return AccSay.Say(AskText.Of("تعذّرت قراءة تقارير قياسات الأجهزة الآن.", "The machines' measurement reports could not be read just now."));
			}
			var orderIds = keptAll.Select(x => x.RadOrderId).Distinct().ToList();
			var accNos = await db.HospitalRadOrders.AsNoTracking().Where(r => r.CompanyId == co && orderIds.Contains(r.ID)).Select(r => new { r.ID, r.AccessionNo }).ToDictionaryAsync(r => r.ID, r => r.AccessionNo, ct);
			return new PageAnswer
			{
				Answered = true,
				Spoken = keptAll.Count == 0
					? AskText.Of("لا تقرير قياسات محفوظًا دون تطبيق: كل ما أرسلته أجهزة الموجات طُبِّق.", "No measurement report is kept unapplied: everything the ultrasound machines sent was applied.")
					: AskText.Of($"تقارير قياسات حُفظت ولم تُطبَّق: {PageSay.Ar(keptAll.Count, MeasureReports)}.", $"Measurement reports kept but not applied: {PageSay.En(keptAll.Count, "report", "reports")}."),
				Facts = keptAll.Select(x => "• " + (accNos.TryGetValue(x.RadOrderId, out var acc) ? Isolated(acc) + " " : "") + Isolated(x.CallingAe) + " — " + MeasureWhy(x.Refusal!) + " (" + Clock(x.ReceivedAt) + ")").ToList(),
				Notes = how,
			};
		}

		/// The company's earlier studies that need a hand: failed within seven days, and waiting for another try.
		private static async Task<(int Failed, int Waiting)> PriorStateAsync(IServiceProvider sp, int companyId, DateTime nowUtc, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var since = nowUtc.AddDays(-7);
			try
			{
				var q = db.Set<HospitalRadPriorStudy>().AsNoTracking().Where(x => x.CompanyId == companyId);
				int failed = await q.CountAsync(x => x.Status == HospitalRadPriorStatus.Failed && x.FinishedAt >= since, ct);
				int waiting = await q.CountAsync(x => x.Status == HospitalRadPriorStatus.Requested && x.NextTryAt != null, ct);
				return (failed, waiting);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (0, 0); }   // the slice is not applied here
		}

		/// Text the archive wrote (free text from outside): control and invisible formatting characters out (a bidi override, a
		/// zero-width joiner, a line break meant for a prompt), runs of space made one, and capped. The chat shows facts as text
		/// (textContent), so it is not HTML-encoded here - that would put «&amp;» on the screen.
		public static string FromArchive(string? text, int max)
		{
			if (string.IsNullOrWhiteSpace(text)) return "";
			var sb = new System.Text.StringBuilder(text.Length);
			bool space = false;
			foreach (var ch in text)
			{
				if (char.IsControl(ch) || char.IsWhiteSpace(ch)) { if (!space && sb.Length > 0) { sb.Append(' '); space = true; } continue; }
				if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format) continue;
				sb.Append(ch); space = false;
			}
			var t = sb.ToString().Trim();
			return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
		}

		/// One earlier study, said: its date, kind and description, and where it stands.
		private string PriorLine(HospitalRadPriorStudy s, int pictures, bool isAr, IReadOnlyList<int> retry, int minutes)
		{
			var t = _sp.GetService<Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.HospitalResources>>();
			string date = s.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
			string what = string.Join(" · ", new[] { FromArchive(s.Modalities, 20), FromArchive(s.Description, 60) }.Where(x => x.Length > 0));
			string state = s.Status switch
			{
				HospitalRadPriorStatus.Done => isAr ? $"أُحضر إلى ملف المريض، الصور: {pictures.ToString(CultureInfo.InvariantCulture)}" : $"brought into the patient's file, {PageSay.En(pictures, "picture", "pictures")}",
				HospitalRadPriorStatus.Retrieving => isAr ? $"في الطريق من الأرشيف، وصل {s.Received.ToString(CultureInfo.InvariantCulture)} من {(s.Expected?.ToString(CultureInfo.InvariantCulture) ?? "—")}" : $"on its way from the archive, {s.Received} of {(s.Expected?.ToString(CultureInfo.InvariantCulture) ?? "—")} received",
				HospitalRadPriorStatus.Requested when s.NextTryAt is DateTime at => t == null ? (isAr ? "ينتظر إعادة المحاولة" : "waiting for another try")
					: t[HospitalDicomRetrieveRules.Retrying, "\u2066" + HospitalNursingService.UtcToWard(at).ToString("HH:mm", CultureInfo.InvariantCulture) + "\u2069", s.Attempts + 1, retry.Count + 1].Value,
				HospitalRadPriorStatus.Requested => isAr ? "طُلب، وينتظر الأرشيف" : "asked for, waiting for the archive",
				_ => (isAr ? "تعذّر الإحضار: " : "could not be brought: ") + (s.Error == null ? "—" : t == null ? s.Error : t[s.Error, minutes].Value),
			};
			return $"• \u2066{date}\u2069 — {what} — {state}";
		}

		private async Task<PageAnswer> PriorsAsync(string question, CrossBuy.Models.Platform.BusinessContext ctx, bool isAr, CancellationToken ct)
		{
			var config = _sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>();
			var retry = HospitalDicomRetrieveRules.RetrySchedule(config?[HospitalDicomRetrieveRules.RetryKey]);
			int minutes = HospitalDicomRetrieveRules.Minutes(config?.GetValue<int?>(HospitalDicomQueryRules.Section + ":RetrieveMinutes"));
			var how = AskText.Of(
				"لإحضار فحص سابق: الأشعة ← الطلب ← بطاقة «الفحوص السابقة في أرشيف الصور» ← «اسأل الأرشيف» ثم «أحضِر الفحص». المساعد لا يسأل الأرشيف بنفسه: يقرأ ما أُحضر فقط.",
				"To bring an earlier study: Radiology → the order → the «Earlier studies at the image archive» card → «Ask the archive», then «Bring the study». The assistant never asks the archive itself: it reads only what was brought.");
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();

			// ONE ORDER, NAMED: its patient's earlier studies - they belong to the patient, so every order of theirs shows them.
			if (await OrderNamedAsync(_sp, ctx, question, ct) is var (id, no, _))
			{
				int patientId = await db.HospitalRadOrders.AsNoTracking().Where(r => r.ID == id && r.CompanyId == ctx.CompanyId).Select(r => r.PatientId).FirstAsync(ct);
				// a patient's history is read: the same line the order screen writes, marked as read through the assistant
				await HospitalAccessTrail.ReadAsync(db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen);
				var brought = await ActivatorUtilities.CreateInstance<HospitalRadPriorService>(_sp).OfPatientAsync(ctx, patientId, ct);
				return new PageAnswer
				{
					Answered = true,
					Spoken = brought.Count == 0
						? AskText.Of($"لم يُحضَر من الأرشيف أي فحص سابق لمريض الطلب ⁦{no}⁩.", $"No earlier study has been brought from the archive for the patient of {no}.")
						: AskText.Of($"فحوص مريض الطلب ⁦{no}⁩ السابقة المطلوبة من الأرشيف: {PageSay.Ar(brought.Count, Exams)}، والمُحضَر منها: {PageSay.Ar(brought.Count(b => b.Study.Status == HospitalRadPriorStatus.Done), Exams)}.",
							$"The patient of {no} has {PageSay.En(brought.Count, "earlier study", "earlier studies")} asked for from the archive, {brought.Count(b => b.Study.Status == HospitalRadPriorStatus.Done)} of them brought."),
					// newest first, as the order's card lists them
					Facts = brought.OrderByDescending(b => b.Study.StudyDate).ThenByDescending(b => b.Study.ID)
						.Select(b => PriorLine(b.Study, b.Pictures.Count, isAr, retry, minutes)).ToList(),
					Notes = how,
				};
			}

			// THE DEPARTMENT: where the earlier studies stand, and the ones that need a hand.
			List<HospitalRadPriorStudy> rows;
			try
			{
				rows = await db.Set<HospitalRadPriorStudy>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId)
					.OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.ID).Take(200).ToListAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { rows = new(); }
			int done = rows.Count(x => x.Status == HospitalRadPriorStatus.Done);
			int going = rows.Count(x => x.Status == HospitalRadPriorStatus.Retrieving || (x.Status == HospitalRadPriorStatus.Requested && x.NextTryAt == null));
			int waiting = rows.Count(x => x.Status == HospitalRadPriorStatus.Requested && x.NextTryAt != null);
			int failed = rows.Count(x => x.Status == HospitalRadPriorStatus.Failed);
			var stuck = rows.Where(x => x.Status == HospitalRadPriorStatus.Failed || (x.Status == HospitalRadPriorStatus.Requested && x.NextTryAt != null)).Take(25).ToList();
			var orders = await db.HospitalRadOrders.AsNoTracking().Where(r => r.CompanyId == ctx.CompanyId && stuck.Select(s => s.RadOrderId).Contains(r.ID))
				.Select(r => new { r.ID, r.AccessionNo }).ToDictionaryAsync(r => r.ID, r => r.AccessionNo, ct);
			return new PageAnswer
			{
				Answered = true,
				Spoken = rows.Count == 0
					? AskText.Of("لم يُطلب من أرشيف الصور أي فحص سابق بعد.", "No earlier study has been asked for from the image archive yet.")
					: AskText.Of(
						$"الفحوص السابقة المطلوبة من الأرشيف — المُحضَرة: {PageSay.Ar(done, Exams)}؛ وفي الطريق: {PageSay.Ar(going, Exams)}؛ وما ينتظر إعادة المحاولة: {PageSay.Ar(waiting, Exams)}؛ وما تعذّر إحضاره: {PageSay.Ar(failed, Exams)}.",
						$"Earlier studies asked for from the archive: {done} brought, {going} on their way, {waiting} waiting for another try, {failed} could not be brought."),
				Facts = stuck.Select(s => (orders.TryGetValue(s.RadOrderId, out var acc) ? "\u2066" + acc + "\u2069 " : "") + PriorLine(s, 0, isAr, retry, minutes).TrimStart('•', ' ')).Select(x => "• " + x).ToList(),
				Notes = how,
			};
		}

		// ---- the pictures -----------------------------------------------------------------------------

		/// Folded words that ask about an order's pictures. A WORD SET, not stems: «تصوير» (scanning) shares
		/// the root of «صور» and must stay with the worklist.
		private static readonly HashSet<string> ImageWords = new(StringComparer.Ordinal)
		{
			"صور", "الصور", "صوره", "الصوره", "صورها", "ديكوم", "dicom", "سلسله", "السلسله", "سلاسل", "السلاسل",
			"series", "images", "image", "pictures", "picture", "مرفقات", "المرفقات",
		};

		/// <summary>Does the sentence ask about the pictures? Exposed for the tests.</summary>
		public static bool AsksImages(string? question)
			=> ArabicText.Words(question).Any(w =>
			{
				var x = w.ToLowerInvariant();
				if (ImageWords.Contains(x)) return true;
				// «بالصور», «والسلاسل», «للصور» — a joined preposition or conjunction.
				return x.Length > 3 && (x[0] is 'ب' or 'و' or 'ل' or 'ف') && (ImageWords.Contains(x[1..]) || (x.StartsWith("لل") && ImageWords.Contains("ال" + x[2..])));
			});

		/// The order the sentence names by its accession number: «RAD-000010», or its digits «10».
		private static async Task<(int Id, string No, string Status)?> OrderNamedAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, CancellationToken ct)
		{
			var tokens = ArabicText.Words(question).Where(w => w.Any(char.IsDigit)).ToList();
			if (tokens.Count == 0) return null;
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			bool saysRad = ArabicText.Words(question).Any(w => w.Equals("rad", StringComparison.OrdinalIgnoreCase) || w.StartsWith("rad", StringComparison.OrdinalIgnoreCase));
			foreach (var t in tokens)
			{
				// A short number is a count or a day («آخر 3 أيام»), not an order — unless the sentence says RAD.
				var raw = new string(t.Where(char.IsDigit).ToArray());
				if (raw.Length < 4 && !saysRad) continue;
				var digits = raw.TrimStart('0');
				if (digits.Length == 0) continue;
				var hits = await db.HospitalRadOrders.AsNoTracking()
					.Where(r => r.CompanyId == ctx.CompanyId && r.AccessionNo.EndsWith(digits))
					.Select(r => new { r.ID, r.AccessionNo, r.Status }).Take(20).ToListAsync(ct);
				var exact = hits.FirstOrDefault(h => new string(h.AccessionNo.Where(char.IsDigit).ToArray()).TrimStart('0') == digits);
				if (exact != null) return (exact.ID, exact.AccessionNo, exact.Status);
			}
			return null;
		}

		private static string Kind(HospitalRadImageGroup g, bool isAr) => g.IsStl
			? (isAr ? "مسح ثلاثي الأبعاد (STL)" : "3D scan (STL)")
			: g.IsDicom
			? (g.Modality ?? "DICOM") + " · " + (isAr ? PageSay.Ar(g.Files.Count, Files) : PageSay.En(g.Files.Count, "file", "files"))
			: (isAr ? "صورة" : "picture");

		private async Task<PageAnswer> ImagesAsync(string question, CrossBuy.Models.Platform.BusinessContext ctx, bool isAr, CancellationToken ct)
		{
			var images = ActivatorUtilities.CreateInstance<HospitalRadImageService>(_sp);
			var how = AskText.Of(
				"الإرفاق: الأشعة ← الطلب ← بطاقة «الصور» ← «إرفاق صور» (DICOM حتى 60 ميغابايت، أو مسح فموي ثلاثي الأبعاد STL حتى 60، أو صورة JPEG/PNG/WebP حتى 15). اضغط أي صورة لتفتح في العارض: النافذة/المستوى، إعدادات CT، التكبير، القياس بالمليمتر، والتنقل داخل السلسلة. الإرفاق مفتوح حتى توقيع التقرير، بصلاحية الأشعة أو كتابة التقرير.",
				"To attach: Radiology → the order → “Images” card → “Attach images” (DICOM up to 60 MB, an intraoral 3D scan as STL up to 60, or a JPEG/PNG/WebP picture up to 15). Click any image to read it in the viewer: window/level, CT presets, zoom, measuring in mm, and scrolling through the series. Attaching stays open until the report is signed, with the rad or rad-report permission.");

			// ONE ORDER, NAMED: its tiles, exactly as the order shows them.
			if (await OrderNamedAsync(_sp, ctx, question, ct) is var (id, no, status))
			{
				var rows = (await images.OfOrdersAsync(ctx, new[] { id }, ct)).GetValueOrDefault(id) ?? Array.Empty<HospitalRadImageRow>();
				var groups = HospitalRadImageRules.Groups(rows);
				int dicom = rows.Count(r => r.IsDicom), stl = rows.Count(r => r.IsStl), pics = rows.Count - dicom - stl, series = groups.Count(g => g.IsDicom);
				return new PageAnswer
				{
					Answered = true,
					Spoken = rows.Count == 0
						? AskText.Of($"لا صور مرفقة بالطلب ⁦{no}⁩ بعد ({Stage(status).Ar}).", $"No images are attached to {no} yet ({Stage(status).En}).")
						// dental P2c: an intraoral scan is neither a picture nor DICOM - said apart, opened in the 3D viewer
						: stl > 0
						? AskText.Of(
							$"الطلب ⁦{no}⁩: {PageSay.Ar(rows.Count, Files)}، منها {(stl == 1 ? "مسح ثلاثي الأبعاد واحد" : stl == 2 ? "مسحان ثلاثيا الأبعاد" : stl.ToString(CultureInfo.InvariantCulture) + " مسوح ثلاثية الأبعاد")} (STL) يُفتح في العارض ثلاثي الأبعاد" + (dicom > 0 ? $"، وDICOM {PageSay.Ar(dicom, Files)}" : "") + (pics > 0 ? $"، وصور عادية {PageSay.Ar(pics, Files)}" : "") + ".",
							$"{no}: {PageSay.En(rows.Count, "file", "files")}, of them {PageSay.En(stl, "3D scan", "3D scans")} (STL) that open in the 3D viewer" + (dicom > 0 ? $", {PageSay.En(dicom, "DICOM file", "DICOM files")}" : "") + (pics > 0 ? $", {PageSay.En(pics, "picture", "pictures")}" : "") + ".")
						: pics == 0
						? AskText.Of(
							$"الطلب ⁦{no}⁩: {PageSay.Ar(rows.Count, Files)}، كلها DICOM في {PageSay.Ar(series, Series)}.",
							$"{no}: {PageSay.En(rows.Count, "file", "files")}, all DICOM, in {PageSay.En(series, "series", "series")}.")
						: dicom == 0
						? AskText.Of(
							$"الطلب ⁦{no}⁩: {PageSay.Ar(rows.Count, Files)}، صور عادية لا DICOM فيها.",
							$"{no}: {PageSay.En(rows.Count, "file", "files")}, ordinary pictures, no DICOM.")
						: AskText.Of(
							$"الطلب ⁦{no}⁩: {PageSay.Ar(rows.Count, Files)} — DICOM منها {PageSay.Ar(dicom, Files)} في {PageSay.Ar(series, Series)}، وصور عادية {PageSay.Ar(pics, Files)}.",
							$"{no}: {PageSay.En(rows.Count, "file", "files")} — {PageSay.En(dicom, "DICOM file", "DICOM files")} in {PageSay.En(series, "series", "series")}, and {PageSay.En(pics, "picture", "pictures")}."),
					// FACTS, NOT TILES. With rows the chat hands the answer to the model to phrase, and on
					// the first live probe it phrased «32 ملفًا — DICOM في 3 سلاسل» as «32 صورة في RAD-…»
					// and the single file as «واحد صورة»: the breakdown — the whole point — was lost. These
					// counts are already the answer; with no rows the page's sentence passes through as is.
					Facts = groups.Select(g => $"• {g.Title} — {Kind(g, isAr)}").ToList(),
					Notes = AskText.Of(
						$"افتح الطلب ⁦{no}⁩ من قائمة الأشعة لترى الصور في العارض. " + how.Ar,
						$"Open {no} from the radiology list to read the images in the viewer. " + how.En),
				};
			}

			// THE DEPARTMENT: what has pictures, and — the finding — what waits for a report with none.
			var work = await Svc(_sp).WorklistAsync(ctx, null, null, ct);
			var byOrder = await images.OfOrdersAsync(ctx, work.Select(r => r.Id).ToList(), ct);
			int withImages = work.Count(r => byOrder.ContainsKey(r.Id));
			int files = byOrder.Values.Sum(v => v.Count), dicomAll = byOrder.Values.Sum(v => v.Count(x => x.IsDicom));
			var bare = work.Where(r => r.Status == HospitalRadStatus.Reporting && !byOrder.ContainsKey(r.Id)).ToList();
			var facts = new List<string>();
			if (bare.Count > 0)
				facts.Add(isAr
					? $"تنتظر التقرير بلا أي صورة مرفقة: {PageSay.Ar(bare.Count, Exams)}؛ أولها ⁦{bare[0].AccessionNo}⁩ لـ{bare[0].PatientName}."
					: $"Awaiting a report with no image attached: {PageSay.En(bare.Count, "exam", "exams")}; the first is {bare[0].AccessionNo} for {PatientName(bare[0], false)}.");
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"في قائمة القسم {PageSay.Ar(work.Count, Exams)}، منها {PageSay.Ar(withImages, Exams)} مرفق بها صور: {PageSay.Ar(files, Files)}، DICOM منها {PageSay.Ar(dicomAll, Files)}.",
					$"{PageSay.En(work.Count, "exam", "exams")} on the worklist, {withImages} with images attached: {PageSay.En(files, "file", "files")}, {dicomAll} of them DICOM."),
				Facts = facts,
				People = work.Where(r => byOrder.ContainsKey(r.Id)).Take(25).Select(r =>
				{
					var g = HospitalRadImageRules.Groups(byOrder[r.Id]);
					return new PagePerson(
						Name: PatientName(r, isAr),
						Detail: string.Join(" · ", new[] { r.AccessionNo, ExamName(r, isAr),
							isAr ? PageSay.Ar(byOrder[r.Id].Count, Files) : PageSay.En(byOrder[r.Id].Count, "file", "files"),
							g.Any(x => x.IsDicom) ? (isAr ? PageSay.Ar(g.Count(x => x.IsDicom), Series) : PageSay.En(g.Count(x => x.IsDicom), "series", "series")) : null }
							.Where(x => !string.IsNullOrWhiteSpace(x))),
						Photo: r.PatientPhoto ?? string.Empty,
						Initials: HospitalUi.Initials(r.PatientName),
						Url: "/Hospital/Radiology/" + r.Id.ToString(CultureInfo.InvariantCulture));
				}).ToList(),
				Notes = how,
			};
		}

		internal static readonly PageSay.ArNoun Files = new("لا ملفات", "ملف واحد", "ملفان", "ملفات", "ملفًا");
		internal static readonly PageSay.ArNoun Series = new("لا سلاسل", "سلسلة واحدة", "سلسلتان", "سلاسل", "سلسلة");

		/// <summary>The modality the sentence names, matched against the ones actually in the list.</summary>
		/// <remarks>
		/// Read off the ROWS rather than from a hard-coded table of CT/MRI/XR: a hospital configures
		/// its own modalities, and a list written here would be right until somebody adds one.
		/// </remarks>
		private static string? ModalityIn(HashSet<string> said, IReadOnlyList<HospitalRadRow> rows)
		{
			foreach (var m in rows.Select(r => r.Modality).Distinct(StringComparer.OrdinalIgnoreCase))
				if (!string.IsNullOrWhiteSpace(m) && ArabicLexicon.Weigh(said, m) > 0) return m;
			return null;
		}

		/// One worklist row as a person-shaped line: the patient leads it, because the exam is theirs.
		private static PagePerson Row(HospitalRadRow r, DateTime now, bool isAr) => new(
			Name: PatientName(r, isAr),
			Detail: string.Join(" · ", new[]
			{
				r.AccessionNo,
				ExamName(r, isAr),
				r.Modality,
				r.RoomCode,
				isAr ? Stage(r.Status).Ar : Stage(r.Status).En,
				r.Priority == HospitalLabPriority.Stat ? (isAr ? "عاجل" : "Stat") : null,
				r.ContrastAlert ? (isAr ? "تنبيه صبغة" : "contrast alert") : null,
				r.CriticalOpen ? (isAr ? "نتيجة حرجة بلا تبليغ" : "critical, not acknowledged") : null,
				isAr ? $"منذ {PageSay.Wait(Mins(r.OrderedAt, now)).Ar}" : PageSay.Wait(Mins(r.OrderedAt, now)).En + " ago",
			}.Where(x => !string.IsNullOrWhiteSpace(x))),
			Photo: r.PatientPhoto ?? string.Empty,
			Initials: HospitalUi.Initials(r.PatientName),
			Url: "/Hospital/Radiology?order=" + r.Id.ToString(CultureInfo.InvariantCulture));

		internal static readonly PageSay.ArNoun Exams = new("لا فحوص", "فحص واحد", "فحصان", "فحوص", "فحصًا");
		internal static readonly PageSay.ArNoun Rooms = new("لا غرف", "غرفة واحدة", "غرفتان", "غرف", "غرفة");
	}
}
