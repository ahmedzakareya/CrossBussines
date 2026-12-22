using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE OPERATING LIST — the one board where being late costs an hour of a theatre nobody gets back.
	//
	// WHAT THIS SCREEN IS ASKED, in the order it is asked: what is on today, what is holding the
	// list up, and whether the next case can go in. The third of those is the one the assistant is
	// genuinely useful for, because the answer is a checklist with six items on it and the version
	// in somebody's head is the one that misses one.
	//
	// THE CHECKLIST IS READ OUT BY NAME, NEVER COUNTED. «ناقص بندين» is not an answer — «ناقص:
	// الهوية، الموافقة» is. The four before induction and the two before the patient leaves are
	// separate questions with separate consequences, and the page keeps them apart because the
	// service does.
	//
	// UTILISATION IS THE DAY'S ONE HONEST NUMBER and it is the service's own, measured against the
	// working session the timeline draws. It is not recomputed here: a second definition of how
	// busy the theatres were is a second answer to a question the management already has one for.
	// =================================================================================================
	public sealed class TheatrePage : IPageAi
	{
		public const string PageKey = "hospital.theatre";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public TheatrePage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("العمليات", "Theatres");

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
		private static readonly Screen Me = Screen.At("Hospital", "Theatre");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.TheatreChecklist, AskVocabulary.TheatreList };

		internal static HospitalTheatreService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalTheatreService>(sp);

		internal static AskText StatusText(string s) => s switch
		{
			HospitalSurgeryStatus.Planned => AskText.Of("مجدولة", "planned"),
			HospitalSurgeryStatus.InProgress => AskText.Of("جارية الآن", "in progress"),
			HospitalSurgeryStatus.Done => AskText.Of("انتهت", "finished"),
			HospitalSurgeryStatus.Cancelled => AskText.Of("أُلغيت", "cancelled"),
			_ => AskText.Of(s, s),
		};

		/// <summary>The checklist item in the words the theatre uses, never its stored code.</summary>
		internal static AskText CheckText(string item) => item switch
		{
			HospitalSurgeryChecklist.Identity => AskText.Of("تأكيد هوية المريض", "patient identity"),
			HospitalSurgeryChecklist.Consent => AskText.Of("الموافقة الجراحية", "surgical consent"),
			HospitalSurgeryChecklist.Anaesthesia => AskText.Of("تقييم التخدير", "anaesthetic check"),
			HospitalSurgeryChecklist.Allergies => AskText.Of("الحساسيات", "allergies"),
			HospitalSurgeryChecklist.Count => AskText.Of("عدّ الأدوات والشاش", "instrument and swab count"),
			HospitalSurgeryChecklist.Specimens => AskText.Of("العيّنات", "specimens"),
			// SQL-128: the rest of the WHO list in full
			HospitalSurgeryChecklist.SiteMarked => AskText.Of("تعليم موضع الجراحة", "site marking"),
			HospitalSurgeryChecklist.Oximeter => AskText.Of("مقياس التأكسج النبضي", "pulse oximeter"),
			HospitalSurgeryChecklist.Airway => AskText.Of("تقييم مجرى الهواء", "airway assessment"),
			HospitalSurgeryChecklist.BloodLoss => AskText.Of("تقييم خطر فقد الدم", "blood loss risk"),
			HospitalSurgeryChecklist.TeamIntroduced => AskText.Of("تعريف الفريق بنفسه", "team introductions"),
			HospitalSurgeryChecklist.TeamConfirms => AskText.Of("تأكيد الفريق للمريض والموضع والإجراء", "team confirms patient, site and procedure"),
			HospitalSurgeryChecklist.SurgeonReview => AskText.Of("مراجعة الجراح", "surgeon's review"),
			HospitalSurgeryChecklist.AnaesReview => AskText.Of("مراجعة فريق التخدير", "anaesthesia review"),
			HospitalSurgeryChecklist.NursingReview => AskText.Of("مراجعة التمريض والتعقيم", "nursing and sterility review"),
			HospitalSurgeryChecklist.Antibiotic => AskText.Of("المضاد الحيوي الوقائي", "antibiotic prophylaxis"),
			HospitalSurgeryChecklist.Imaging => AskText.Of("عرض الصور الأساسية", "essential imaging"),
			HospitalSurgeryChecklist.ProcedureNamed => AskText.Of("تأكيد اسم الإجراء", "procedure name confirmed"),
			HospitalSurgeryChecklist.EquipmentIssues => AskText.Of("مشكلات الأدوات", "equipment problems"),
			HospitalSurgeryChecklist.RecoveryReview => AskText.Of("مراجعة متطلبات الإفاقة", "recovery review"),
			_ => AskText.Of(item, item),
		};

		/// What a case is still missing before it may be induced — by NAME, in the list's order.
		internal static List<string> MissingBeforeStart(HospitalTheatreCase c, bool isAr, bool full = false) =>
			HospitalSurgeryChecklist.Start(full).Where(i => !c.Checks.Contains(i))
				.Select(i => isAr ? CheckText(i).Ar : CheckText(i).En).ToList();

		/// What it is still missing before the patient may leave the theatre.
		internal static List<string> MissingBeforeClose(HospitalTheatreCase c, bool isAr, bool full = false) =>
			HospitalSurgeryChecklist.Items(full).Where(i => !c.Checks.Contains(i))
				.Select(i => isAr ? CheckText(i).Ar : CheckText(i).En).ToList();

		internal static string CaseName(HospitalTheatreCase c, bool isAr) =>
			isAr ? c.Case.Name : (string.IsNullOrWhiteSpace(c.Case.NameEn) ? c.Case.Name : c.Case.NameEn);

		internal static string PatientName(HospitalTheatreCase c, bool isAr) =>
			isAr ? c.PatientName : (string.IsNullOrWhiteSpace(c.PatientNameEn) ? c.PatientName : c.PatientNameEn);

		internal static string Hhmm(int minute) =>
			(minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var (day, ready) = await Svc(_sp).DayAsync(ctx, today, ct);
			if (!ready || day == null)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of(
					"وحدة العمليات غير مثبَّتة على قاعدة البيانات هذه.",
					"The theatres module is not installed on this database."));

			var live = day.Cases.Where(c => c.Case.Status != HospitalSurgeryStatus.Cancelled).ToList();
			var planned = live.Where(c => c.Case.Status == HospitalSurgeryStatus.Planned).ToList();
			var running = live.Where(c => c.Case.Status == HospitalSurgeryStatus.InProgress).ToList();
			int doneCount = live.Count(c => c.Case.Status == HospitalSurgeryStatus.Done);
			int cancelled = day.Cases.Count(c => c.Case.Status == HospitalSurgeryStatus.Cancelled);

			// A case that cannot be induced is the thing that stops a list, and it is invisible on a
			// grid: the slot looks booked and ready.
			var blocked = planned.Where(c => MissingBeforeStart(c, true, day.FullChecklist).Count > 0).ToList();
			// A running case past its booked finish is what pushes everything behind it.
			var over = running.Where(c => c.Case.StartMinute + c.Case.DurationMinutes < minute).ToList();

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("cases", AskText.Of("عمليات اليوم", "Cases today"), N(live.Count)),
				new("running", AskText.Of("جارية الآن", "In progress"), N(running.Count)),
				new("planned", AskText.Of("لم تبدأ بعد", "Not started"), N(planned.Count)),
				new("done", AskText.Of("انتهت", "Finished"), N(doneCount)),
				new("blocked", AskText.Of("ناقصة قائمة التحقق", "Checklist incomplete"), N(blocked.Count), blocked.Count > 0),
				new("over", AskText.Of("تجاوزت وقتها المحجوز", "Running over"), N(over.Count), over.Count > 0),
				new("util", AskText.Of("استغلال الغرف %", "Theatre utilisation %"), N(day.Utilisation)),
				new("onTime", AskText.Of("أولى العمليات في وقتها", "First cases on time"),
					N(day.OnTime) + " / " + N(day.FirstCases)),
				new("cancelled", AskText.Of("أُلغيت اليوم", "Cancelled today"), N(cancelled), cancelled > 0),
			};

			var findings = new List<PageFinding>();
			// NAMED, NOT COUNTED — see the file header.
			foreach (var c in blocked.OrderBy(c => c.Case.StartMinute).Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"لا تبدأ {Hhmm(c.Case.StartMinute)} — {PatientName(c, true)} ({CaseName(c, true)}): ناقص {string.Join("، ", MissingBeforeStart(c, true, day.FullChecklist))}.",
					$"Cannot start at {Hhmm(c.Case.StartMinute)} — {PatientName(c, false)} ({CaseName(c, false)}): missing {string.Join(", ", MissingBeforeStart(c, false, day.FullChecklist))}.")));
			foreach (var c in over.OrderBy(c => c.Case.StartMinute).Take(2))
				findings.Add(new PageFinding(AskText.Of(
					$"تجاوزت وقتها: {PatientName(c, true)} في {Room(day, c.Case.RoomId)} بـ{PageSay.Wait(minute - c.Case.StartMinute - c.Case.DurationMinutes).Ar}.",
					$"Running over: {PatientName(c, false)} in {Room(day, c.Case.RoomId)} by {PageSay.Wait(minute - c.Case.StartMinute - c.Case.DurationMinutes).En}.")));
			if (day.FirstCases > 0 && day.OnTime < day.FirstCases)
				findings.Add(new PageFinding(AskText.Of(
					$"بدأت متأخرة عن موعدها: {PageSay.Ar(day.FirstCases - day.OnTime, Cases)} من أوائل اليوم — تأخير الأولى يدفع القائمة كلها.",
					$"Started late: {PageSay.En(day.FirstCases - day.OnTime, "first case", "first cases")} — a late first case pushes the whole list.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"القائمة ماشية: لا عملية محجوزة ناقصة قائمة تحقق، ولا واحدة تجاوزت وقتها.",
					"The list is running: nothing is held up by its checklist and nothing is over its time."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"اليوم {PageSay.Ar(live.Count, Cases)}: {PageSay.Ar(doneCount, Cases)} انتهت، و{PageSay.Ar(running.Count, Cases)} جارية،"
						+ $" و{PageSay.Ar(planned.Count, Cases)} لم تبدأ. استغلال الغرف {day.Utilisation}%.",
					$"{PageSay.En(live.Count, "case", "cases")} today: {doneCount} finished, {running.Count} running,"
						+ $" {planned.Count} not started. Theatre utilisation {day.Utilisation}%."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalSurgeries", "HospitalSurgeryChecks", "HospitalRooms" },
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
						? AskText.Of("لا شيء يعطّل القائمة الآن.", "Nothing is holding the list up.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			bool asksList = AskVocabulary.Of(AskVocabulary.TheatreList).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksChecks = AskVocabulary.Of(AskVocabulary.TheatreChecklist).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksList && !asksChecks) return null;

			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var (day, dayWord) = AppointmentsPage.DayIn(question, today);
			var (sched, ready) = await Svc(_sp).DayAsync(ctx, day, ct);
			if (!ready || sched == null) return null;

			var rows = sched.Cases.Where(c => c.Case.Status != HospitalSurgeryStatus.Cancelled).ToList();
			// THE CHECKLIST QUESTION NARROWS TO WHAT IS ACTUALLY BLOCKED, which is what was asked:
			// "what is missing" means "on the cases it is missing from", not "on all of them".
			if (asksChecks && !asksList)
				rows = rows.Where(c => c.Case.Status == HospitalSurgeryStatus.Planned && MissingBeforeStart(c, true, sched.FullChecklist).Count > 0
								  || c.Case.Status == HospitalSurgeryStatus.InProgress && MissingBeforeClose(c, true, sched.FullChecklist).Count > 0).ToList();

			var people = rows.OrderBy(c => c.Case.StartMinute).Take(25).Select(c =>
			{
				var missing = c.Case.Status == HospitalSurgeryStatus.InProgress
					? MissingBeforeClose(c, isAr, sched.FullChecklist) : MissingBeforeStart(c, isAr, sched.FullChecklist);
				return new PagePerson(
					Name: PatientName(c, isAr),
					Detail: string.Join(" · ", new[]
					{
						Hhmm(c.Case.StartMinute),
						CaseName(c, isAr),
						Room(sched, c.Case.RoomId),
						c.Surgeon?.Name,
						isAr ? StatusText(c.Case.Status).Ar : StatusText(c.Case.Status).En,
						missing.Count > 0
							? (isAr ? "ناقص: " + string.Join("، ", missing) : "missing: " + string.Join(", ", missing))
							: null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: c.PatientPhoto ?? string.Empty,
					Initials: HospitalUi.Initials(c.PatientName),
					Url: "/Hospital/Theatre?date=" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
			}).ToList();

			var facts = new List<string>();
			var next = rows.Where(c => c.Case.Status == HospitalSurgeryStatus.Planned)
				.OrderBy(c => c.Case.StartMinute).FirstOrDefault();
			if (next != null)
			{
				var miss = MissingBeforeStart(next, isAr, sched.FullChecklist);
				facts.Add(isAr
					? $"التالية: {Hhmm(next.Case.StartMinute)} — {PatientName(next, true)} في {Room(sched, next.Case.RoomId)}"
						+ (miss.Count == 0 ? "، قائمة التحقق مكتملة." : $"، وناقص: {string.Join("، ", miss)}.")
					: $"Next: {Hhmm(next.Case.StartMinute)} — {PatientName(next, false)} in {Room(sched, next.Case.RoomId)}"
						+ (miss.Count == 0 ? ", checklist complete." : $", missing: {string.Join(", ", miss)}."));
			}
			if (day == today)
				facts.Add(isAr ? $"استغلال الغرف اليوم {sched.Utilisation}%." : $"Theatre utilisation today {sched.Utilisation}%.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = people.Count == 0
					? (asksChecks && !asksList
						? AskText.Of($"لا عملية ناقصة قائمة تحقق {dayWord.Ar}.", $"No case {dayWord.En} is missing a checklist item.")
						: AskText.Of($"لا عمليات {dayWord.Ar}.", $"No cases {dayWord.En}."))
					: AskText.Of($"{dayWord.Ar}: {PageSay.Ar(rows.Count, Cases)}.",
						$"{dayWord.En}: {PageSay.En(rows.Count, "case", "cases")}."),
				Notes = AskText.Of(
					"قائمة التحقق تُعلَّم في الغرفة على بطاقة العملية — لا تُعلَّم من هنا.",
					"The checklist is ticked in the theatre on the case card — not from here."),
				People = people,
			};
		}

		private static string Room(HospitalTheatreDay day, int roomId)
		{
			var r = day.Rooms.FirstOrDefault(x => x.Id == roomId);
			return r == null ? "" : r.Number;
		}

		internal static readonly PageSay.ArNoun Cases =
			new("لا عمليات", "عملية واحدة", "عمليتان", "عمليات", "عملية");
	}
}
