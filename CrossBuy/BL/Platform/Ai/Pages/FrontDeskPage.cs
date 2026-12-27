using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE RECEPTION DESK, READ ALOUD.
	//
	// THE REPORT IS BUILT FROM THE SCREEN'S OWN SERVICE, NOT FROM A QUERY OF ITS OWN. BoardAsync,
	// FlagAsync and Stats are exactly the three calls HospitalController.FrontDesk makes, in the
	// same order, with the same clock. That is deliberate and it is the whole point: a report that
	// ran its own query would eventually disagree with the tiles beside it, and the person at the
	// desk would have two numbers and no way to tell which one is the hospital.
	//
	// WHAT A FIGURE IS AND WHAT A FINDING IS. A figure is a count — the screen already shows it, and
	// the report's job is only to say it in a sentence. A finding is a CONSEQUENCE: "ثلاثة بلا
	// تحقق من التغطية" is a figure, and "ثلاثة سيصلون إلى الطبيب بلا تغطية مؤكَّدة" is the reason
	// anybody should care. The desk is busy; a tile they have to interpret is a tile they walk past.
	//
	// NO PATIENT IS NAMED IN A FIGURE OR A FINDING. The desk may open any file on this screen, so
	// this is not a permission boundary — it is that a report is read at a glance, often with a
	// patient standing on the other side of the counter, and a name in it is a name on display.
	// =================================================================================================
	public sealed class FrontDeskPage : IPageAi
	{
		public const string PageKey = "hospital.frontdesk";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public FrontDeskPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("مكتب الاستقبال", "Front desk");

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
		private static readonly Screen Me = Screen.At("Hospital", "FrontDesk");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.BoardToday, AskVocabulary.DoctorsToday };

		/// <summary>THE DESK'S WORK THAT THE ASSISTANT DOES NOT DO ITSELF.</summary>
		/// <remarks>
		/// The owner typed «تسجيل مريض جديد» at this desk and was told the assistant did not
		/// understand — the single most ordinary thing anybody asks a reception desk. It was not a
		/// matching failure. Opening a patient file is simply not one of the three acts this
		/// assistant performs, and until now it had no way to say anything else.
		///
		/// It is NOT pointed at the walk-in act, which would have ended the refusal and started a
		/// much worse problem: booking a visit for somebody who already has a file is a different
		/// job from opening a file, and answering one with the other is precisely the confident
		/// wrong answer this whole layer exists to stop.
		/// </remarks>
		// THE DESK NOW DESCRIBES NOTHING IT CANNOT ALSO DO, which is why this list is empty and
		// not deleted: the two entries it held are written out below so the next person can see
		// that it emptied on purpose rather than never being filled.
		public IReadOnlyList<PageTask> Tasks => System.Array.Empty<PageTask>();

		// EMPTIED, ONE ENTRY AT A TIME:
		/*
			// «hospital.patient.register» IS NOT A TASK ANY MORE — it is an ACT.
			//
			// It was described here, as work the assistant could point at but not perform, and the
			// owner asked why: «ونفذ عني انت لغيته ليه ؟». Pointing is not doing. It now lives in
			// PatientRegisterAction with the same REGISTER permission, the screen's own duplicate
			// check, and the screen's own SaveAsync — so the how-to answer still shows the by-hand
			// path (an act declares Steps too) and the assistant can also just do it.
			//
			// It is NOT listed in both places: one job named twice would be offered twice, once as
			// "say this and I will do it" and once as "go and do it yourself", which reads as two
			// different jobs with the same name.

			// «hospital.appointment.reschedule» IS NOT A TASK ANY MORE EITHER — it is an ACT.
			//
			// The same question the owner asked about registering a patient applies to postponing
			// one: the product could already do it. HospitalFrontDeskWorkService.RescheduleAsync
			// had the authority check, the rules about which appointments may move, the test that
			// the new slot is genuinely free, and the cancel-and-rebook in one transaction. All
			// this entry added was four sentences telling the person to go and do it themselves.
			// It now lives in ApptRescheduleAction, which keeps those same steps as its Steps —
			// and, by the rule above, is therefore not named here as well.
		*/

		/// The desk's services are built the way the controller builds them — not registered in DI,
		/// so reaching for them any other way would be a second construction of somebody else's
		/// service with its own chance of drifting.
		/// <summary>The desk's WRITES — built exactly as HospitalController.FrontDeskWork builds it.</summary>
		/// <remarks>
		/// Not registered in DI either, so this mirrors the controller rather than inventing a
		/// second way of assembling somebody else's service. An act that moves an appointment calls
		/// RescheduleAsync on this; it does not repeat what that method does.
		/// </remarks>
		internal static HospitalFrontDeskWorkService DeskWork(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalFrontDeskWorkService>(sp,
				sp.GetRequiredService<HospitalOutpatientService>(),
				ActivatorUtilities.CreateInstance<HospitalPortalBookingService>(sp));

		internal static HospitalFrontDeskService Desk(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalFrontDeskService>(sp,
				sp.GetRequiredService<HospitalOutpatientService>(),
				ActivatorUtilities.CreateInstance<HospitalPortalBookingService>(sp),
				ActivatorUtilities.CreateInstance<HospitalInsuranceService>(sp),
				sp.GetRequiredService<HospitalBillingService>());

		/// The desk's clock: the ward's local day and the minute within it. Copied from the
		/// controller because the board is keyed by that minute and an hour's drift would report
		/// the wrong people as late.
		internal static (DateTime Today, int NowMinute, DateTime NowLocal) Clock(DateTime nowUtc)
		{
			var local = HospitalNursingService.UtcToWard(nowUtc);
			return (local.Date, local.Hour * 60 + local.Minute, local);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var desk = Desk(_sp);
			var now = DateTime.UtcNow;
			var (today, minute, local) = Clock(now);

			var board = await desk.FlagAsync(ctx, await desk.BoardAsync(ctx, today, minute, now, ct), today, now, ct);
			var where = await ActivatorUtilities.CreateInstance<HospitalWhereaboutsService>(_sp).CountsAsync(ctx, local, ct);
			var s = HospitalFrontDeskService.Stats(board, where);
			var clinics = await desk.ClinicsAsync(ctx, local, now, ct);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			// A length of time says its own unit, so a tile reading 45,481 under a label that says
			// "(minutes)" cannot happen — see PageSay.Wait.
			string Span(int? v) => v is int m ? PageSay.WaitText(m) : "—";

			var figures = new List<PageFigure>
			{
				new("waiting",  AskText.Of("ينتظرون الآن", "Waiting now"),      N(s.WaitingNow), s.WaitingNow > 0),
				new("withDoctor", AskText.Of("مع الطبيب", "With the doctor"),   N(s.WithDoctor)),
				new("expected", AskText.Of("متوقَّعون بعد", "Still expected"),   N(s.Expected)),
				new("arrived",  AskText.Of("وصلوا اليوم", "Arrived today"),     N(s.Arrived)),
				new("done",     AskText.Of("انتهت زياراتهم", "Finished"),       N(s.Done)),
				new("late",     AskText.Of("تأخَّروا عن موعدهم", "Late"),        N(s.Late), s.Late > 0),
				new("noShow",   AskText.Of("لم يحضروا", "No-shows"),            N(s.NoShow), s.NoShow > 0),
				new("toVerify", AskText.Of("بلا تحقُّق من التغطية", "Coverage unverified"), N(s.ToVerify), s.ToVerify > 0),
				new("walkIns",  AskText.Of("زيارات فورية", "Walk-ins"),         N(s.WalkIns)),
				// ONE TILE, NOT TWO. The average and the longest are read together — "eight on
				// average, forty at worst" is the sentence a desk actually says — and splitting them
				// left thirteen tiles, which is six, six and one orphan on a row of its own.
				new("wait",     AskText.Of("الانتظار: متوسط / أطول", "Wait: average / longest"),
					Span(s.AvgWaitMinutes) + " / " + Span(s.MaxWaitMinutes), s.MaxWaitMinutes >= LongWait),
				new("admitted", AskText.Of("منوَّمون", "Admitted"),              N(s.Admitted)),
				new("inEmergency", AskText.Of("في الطوارئ", "In emergency"),    N(s.InEmergency)),
			};

			var findings = new List<PageFinding>();

			if (s.ToVerify > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"سيصل إلى الطبيب بلا تحقُّق مؤكَّد من التغطية: {PageSay.Ar(s.ToVerify, PageSay.Patients)}. التحقق قبل الدخول، لا بعده.",
					$"Will reach the doctor with no confirmed coverage: {PageSay.En(s.ToVerify, "patient", "patients")}. Verify before they go in, not after.")));

			if (s.Late > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تجاوزوا موعدهم بأكثر من {PageSay.Wait(HospitalFrontDeskRules.LateAfterMinutes).Ar}: {PageSay.Ar(s.Late, PageSay.Patients)}.",
					$"More than {PageSay.Wait(HospitalFrontDeskRules.LateAfterMinutes).En} past their appointment time: {PageSay.En(s.Late, "patient", "patients")}.")));

			if (s.MaxWaitMinutes is int mx && mx >= LongWait)
				findings.Add(new PageFinding(AskText.Of(
					$"أطول انتظار الآن {PageSay.Wait(mx).Ar}.",
					$"The longest wait right now is {PageSay.Wait(mx).En}.")));

			// AN ALLERGY ON THE BOARD IS NOT A COUNT, IT IS A WARNING. The desk already shows it per
			// row; said here because a report that lists waits and omits this reads as "nothing else
			// to know". No name — the row carries that.
			int allergic = board.Count(r => r.Flags?.Allergies is { Length: > 0 }
				&& r.Stage is HospitalDeskStage.Waiting or HospitalDeskStage.Expected);
			if (allergic > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{allergic} ممن لم يدخلوا بعد على ملفّهم تحسُّس مسجَّل.",
					$"{allergic} who have not yet gone in carry a recorded allergy.")));

			var full = clinics.Where(c => c.FreeLeft == 0).ToList();
			if (full.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{full.Count} من العيادات لم يبقَ فيها موعد شاغر اليوم، فالزيارة الفورية فيها مرفوضة.",
					$"{full.Count} clinics have no free slot left today, so a walk-in there will be refused.")));

			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا شيء يستدعي تدخُّلًا الآن: لا متأخرين، ولا حالة بلا تحقُّق من التغطية.",
					"Nothing needs a hand right now: nobody late, and no one without verified coverage."), false));

			// ZERO IS A DIFFERENT SENTENCE, NOT A DIFFERENT NUMBER.
			//
			// «في الطابور الآن لا مرضى، ومع الأطباء لا مرضى، ويُنتظر وصول لا مرضى» is what the one
			// template produced on a quiet morning, and the third clause is not Arabic anybody
			// would say — "the arrival of no patients is expected". The counted noun is right; the
			// frame around it is what has to change when the count is none. Seen in a screenshot
			// of the live panel, which is the only place a sentence like this is ever read.
			string Queue(int n, string hasSome, string hasNone) =>
				n == 0 ? hasNone : hasSome + " " + PageSay.Ar(n, PageSay.Patients);

			var spoken = AskText.Of(
				Queue(s.WaitingNow, "في الطابور الآن", "لا أحد في الطابور الآن")
					+ "، " + Queue(s.WithDoctor, "ومع الأطباء", "ولا أحد مع الأطباء")
					+ "، " + Queue(s.Expected, "ويُنتظر وصول", "ولا يُنتظر وصول أحد") + "."
					+ (s.AvgWaitMinutes is int a1 ? $" متوسط الانتظار {PageSay.Wait(a1).Ar}." : "")
					+ (s.ToVerify > 0 ? $" وبلا تحقُّق من التغطية {PageSay.Ar(s.ToVerify, PageSay.Patients)}." : ""),
				$"{s.WaitingNow} are waiting, {s.WithDoctor} are with a doctor, and {s.Expected} are still expected."
					+ (s.AvgWaitMinutes is int a2 ? $" The average wait is {PageSay.Wait(a2).En}." : "")
					+ (s.ToVerify > 0 ? $" {s.ToVerify} have no verified coverage." : ""));

			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalAppointments", "HospitalPatients", "HospitalPatientPolicies" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
					// Complete is computed from RowsWithheld; the desk sees its whole board, so nothing
					// is withheld and nothing needs saying.
				},
			};
		}

		/// Where "a long wait" starts. One number, named, so it is argued with rather than guessed at.
		private const int LongWait = 45;

		// =========================================================================================
		// «قائمة المرضى» — TODAY'S BOARD, NOT THE REGISTER.
		//
		// The owner asked for it and was refused, and the refusal came from the right place for the
		// wrong reason: the patient REGISTER is deliberately closed to the assistant until the
		// permission model carries a treating relationship. But a receptionist saying "the patients"
		// means the people in front of them, and those rows are already on this screen, already read
		// under hospital:read, already drawn by the service this page calls.
		//
		// So this answers from the BOARD and says so out loud in its own note. It can never become a
		// way to walk the register: BoardAsync is keyed by today's date and this company, and there
		// is no parameter here that could widen it.
		//
		// NO CLINICAL DETAIL. The stage, the queue number, the doctor and the wait are administrative
		// — what the desk needs to run a queue. An allergy flag, which the board itself shows on the
		// row, is NOT repeated here: a list read aloud across a counter is not where that belongs.
		// =========================================================================================
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;

			// p137: «آخر قراءات المريض المنزلية MRN-…» — a patient's home readings, from any hospital screen, under the trend's
			// own gates (clinical read and the file's gate) and its access line.
			if (await HospitalHomeReadingAnswers.AnswerAsync(_sp, ctx, question, ct) is PageAnswer home) return home;
			// p138: «هل جهاز التحاليل متصل؟» — the device ports, the interfaces screen's own read under its own right
			if (await HospitalListenerAnswers.AnswerAsync(_sp, ctx, question, ct) is PageAnswer ports) return ports;

			// «في حاجة محتاجة مني؟» — ANSWERED FROM THE SCREEN'S OWN FINDINGS.
			//
			// It is the question a desk asks between patients, and the report already works out the
			// answer exactly: who is late, who has no verified coverage, which clinic has no slot
			// left. Left to the model with the board in front of it, it replied «هذا خارج ما أراه
			// على هذه الشاشة» three runs in a row — the figures were there and it could not see
			// that they answered the question. Stated as findings it only has to read them.
			if (AskVocabulary.Of(AskVocabulary.NeedsAttention).Any(p => ArabicLexicon.Weigh(said, p) > 0))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention).Select(f => Say(f.Text)).ToList();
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

			// «مين الدكتور الموجود دلوقتي؟» — THE CLINIC BOARD ANSWERS IT EXACTLY. Asked before the
			// patient board because the two share words («مين موجود») and the doctor question is
			// the more specific of the two.
			if (AskVocabulary.Of(AskVocabulary.DoctorsToday).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return await DoctorsAsync(ctx, question, ct);

			// «دكتور احمد زكريا» — A QUESTION THAT NAMES A DOCTOR IS A QUESTION ABOUT HIM.
			//
			// The owner asked for a doctor by name from this desk and was told, in effect, that
			// there was nothing — «لا مواعيد اليوم» — while د. أحمد زكريا was sitting in
			// paediatrics with his clinic open, and the very next question, «قائمة الاطباء»,
			// listed him. The name in the question was simply dropped, and each screen answered
			// with its own figures — this layer’s oldest defect, a true sentence about a question
			// nobody asked.
			//
			// NOTHING IS CLAIMED ON THE WORD «دكتور» ALONE. The question has to carry the name
			// of somebody this company actually has, which is evidence and not a guess, so a
			// sentence about doctors in general still reaches the list above and an instruction
			// («احجز عند د. احمد») is still weighed as an act long before this runs.
			var named = await DoctorsAsync(ctx, question, ct, onlyIfNamed: true);
			if (named != null) return named;

			// NOT THE BOARD? THEN IT MAY BE A PERSON — and the desk looks people up all day.
			//
			// This used to `return null`, and that was the defect the owner called sabotage: on the
			// busiest screen in the system, «بيانات سالم» reached nothing at all. The desk's own
			// search box, two inches away on the same screen and behind the same permission, finds
			// him immediately. An assistant that refuses what the screen beside it hands over is
			// not being careful; it is being useless, and it teaches people the thing does not work.
			if (!AskVocabulary.Of(AskVocabulary.BoardToday).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return await WhoAsync(ctx, question, ct);

			var desk = Desk(_sp);
			var now = DateTime.UtcNow;
			var (today, minute, _) = Clock(now);
			var board = await desk.BoardAsync(ctx, today, minute, now, ct);

			// The order the desk works in: who is with a doctor, who is waiting, who is still to come.
			static int Rank(string stage) => stage switch
			{
				HospitalDeskStage.WithDoctor => 0,
				HospitalDeskStage.Waiting => 1,
				HospitalDeskStage.Expected => 2,
				HospitalDeskStage.Done => 3,
				_ => 4,
			};
			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			static string StageWord(string stage, bool ar) => stage switch
			{
				HospitalDeskStage.WithDoctor => ar ? "مع الطبيب" : "with the doctor",
				HospitalDeskStage.Waiting => ar ? "ينتظر" : "waiting",
				HospitalDeskStage.Expected => ar ? "لم يصل بعد" : "not arrived yet",
				HospitalDeskStage.Done => ar ? "انتهت زيارته" : "finished",
				HospitalDeskStage.NoShow => ar ? "لم يحضر" : "no-show",
				HospitalDeskStage.Cancelled => ar ? "ملغى" : "cancelled",
				_ => stage,
			};

			var people = board
				.OrderBy(r => Rank(r.Stage)).ThenBy(r => r.A.StartMinute)
				.Select(r => new PagePerson(
					Name: isAr ? r.A.PatientName : (r.A.PatientNameEn ?? r.A.PatientName),
					Detail: string.Join(" · ", new[]
					{
						r.A.QueueNumber is int qn ? (isAr ? $"الدور {qn}" : $"queue {qn}") : null,
						StageWord(r.Stage, isAr),
						Hhmm(r.A.StartMinute),
						isAr ? r.Doctor : (r.DoctorEn ?? r.Doctor),
						r.WaitMinutes is int w && w > 0 ? (isAr ? $"انتظر {w} د" : $"waited {w}m") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: r.A.PatientPhoto ?? string.Empty,
					Initials: HospitalUi.Initials(r.A.PatientName),
					Url: "/Hospital/FrontDesk"))
				.ToList();

			int here = board.Count(r => r.Stage is HospitalDeskStage.Waiting or HospitalDeskStage.WithDoctor);

			// THE DERIVED FACTS ARE COMPUTED HERE, NOT LEFT TO THE MODEL.
			//
			// Asked «مين أطول واحد فيهم؟» the model compared two wait times and named the wrong
			// person — twice. That is not a prompt that needs tuning; a 4B at Q4 is unreliable at
			// arithmetic over rows and no amount of instruction fixes it. But the desk's own service
			// already knows the answer exactly, so the comparison is done in C# and STATED as a
			// line of the data. The model's job drops from "work it out" to "read it back", which
			// is the one thing it is reliably good at.
			//
			// Every superlative a desk actually asks for belongs here for the same reason: longest
			// wait, next in line, who is overdue. Each one added is a question the assistant answers
			// exactly instead of plausibly.
			var waiting = board
				.Where(r => r.Stage == HospitalDeskStage.Waiting && r.WaitMinutes is int)
				.OrderByDescending(r => r.WaitMinutes!.Value).ToList();
			var facts = new List<string>();
			if (waiting.Count > 0)
			{
				var top = waiting[0];
				facts.Add(isAr
					? $"أطول انتظار: {top.A.PatientName} — {PageSay.Wait(top.WaitMinutes!.Value).Ar}."
					: $"Longest wait: {NameEnOf(top)} — {PageSay.Wait(top.WaitMinutes!.Value).En}.");
				if (waiting.Count > 1)
				{
					var least = waiting[^1];
					facts.Add(isAr
						? $"أقصر انتظار: {least.A.PatientName} — {PageSay.Wait(least.WaitMinutes!.Value).Ar}."
						: $"Shortest wait: {NameEnOf(least)} — {PageSay.Wait(least.WaitMinutes!.Value).En}.");
				}
			}
			var next = board.FirstOrDefault(r => r.Stage == HospitalDeskStage.Expected);
			if (next != null)
				facts.Add(isAr
					? $"التالي المنتظر وصوله: {next.A.PatientName}، موعده {Hhmm(next.A.StartMinute)}."
					: $"Next expected to arrive: {NameEnOf(next)}, due {Hhmm(next.A.StartMinute)}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = people.Count == 0
					? AskText.Of("لا أحد على لوحة اليوم.", "Nobody is on today's board.")
					: AskText.Of(
						$"{people.Count} على لوحة اليوم، منهم {here} داخل المستشفى الآن.",
						$"{people.Count} on today's board, {here} of them in the building now."),
				// THE NOTE SAYS WHAT THIS LIST IS, AND NOTHING ABOUT GOING ELSEWHERE.
				// It used to end "to search the register use the desk's own patient search" —
				// telling the person to walk to a box they were already talking to. An answer whose
				// advice is "ask somewhere else" is a refusal wearing a suggestion's clothes, and
				// the register is now answered right here (Who below).
				Notes = AskText.Of(
					"هذه لوحة اليوم — من له موعد اليوم في هذه الشركة — وليست سجل المرضى كله."
					+ " اسألني عن أي مريض بالاسم أو رقم الملف أو الرقم المدني وأعرضه لك.",
					"This is today's board — whoever has an appointment today in this company — not the"
					+ " whole patient register. Ask me for any patient by name, file number or civil"
					+ " id and I will show them."),
				People = people,
			};
		}

		/// <summary>Who is running a clinic today, and where each of them stands.</summary>
		/// <remarks>
		/// From HospitalOutpatientService.BoardAsync — the clinics screen's own call, so the
		/// assistant and the screen can never disagree. It states the three things a desk actually
		/// needs: who works today, who is with a patient right now, and who is running behind.
		///
		/// It answers even when nobody is working, because "no clinic is running" is the answer to
		/// that question and silence is not.
		/// </remarks>
		/// <summary>This desk holds the doctors, so a sentence naming one of them is its own.</summary>
		public async Task<bool> ClaimsAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return false;

			// LOOKED UP FOR REAL, never guessed from the word «دكتور». The claim is only allowed to
			// outrank the router because it rests on a record this company actually has.
			var now = DateTime.UtcNow;
			var (today, minute, _) = Clock(now);
			var cards = await _sp.GetRequiredService<HospitalOutpatientService>()
				.BoardAsync(ctx, today, minute, now, ct);
			return WhoWasNamed(cards, question) != null;
		}

		/// <summary>The doctor this sentence names, or null when it names none of ours.</summary>
		/// <remarks>
		/// THE WHOLE NAME, OR AT LEAST TWO OF ITS WORDS, AND NOTHING LOOSER — because the wrong
		/// answer here is not "I did not find him", it is confident information about a DIFFERENT
		/// doctor. «احمد» alone is three of the ten people on this board; «احمد زكريا» is one.
		/// So a single matching word is treated as naming nobody, and the question falls through to
		/// whatever would have answered it before.
		///
		/// BOTH SPELLINGS ARE TRIED, because the desk is bilingual and the person typing is not
		/// obliged to use the same script the record was entered in. The comparison goes through
		/// ArabicText.Words — the product’s one folding — so «أحمد» and «احمد» are the same word
		/// here exactly as they are everywhere else.
		/// </remarks>
		private static HospitalClinicCard? WhoWasNamed(IReadOnlyList<HospitalClinicCard> cards, string? question)
		{
			var asked = new HashSet<string>(ArabicText.Words(question), StringComparer.Ordinal);
			if (asked.Count == 0) return null;

			// NOT PART OF ANYBODY’S NAME. A title is how you address a person, not who they are, and
			// counting «دكتور» as a matched word would make every doctor match every question.
			static bool IsTitle(string w) => w is "د" or "دكتور" or "الدكتور" or "دكتوره" or "دكتورة"
				or "طبيب" or "الطبيب" or "استاذ" or "dr" or "doctor" or "prof" or "professor";

			HospitalClinicCard? best = null;
			int bestHits = 0;
			foreach (var c in cards)
				foreach (var spelling in new[] { c.Practitioner.Row.Name, c.Practitioner.Row.NameEn })
				{
					var words = ArabicText.Words(spelling).Where(w => !IsTitle(w)).ToList();
					if (words.Count == 0) continue;
					int hits = words.Count(asked.Contains);

					// A ONE-WORD NAME IS NAMED BY ITS ONE WORD; everything else needs two, so a shared
					// first name cannot answer for the wrong person.
					int enough = words.Count == 1 ? 1 : 2;
					if (hits < enough || hits <= bestHits) continue;
					best = c;
					bestHits = hits;
				}
			return best;
		}

		/// <summary>The clinic board — all of it, or the one doctor the question named.</summary>
		/// <param name="onlyIfNamed">
		/// TRUE when the sentence has not asked about doctors in general and is only being examined
		/// for a name. Then an unmatched question answers NOTHING rather than the whole board: a
		/// list of ten doctors is not an answer to a question about one, and handing it back would
		/// be the same defect this method was changed to fix.
		/// </param>
		private async Task<PageAnswer?> DoctorsAsync(BusinessContext ctx, string question,
			CancellationToken ct, bool onlyIfNamed = false)
		{
			var now = DateTime.UtcNow;
			var (today, minute, _) = Clock(now);
			var cards = await _sp.GetRequiredService<HospitalOutpatientService>()
				.BoardAsync(ctx, today, minute, now, ct);
			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// Working today first, and among them whoever has somebody in the room.
			var ordered = cards
				.OrderByDescending(c => c.WorksToday)
				.ThenByDescending(c => c.Current != null)
				.ThenByDescending(c => c.Waiting.Count)
				.ToList();

			// ---- did the question name one of them? ------------------------------------------
			var one = WhoWasNamed(ordered, question);
			if (one == null && onlyIfNamed) return null;
			if (one != null) ordered = new List<HospitalClinicCard> { one };

			string Name(HospitalPractitionerView d) =>
				isAr ? d.Row.Name : (string.IsNullOrWhiteSpace(d.Row.NameEn) ? d.Row.Name : d.Row.NameEn!);

			// THE CHIPS UNDER A DOCTOR'S OWN PHOTOGRAPH, IN WORDS THAT FIT WHOEVER IS IN IT.
			// They used to read «عيادته مفتوحة»، «لا يعمل اليوم»، «متأخر 20 د»، «كشف 3» — every one
			// of them masculine, printed under the names and faces of four women on the live board.
			// Nothing here can inflect: HospitalPractitioner carries no gender, and its EmployeeId
			// is nullable, so a locum has no employee row to borrow one from. So the words name a
			// state instead of a person — «العيادة مفتوحة»، «لا دوام اليوم»، «تأخير …» — which is
			// correct for anyone and needed no column. «كشف 3» was also ungrammatical as a count.
			var people = ordered.Select(c => new PagePerson(
				Name: Name(c.Practitioner),
				Detail: string.Join(" · ", new[]
				{
					isAr
						? (c.Practitioner.Department?.Name ?? c.Practitioner.Row.Title)
						: (c.Practitioner.Department?.NameEn ?? c.Practitioner.Department?.Name ?? c.Practitioner.Row.TitleEn ?? c.Practitioner.Row.Title),
					c.Practitioner.ClinicRoomNumber is string room && room.Length > 0
						? (isAr ? $"غرفة {room}" : $"room {room}") : null,
					!c.WorksToday
						? (isAr ? "لا دوام اليوم" : "not working today")
						: c.Current != null
							? (isAr ? $"مع {c.Current.PatientName}" : $"with {c.Current.PatientNameEn}")
							: (isAr ? "العيادة مفتوحة" : "clinic open"),
					c.WorksToday && c.Waiting.Count > 0
						? (isAr ? $"{c.Waiting.Count} في الانتظار" : $"{c.Waiting.Count} waiting") : null,
					c.WorksToday && c.DelayMinutes > 0
						? (isAr ? $"تأخير {PageSay.Wait(c.DelayMinutes).Ar}" : $"{c.DelayMinutes}m behind") : null,
					c.Seen > 0 ? (isAr ? PageSay.Ar(c.Seen, PageSay.Exams) : $"{c.Seen} seen") : null,
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: c.Practitioner.PhotoPath ?? string.Empty,
				Initials: HospitalUi.Initials(c.Practitioner.Row.Name),
				Url: "/Hospital/Clinics"))
				.ToList();

			int working = ordered.Count(c => c.WorksToday);
			int inRoom = ordered.Count(c => c.Current != null);

			// A CLINIC IS NAMED SO THAT IT CANNOT BE READ AS A PERSON — see AppointmentsPage.Clinic,
			// which is where that rule lives because this screen and that one both say it.
			string Clinic(HospitalClinicCard c) => AppointmentsPage.Clinic(c, isAr);

			var facts = new List<string>();
			var late = ordered.Where(c => c.WorksToday && c.DelayMinutes > 0)
				.OrderByDescending(c => c.DelayMinutes).FirstOrDefault();
			if (late != null)
				facts.Add(isAr
					? $"أكثر العيادات تأخرًا: {Clinic(late)} — {PageSay.Wait(late.DelayMinutes).Ar}."
					: $"Furthest behind: {Clinic(late)} — {PageSay.Wait(late.DelayMinutes).En}.");
			var free = ordered.FirstOrDefault(c => c.WorksToday && c.Current == null && c.Waiting.Count == 0);
			if (free != null)
				facts.Add(isAr
					? $"{Clinic(free)} شاغرة الآن."
					: $"{Clinic(free)} is free right now.");

			// ONE DOCTOR GETS A SENTENCE ABOUT HIM, not a headcount of one. «طبيب واحد يعمل
			// اليوم» is a true answer to a question nobody asked; the person wanted to know where
			// he is and whether they can send somebody to him.
			if (one != null)
			{
				var card = people[0];
				return new PageAnswer
				{
					Answered = true,
					Facts = facts,
					Spoken = AskText.Of($"{card.Name} — {card.Detail}.", $"{card.Name} — {card.Detail}."),
					People = people,
				};
			}

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				// THE NUMBER GOVERNS THE NOUN, AND ZERO IS NOT A NUMBER YOU SAY.
				// This printed «منهم 0 مع مريض الآن» on the live board, and would have said
				// «3 طبيبًا» (the 11+ form on a 3) the moment three clinics were open. The verb
				// LEADS here on purpose: a Fusha verb before its subject stays singular whatever
				// the count follows, so «يعمل اليوم طبيب واحد» and «يعمل اليوم 11 طبيبًا» are both
				// right without a second sentence shape.
				Spoken = working == 0
					? AskText.Of($"لا توجد عيادة تعمل اليوم، وفي النظام {PageSay.Ar(people.Count, PageSay.Doctors)}.",
						$"No clinic is running today, out of {PageSay.En(people.Count, "registered doctor", "registered doctors")}.")
					: AskText.Of(
						$"يعمل اليوم {PageSay.Ar(working, PageSay.Doctors)}، "
						+ (inRoom == 0 ? "ولا أحد منهم مع مريض الآن." : $"منهم {PageSay.Ar(inRoom, PageSay.Doctors)} مع مريض الآن."),
						$"{PageSay.En(working, "doctor", "doctors")} {(working == 1 ? "is" : "are")} working today, "
						+ (inRoom == 0 ? "none of them with a patient right now." : $"{inRoom} of them with a patient now.")),
				People = people,
			};
		}

		/// <summary>Somebody by name, file number, civil id or phone — the desk's own search.</summary>
		/// <remarks>
		/// THE SAME CALL THE SCREEN'S SEARCH BOX MAKES, under the same permission this page already
		/// resolved (hospital:read, which is what HospitalController.FrontDesk itself requires). So
		/// this opens nothing: it reaches exactly the rows the person is already looking at a box for.
		///
		/// ADMINISTRATIVE ONLY, AND THAT LINE IS REAL. Name, file number, age, phone and whether
		/// they have an appointment today is the administrative file — what the reception role
		/// exists to read. Diagnoses, results and notes are clinical content behind `clinical-read`
		/// and they are NOT here, and must never be added here: this method is gated as a desk read.
		///
		/// It runs LAST, after the board and the findings, so a word that is also a board phrase is
		/// never mistaken for somebody's name.
		/// </remarks>
		private async Task<PageAnswer?> WhoAsync(BusinessContext ctx, string question, CancellationToken ct)
		{
			// The words that are never part of a name — the same subtraction the acts use, so
			// «ابحث عن المريض سالم» searches for سالم and not for the sentence.
			var drop = AskVocabulary.NotANameStems();
			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			var typed = string.Join(" ", kept).Trim();
			// Two letters is not a name; below that the desk's score matches half the register.
			if (typed.Length < 2) return null;

			var now = DateTime.UtcNow;
			var (today, _, _) = Clock(now);
			var hits = await Desk(_sp).SearchAsync(ctx, typed, today, 12, ct);
			if (hits.Count == 0) return null;   // nothing found is not an answer; let the next layer try

			// TWO WORDS MEAN BOTH WORDS. «أحمد زكريا» came back with every أحمد in the register —
			// five people with five different names, listed as though they shared one. The desk's
			// score is tolerant on purpose and that is right for a search box somebody is watching;
			// read out as an answer it states something false. Narrowed only when something
			// survives, so this removes noise and never the answer.
			var want = ArabicText.Fold(typed).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count > 1)
			{
				var exactly = hits.Where(h =>
				{
					var have = (ArabicText.Fold(h.Name) + " " + ArabicText.Fold(h.NameEn ?? ""))
						.Split(' ', StringSplitOptions.RemoveEmptyEntries)
						.Select(ArabicLexicon.NameSafeStem)
						.ToHashSet(StringComparer.Ordinal);
					return want.All(have.Contains);
				}).ToList();
				if (exactly.Count > 0) hits = exactly;
			}

			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var people = hits.Select(h => new PagePerson(
				Name: isAr ? h.Name : (string.IsNullOrWhiteSpace(h.NameEn) ? h.Name : h.NameEn!),
				Detail: string.Join(" · ", new[]
				{
					h.Mrn,
					h.Age is int a ? (isAr ? $"{a} سنة" : $"age {a}") : null,
					h.Phone,
					h.TodayStatus == null
						? (isAr ? "لا موعد اليوم" : "no appointment today")
						: (isAr ? "له موعد اليوم" : "has an appointment today")
						  + (h.QueueNumber is int q ? (isAr ? $" · الدور {q}" : $" · queue {q}") : ""),
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: h.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(h.Name),
				Url: "/Hospital/Patient/" + h.PatientId.ToString(CultureInfo.InvariantCulture)))
				.ToList();

			return new PageAnswer
			{
				Answered = true,
				Spoken = people.Count == 1
					? AskText.Of($"{hits[0].Name} — ملف {hits[0].Mrn}.", $"{people[0].Name} — file {hits[0].Mrn}.")
					: AskText.Of($"يطابقون «{typed}»: {PageSay.Ar(people.Count, PageSay.Patients)}.",
						$"{PageSay.En(people.Count, "patient", "patients")} match “{typed}”."),
				Notes = AskText.Of(
					"هذه بيانات الملف الإدارية. محتوى الملف الطبي يُفتح من صفحة المريض بصلاحيته.",
					"These are the administrative file details. The clinical content opens from the"
					+ " patient's own page, under its own permission."),
				People = people,
			};
		}

		/// The patient's English name when there is one — the board row carries both.
		private static string NameEnOf(HospitalDeskRow r) =>
			string.IsNullOrWhiteSpace(r.A.PatientNameEn) ? r.A.PatientName : r.A.PatientNameEn;

		/// A localized string in the reader's language, for a fact being written into the data.
		private static string Say(AskText? t) => t == null ? "" : t.ForCulture(CultureInfo.CurrentUICulture);

		private static string Hhmm(int minute) =>
			(minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);
	}
}
