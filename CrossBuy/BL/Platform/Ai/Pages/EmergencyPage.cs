using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE EMERGENCY BOARD, READ ALOUD — the screen where the answer is time, and time is the harm.
	//
	// Every other screen in this hospital can wait a minute. This one cannot, and that shapes what
	// the assistant does here:
	//
	//   · THE FINDINGS ARE ORDERED BY WHO GETS HURT FIRST, not by how many there are. Somebody
	//     untriaged outranks a long average, and a sick patient in the waiting lane outranks both.
	//
	//   · A WAIT IS NOT AN AVERAGE. «أطول انتظار» is a person — named, with their triage level —
	//     because "47 minutes" is a number nobody can act on and "ESI 2, waiting 47 minutes, nobody
	//     has seen her" is an instruction.
	//
	//   · AN UNIDENTIFIED PATIENT IS A FINDING, not a gap in the data. A visit with no file is
	//     somebody whose allergies and history nobody can look up, and the department knowing that
	//     out loud is worth more than a tidy row.
	//
	// THE BOARD IS READ UNDER `read`, THE SAME GATE AS THE SCREEN. The acts carry `admit`, which
	// is what the board's own buttons need.
	// =================================================================================================
	public sealed class EmergencyPage : IPageAi
	{
		public const string PageKey = "hospital.emergency";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public EmergencyPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الطوارئ", "Emergency");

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
		private static readonly Screen Me = Screen.At("Hospital", "Emergency");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.ErBoard, AskVocabulary.ErUntriaged };

		internal static HospitalEmergencyService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalEmergencyService>(sp);

		internal sealed record ErDoctor(int Id, string Name, string? NameEn);

		/// <summary>The department's own active practitioners, for naming one in a sentence.</summary>
		/// <remarks>
		/// A CLOSED LIST, AND THAT IS THE POINT. A doctor named in a sentence is matched against
		/// the people this company actually has; a name that is not one of them finds nothing
		/// rather than being written onto a visit as free text. The service re-checks the id it is
		/// handed, so this is a lookup and never an authority.
		/// </remarks>
		internal static async Task<IReadOnlyList<ErDoctor>> DoctorsAsync(
			IServiceProvider sp, BusinessContext ctx, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossDbContext>();
			return await db.HospitalPractitioners.AsNoTracking()
				.Where(d => d.CompanyId == ctx.CompanyId && d.IsActive)
				.OrderBy(d => d.Name)
				.Select(d => new ErDoctor(d.ID, d.Name, d.NameEn))
				.ToListAsync(ct);
		}

		/// <summary>Who is in the bay: their name, or the label an unknown arrival was given.</summary>
		/// <remarks>
		/// NEVER A BLANK AND NEVER AN ID. An unidentified patient is the one the department most
		/// needs to be able to point at — «الرجل المصاب، خليج ٣» is how they are spoken about
		/// until somebody finds a wallet.
		/// </remarks>
		internal static string Who(HospitalErRow r, bool isAr)
		{
			var name = isAr ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn);
			if (!string.IsNullOrWhiteSpace(name)) return name!;
			if (!string.IsNullOrWhiteSpace(r.Visit.UnknownLabel)) return r.Visit.UnknownLabel!;
			return isAr ? "مريض غير معروف الهوية" : "Unidentified patient";
		}

		internal static AskText Lane(string stage) => stage switch
		{
			HospitalErStage.Triage => AskText.Of("لم يُفرز بعد", "not triaged yet"),
			HospitalErStage.Waiting => AskText.Of("ينتظر الطبيب", "waiting for a doctor"),
			HospitalErStage.Treatment => AskText.Of("تحت العلاج", "in treatment"),
			HospitalErStage.Observation => AskText.Of("تحت الملاحظة", "under observation"),
			HospitalErStage.Disposition => AskText.Of("في انتظار القرار", "awaiting disposition"),
			HospitalErStage.Closed => AskText.Of("أُغلقت الزيارة", "closed"),
			_ => AskText.Of(stage, stage),
		};

		/// The triage level as the department says it, with the number it is actually recorded as.
		internal static string EsiText(int? esi, bool isAr) => esi switch
		{
			null => isAr ? "بلا فرز" : "untriaged",
			1 => isAr ? "فرز ١ — إنعاش" : "ESI 1 — resuscitation",
			2 => isAr ? "فرز ٢ — حرج" : "ESI 2 — emergent",
			3 => isAr ? "فرز ٣ — عاجل" : "ESI 3 — urgent",
			4 => isAr ? "فرز ٤ — أقل إلحاحًا" : "ESI 4 — less urgent",
			_ => isAr ? "فرز ٥ — غير عاجل" : "ESI 5 — non-urgent",
		};

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var s = await svc.StatsAsync(ctx, DateTime.Today.ToUniversalTime(), now, ct);
			var board = await svc.BoardAsync(ctx, now, null, ct);
			var bays = await svc.BaysAsync(ctx, true, ct);

			var untriaged = board.Where(r => r.Visit.Stage == HospitalErStage.Triage).ToList();
			var waiting = board.Where(r => r.Visit.Stage == HospitalErStage.Waiting).ToList();
			var sickWaiting = waiting.Where(r => r.Visit.Esi is 1 or 2 || r.DangerZone).ToList();
			var unknown = board.Where(r => r.Visit.PatientId == null).ToList();
			var freeBays = bays.Count(b => b.VisitId == null);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			// A TILE SAYS ITS OWN UNIT. The label used to carry "(دقيقة)" and the value a bare
			// number, which is fine at 40 and nonsense at 45,481 — and the sentence directly above
			// it was already saying the same wait as "23 days".
			static string Span(int? v) => v is int m ? PageSay.WaitText(m) : "—";

			var figures = new List<PageFigure>
			{
				new("inDept", AskText.Of("في القسم", "In the department"),
					N(s.InDepartment) + " / " + N(s.Capacity), s.Capacity > 0 && s.InDepartment >= s.Capacity),
				new("untriaged", AskText.Of("بلا فرز", "Untriaged"), N(untriaged.Count), untriaged.Count > 0),
				new("waiting", AskText.Of("ينتظر طبيبًا", "Waiting for a doctor"), N(waiting.Count), waiting.Count > 0),
				new("longest", AskText.Of("أطول انتظار", "Longest wait"),
					Span(s.LongestWaitMinutes), s.LongestWaitEsi is 1 or 2),
				new("doorToDoctor", AskText.Of("من الباب للطبيب اليوم", "Door to doctor today"), Span(s.DoorToDoctorToday)),
				new("freeBays", AskText.Of("خلجان شاغرة", "Free bays"), N(freeBays), freeBays == 0),
				new("unknown", AskText.Of("بلا هوية", "Unidentified"), N(unknown.Count), unknown.Count > 0),
				new("lwbs", AskText.Of("غادروا دون فحص (٣٠ يومًا) %", "Left without being seen (30d) %"),
					s.LeftWithoutBeingSeenRate30d is decimal d ? d.ToString("0.#", CultureInfo.InvariantCulture) : "—",
					s.LeftWithoutBeingSeenRate30d > 2),
			};

			// ORDERED BY HARM, NOT BY COUNT. The first line a charge nurse reads has to be the one
			// that changes what they do in the next minute.
			var findings = new List<PageFinding>();
			foreach (var r in sickWaiting.OrderByDescending(r => r.WaitMinutes).Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"{Who(r, true)} — {EsiText(r.Visit.Esi, true)}، ينتظر منذ {PageSay.Wait(r.WaitMinutes).Ar} ولم يره طبيب."
						+ (r.DangerZone ? " علاماته الحيوية في المنطقة الحرجة." : ""),
					$"{Who(r, false)} — {EsiText(r.Visit.Esi, false)}, waiting {PageSay.Wait(r.WaitMinutes).En} and no doctor has seen them."
						+ (r.DangerZone ? " Their vital signs are in the danger zone." : ""))));
			if (untriaged.Count > 0)
			{
				var worst = untriaged.OrderByDescending(r => r.WaitMinutes).First();
				findings.Add(new PageFinding(AskText.Of(
					$"في انتظار الفرز: {PageSay.Ar(untriaged.Count, PageSay.Patients)}؛ أطولهم انتظارًا {Who(worst, true)} منذ {PageSay.Wait(worst.WaitMinutes).Ar}.",
					$"Waiting for triage: {PageSay.En(untriaged.Count, "patient", "patients")}; the longest is {Who(worst, false)}, {PageSay.Wait(worst.WaitMinutes).En}.")));
			}
			if (s.Capacity > 0 && s.InDepartment >= s.Capacity)
				findings.Add(new PageFinding(AskText.Of(
					$"القسم ممتلئ: {PageSay.Ar(s.InDepartment, PageSay.Patients)} في {PageSay.Ar(s.Capacity, PageSay.Bays)}.",
					$"The department is full: {PageSay.En(s.InDepartment, "patient", "patients")} in {PageSay.En(s.Capacity, "bay", "bays")}.")));
			if (unknown.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"بلا ملف: {PageSay.Ar(unknown.Count, PageSay.Patients)} — لا يمكن مراجعة الحساسية ولا التاريخ قبل تحديد الهوية.",
					$"No file: {PageSay.En(unknown.Count, "patient", "patients")} — allergies and history cannot be checked before they are identified.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا شيء عاجل الآن: الجميع مفروز، ولا حالة حرجة تنتظر.",
					"Nothing urgent right now: everyone is triaged and no sick patient is waiting."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"في الطوارئ {PageSay.Ar(s.InDepartment, PageSay.Patients)}"
						+ (untriaged.Count > 0 ? $"، منهم {PageSay.Ar(untriaged.Count, PageSay.Patients)} بلا فرز" : "")
						+ (waiting.Count > 0 ? $"، و{PageSay.Ar(waiting.Count, PageSay.Patients)} في انتظار طبيب" : "") + ".",
					$"{PageSay.En(s.InDepartment, "patient", "patients")} in the emergency department"
						+ (untriaged.Count > 0 ? $", {untriaged.Count} of them untriaged" : "")
						+ (waiting.Count > 0 ? $", {waiting.Count} waiting for a doctor" : "") + "."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalErVisits", "HospitalErBays", "HospitalPractitioners" },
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
						? AskText.Of("لا شيء عاجل الآن.", "Nothing urgent right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			bool asksBoard = AskVocabulary.Of(AskVocabulary.ErBoard).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksUntriaged = AskVocabulary.Of(AskVocabulary.ErUntriaged).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksBoard && !asksUntriaged) return null;

			var now = DateTime.UtcNow;
			var board = await Svc(_sp).BoardAsync(ctx, now, null, ct);
			var rows = asksUntriaged
				? board.Where(r => r.Visit.Stage == HospitalErStage.Triage).ToList()
				: board;

			var people = rows.Select(r => new PagePerson(
				Name: Who(r, isAr),
				Detail: string.Join(" · ", new[]
				{
					r.Visit.VisitNo,
					EsiText(r.Visit.Esi, isAr),
					isAr ? Lane(r.Visit.Stage).Ar : Lane(r.Visit.Stage).En,
					r.Bay,
					isAr ? (r.Doctor ?? "بلا طبيب") : (r.DoctorEn ?? r.Doctor ?? "no doctor"),
					isAr ? $"منذ {PageSay.Wait(r.WaitMinutes).Ar}" : PageSay.Wait(r.WaitMinutes).En,
					r.DangerZone ? (isAr ? "علامات حيوية حرجة" : "danger-zone vitals") : null,
					r.Visit.PatientId == null ? (isAr ? "بلا ملف" : "no file") : null,
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: r.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(Who(r, true)),
				Url: "/Hospital/Emergency")).ToList();

			// Computed, never inferred: the one comparison the department actually makes.
			var facts = new List<string>();
			var worst = rows.Where(r => r.Visit.SeenAt == null)
				.OrderByDescending(r => r.WaitMinutes).FirstOrDefault();
			if (worst != null)
				facts.Add(isAr
					? $"أطول انتظار دون طبيب: {Who(worst, true)} — {EsiText(worst.Visit.Esi, true)}، منذ {PageSay.Wait(worst.WaitMinutes).Ar}."
					: $"Longest wait with no doctor: {Who(worst, false)} — {EsiText(worst.Visit.Esi, false)}, {PageSay.Wait(worst.WaitMinutes).En}.");
			int sick = rows.Count(r => r.Visit.Esi is 1 or 2);
			if (sick > 0)
				facts.Add(isAr
					? $"منهم {PageSay.Ar(sick, PageSay.Patients)} في الفرز ١ أو ٢."
					: $"{sick} of them are ESI 1 or 2.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = people.Count == 0
					? (asksUntriaged
						? AskText.Of("لا أحد ينتظر الفرز.", "Nobody is waiting to be triaged.")
						: AskText.Of("لا يوجد مرضى في الطوارئ الآن.", "No patients are in the emergency department."))
					: (asksUntriaged
						? AskText.Of($"في انتظار الفرز: {PageSay.Ar(people.Count, PageSay.Patients)}.",
							$"Waiting for triage: {PageSay.En(people.Count, "patient", "patients")}.")
						: AskText.Of($"في الطوارئ {PageSay.Ar(people.Count, PageSay.Patients)}.",
							$"{PageSay.En(people.Count, "patient", "patients")} in the emergency department.")),
				Notes = AskText.Of(
					"هذا لوح الطوارئ كما هو الآن، مرتَّبًا بالأولوية. تفاصيل كل حالة تُفتح من بطاقتها.",
					"This is the board as it stands, in priority order. Each case opens from its own card."),
				People = people,
			};
		}
	}
}
