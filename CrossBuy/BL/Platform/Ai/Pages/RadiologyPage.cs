using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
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
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.LabCritical, AskVocabulary.RadQueue, AskVocabulary.RadRooms };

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
					Sources = new[] { "HospitalRadOrders", "HospitalRadRooms", "HospitalPatients" },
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
