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
	// THE APPOINTMENT BOOK — the one screen in the hospital where the question has a DATE in it.
	//
	// WHY THIS IS NOT THE FRONT DESK AGAIN. The desk's assistant answers about NOW: who is waiting,
	// who is with a doctor, who has not turned up. The book answers about a DAY, and the day is
	// usually not today — «كام موعد بكرة؟», «مين عند د. أحمد يوم الخميس؟». A page that quietly
	// answered every one of those with today's figures would be wrong in a way nobody would catch,
	// because the numbers would look perfectly reasonable.
	//
	// SO THE DAY IS READ OUT OF THE SENTENCE AND THEN SAID BACK. Every answer names the day it is
	// about, in words, even when that day is today. An assistant that answers a question about
	// Thursday without mentioning Thursday has told you something true about the wrong thing.
	//
	// THE GAPS ARE THE POINT. A desk looks at this screen to find room for somebody, so "fourteen
	// booked" is half an answer: the useful half is which clinics still have space and which are
	// full. Both are computed here, from the same schedule loader the grid itself draws from.
	// =================================================================================================
	public sealed class AppointmentsPage : IPageAi
	{
		public const string PageKey = "hospital.appointments";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public AppointmentsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("المواعيد", "Appointments");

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
		private static readonly Screen Me = Screen.At("Hospital", "Appointments");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.ApptBook, AskVocabulary.ApptFree };

		internal static HospitalOutpatientService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalOutpatientService>(sp);

		internal static AskText StatusText(string status) => status switch
		{
			HospitalAppointmentStatus.Booked => AskText.Of("محجوز ولم يُسجَّل وصول", "booked, not yet arrived"),
			HospitalAppointmentStatus.Arrived => AskText.Of("في الانتظار", "arrived and waiting"),
			HospitalAppointmentStatus.InRoom => AskText.Of("مع الطبيب", "with the doctor"),
			HospitalAppointmentStatus.Done => AskText.Of("انتهت الزيارة", "finished"),
			HospitalAppointmentStatus.NoShow => AskText.Of("عدم حضور", "no-show"),
			HospitalAppointmentStatus.Cancelled => AskText.Of("ملغى", "cancelled"),
			_ => AskText.Of(status, status),
		};

		internal static string Hhmm(int minute) =>
			(minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);

		// -----------------------------------------------------------------------------------------
		// WHICH DAY
		// -----------------------------------------------------------------------------------------

		/// <summary>The day the sentence is about, and the words to say it back with.</summary>
		/// <remarks>
		/// DELIBERATELY SMALL, AND DELIBERATELY NOT A DATE PARSER. It understands today, tomorrow,
		/// yesterday, the day after tomorrow, a weekday name, and a written date — because those are
		/// what a desk says. It does NOT guess at anything else: an unrecognised sentence is about
		/// TODAY, which is the day the screen opens on, so the worst case is the same answer the
		/// person would have got by looking at the screen rather than a confident answer about a
		/// day nobody mentioned.
		///
		/// A WEEKDAY MEANS THE NEXT ONE. «الخميس» said on a Tuesday is this week's Thursday; said on
		/// a Friday it is next week's. Nobody at a desk means a Thursday that has already gone.
		/// </remarks>
		internal static (DateTime Day, AskText Said) DayIn(string question, DateTime today)
		{
			var said = ArabicLexicon.Said(question);

			bool Says(params string[] words) => words.Any(w => ArabicLexicon.Weigh(said, w) > 0);

			// THE LONGER PHRASE FIRST. «بعد بكرة» CONTAINS «بكرة», so asked in the other order it was read
			// as tomorrow — a booking (or a leave) silently one day early.
			if (Says("بعد بكرة", "بعد بكره", "بعد غد", "day after tomorrow"))
				return (today.AddDays(2), AskText.Of("بعد غد", "the day after tomorrow"));
			if (Says("بكرة", "بكره", "غدا", "غدًا", "tomorrow"))
				return (today.AddDays(1), AskText.Of("غدًا", "tomorrow"));
			if (Says("امبارح", "امس", "البارحة", "yesterday"))
				return (today.AddDays(-1), AskText.Of("أمس", "yesterday"));

			// a written date: 12/3, 12-3-2026, 2026-03-12 — read off the RAW sentence, because the
			// folder turns a separator into a space and 12/3 into two numbers
			var m = System.Text.RegularExpressions.Regex.Match(question ?? "",
				@"(\d{1,4})\s*[/\-\.]\s*(\d{1,2})(?:\s*[/\-\.]\s*(\d{1,4}))?");
			if (m.Success && TryDate(m, today, out var exact))
				return (exact, AskText.Of(exact.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					exact.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

			foreach (var (dow, ar, en, sayAr, sayEn) in Weekdays)
				if (Says(ar) || Says(en))
				{
					int ahead = ((int)dow - (int)today.DayOfWeek + 7) % 7;
					if (ahead == 0) ahead = 7;   // «الخميس» on a Thursday means the next one
					return (today.AddDays(ahead), AskText.Of(sayAr, sayEn));
				}

			return (today, AskText.Of("اليوم", "today"));
		}

		private static bool TryDate(System.Text.RegularExpressions.Match m, DateTime today, out DateTime day)
		{
			day = today;
			int a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
			int b = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
			int? c = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : null;
			try
			{
				if (a > 31) { day = new DateTime(a, b, c ?? 1); return c != null; }   // 2026-03-12
				int year = c is int y ? (y < 100 ? 2000 + y : y) : today.Year;
				day = new DateTime(year, b, a);                                        // 12/3 → day/month
				return true;
			}
			catch (ArgumentOutOfRangeException) { return false; }
		}

		/// <summary>How a weekday is TYPED, and separately how the product SAYS it back.</summary>
		/// <remarks>
		/// THESE ARE TWO DIFFERENT JOBS AND THEY WERE ONE COLUMN. Matching has to accept what people
		/// actually type — «الاحد» and «الاربعاء» without the hamza, which is how a keyboard at a
		/// counter produces them — so the matching column is deliberately unpointed. But the same
		/// string was then printed back in the plan, and the assistant answered «إلى الاحد الساعة
		/// 11:00»: it had quietly adopted the person's spelling as its own. The product writes
		/// Fusha; what it recognises is a separate question from what it says.
		///
		/// The English half had the same fault for the same reason: «moves to sunday» is the
		/// matching token printed as prose.
		/// </remarks>
		private static readonly (DayOfWeek D, string Ar, string En, string SayAr, string SayEn)[] Weekdays =
		{
			(DayOfWeek.Saturday,  "السبت",    "saturday",  "السبت",    "Saturday"),
			(DayOfWeek.Sunday,    "الاحد",    "sunday",    "الأحد",    "Sunday"),
			(DayOfWeek.Monday,    "الاثنين",  "monday",    "الاثنين",  "Monday"),
			(DayOfWeek.Tuesday,   "الثلاثاء", "tuesday",   "الثلاثاء", "Tuesday"),
			(DayOfWeek.Wednesday, "الاربعاء", "wednesday", "الأربعاء", "Wednesday"),
			(DayOfWeek.Thursday,  "الخميس",   "thursday",  "الخميس",   "Thursday"),
			(DayOfWeek.Friday,    "الجمعة",   "friday",    "الجمعة",   "Friday"),
		};

		// -----------------------------------------------------------------------------------------

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;
			var (today, _, _) = FrontDeskPage.Clock(now);
			var day = await Svc(_sp).DayAsync(ctx, today, ct);

			int booked = day.Count(a => a.Status == HospitalAppointmentStatus.Booked);
			int arrived = day.Count(a => a.Status == HospitalAppointmentStatus.Arrived);
			int inRoom = day.Count(a => a.Status == HospitalAppointmentStatus.InRoom);
			int done = day.Count(a => a.Status == HospitalAppointmentStatus.Done);
			int noShow = day.Count(a => a.Status == HospitalAppointmentStatus.NoShow);
			int newVisits = day.Count(a => a.VisitType == HospitalVisitTypes.New);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("all", AskText.Of("مواعيد اليوم", "Appointments today"), N(day.Count)),
				new("booked", AskText.Of("لم يصلوا بعد", "Not arrived yet"), N(booked)),
				new("arrived", AskText.Of("وصلوا وينتظرون", "Arrived and waiting"), N(arrived), arrived > 0),
				new("inRoom", AskText.Of("مع الأطباء", "With a doctor"), N(inRoom)),
				new("done", AskText.Of("انتهت زياراتهم", "Finished"), N(done)),
				new("noShow", AskText.Of("لم يحضروا", "No-shows"), N(noShow), noShow > 0),
				new("new", AskText.Of("زيارات أولى", "First visits"), N(newVisits)),
			};

			var findings = new List<PageFinding>();
			if (noShow > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"لم يحضروا اليوم: {PageSay.Ar(noShow, Slots)} — أماكنهم شاغرة ويمكن إعطاؤها لغيرهم.",
					$"No-shows today: {PageSay.En(noShow, "appointment", "appointments")} — their slots are free and can go to somebody else.")));
			// THE LATE-RUNNING CLINIC IS THE FINDING A BOOK CLERK ACTS ON: it is who they have to
			// warn, and which slots they should stop selling.
			var cards = await Svc(_sp).BoardAsync(ctx, today, FrontDeskPage.Clock(now).NowMinute, now, ct);
			var behind = cards.Where(c => c.WorksToday && c.DelayMinutes > 0)
				.OrderByDescending(c => c.DelayMinutes).ToList();
			if (behind.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"متأخرة عن مواعيدها: {PageSay.Ar(behind.Count, Clinics)}؛ أكثرها {Clinic(behind[0], true)} بـ{PageSay.Wait(behind[0].DelayMinutes).Ar}.",
					$"Running behind: {PageSay.En(behind.Count, "clinic", "clinics")}; the worst is {Clinic(behind[0], false)} by {PageSay.Wait(behind[0].DelayMinutes).En}.")));
			var free = cards.Where(c => c.WorksToday && c.Current == null && c.Waiting.Count == 0).ToList();
			if (free.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"فارغة الآن ويمكن تحويل مريض إليها: {PageSay.Ar(free.Count, Clinics)} — منها {Clinic(free[0], true)}.",
					$"Free right now and able to take somebody: {PageSay.En(free.Count, "clinic", "clinics")} — among them {Clinic(free[0], false)}."), false));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"اليوم ماشٍ كما هو مخطط: لا عيادة متأخرة ولا موعد ضائع.",
					"The day is running to plan: no clinic behind and no appointment lost."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"اليوم {PageSay.Ar(day.Count, Slots)}: {PageSay.Ar(done, Slots)} انتهت، و{PageSay.Ar(arrived + inRoom, Slots)} في العيادات، و{PageSay.Ar(booked, Slots)} لم تصل بعد.",
					$"{PageSay.En(day.Count, "appointment", "appointments")} today: {done} finished, {arrived + inRoom} in the clinics, {booked} not arrived yet."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalAppointments", "HospitalPractitioners", "HospitalDepartments" },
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

			bool asksBook = AskVocabulary.Of(AskVocabulary.ApptBook).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksFree = AskVocabulary.Of(AskVocabulary.ApptFree).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksBook && !asksFree) return null;

			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var (day, dayWord) = DayIn(question, today);

			// WHICH CLINIC IS FREE — asked about TODAY only, because "free" is a statement about a
			// doctor who is in the building right now. Asked about another day it would mean
			// "has space in the grid", which is a different question this does not pretend to answer.
			if (asksFree && day == today)
			{
				var cards = await svc.BoardAsync(ctx, today, minute, now, ct);
				var working = cards.Where(c => c.WorksToday).ToList();
				var people = working
					.OrderBy(c => c.Waiting.Count).ThenBy(c => c.DelayMinutes)
					.Select(c => new PagePerson(
						Name: Name(c.Practitioner, isAr),
						Detail: string.Join(" · ", new[]
						{
							c.Practitioner.Department?.Name,
							c.Current == null ? (isAr ? "لا مريض الآن" : "nobody with them now")
								: (isAr ? $"مع {c.Current.PatientName}" : $"with {c.Current.PatientNameEn ?? c.Current.PatientName}"),
							c.Waiting.Count > 0 ? (isAr ? $"في الانتظار {PageSay.Ar(c.Waiting.Count, Slots)}" : $"{PageSay.En(c.Waiting.Count, "waiting", "waiting")}") : null,
							c.DelayMinutes > 0 ? (isAr ? $"تأخير {PageSay.Wait(c.DelayMinutes).Ar}" : $"behind by {PageSay.Wait(c.DelayMinutes).En}") : null,
						}.Where(x => !string.IsNullOrWhiteSpace(x))),
						Photo: c.Practitioner.PhotoPath ?? string.Empty,
						Initials: HospitalUi.Initials(c.Practitioner.Row.Name),
						Url: "/Hospital/Appointments")).ToList();

				var fs = new List<string>();
				var freest = working.FirstOrDefault(c => c.Current == null && c.Waiting.Count == 0);
				if (freest != null)
					fs.Add(isAr ? $"{Clinic(freest, true)} فارغة تمامًا الآن."
								: $"{Clinic(freest, false)} is completely free right now.");
				var worst = working.OrderByDescending(c => c.DelayMinutes).FirstOrDefault();
				if (worst != null && worst.DelayMinutes > 0)
					fs.Add(isAr ? $"أكثرها تأخرًا: {Clinic(worst, true)} — {PageSay.Wait(worst.DelayMinutes).Ar}."
								: $"Furthest behind: {Clinic(worst, false)} — {PageSay.Wait(worst.DelayMinutes).En}.");

				return new PageAnswer
				{
					Answered = true,
					Facts = fs,
					Spoken = people.Count == 0
						? AskText.Of("لا توجد عيادات تعمل اليوم.", "No clinics are working today.")
						: AskText.Of($"تعمل اليوم: {PageSay.Ar(people.Count, Clinics)}، مرتَّبة بالأقل انشغالًا.",
							$"{PageSay.En(people.Count, "clinic is", "clinics are")} working today, least busy first."),
					People = people,
				};
			}

			// THE DAY'S BOOK, narrowed to a doctor when the sentence names one.
			var rows = await svc.DayAsync(ctx, day, ct);
			var docs = await svc.PractitionersAsync(ctx, ct);
			var doctor = DoctorIn(said, docs);
			if (doctor != null) rows = rows.Where(a => a.PractitionerId == doctor.Row.ID).ToList();
			var byId = docs.ToDictionary(d => d.Row.ID);

			var list = rows.OrderBy(a => a.StartMinute).Take(30).Select(a => new PagePerson(
				Name: isAr ? a.PatientName : (string.IsNullOrWhiteSpace(a.PatientNameEn) ? a.PatientName : a.PatientNameEn),
				Detail: string.Join(" · ", new[]
				{
					Hhmm(a.StartMinute),
					byId.TryGetValue(a.PractitionerId, out var p) ? Name(p, isAr) : null,
					isAr ? StatusText(a.Status).Ar : StatusText(a.Status).En,
					a.QueueNumber is int q ? (isAr ? $"الدور {q}" : $"queue {q}") : null,
					a.VisitType == HospitalVisitTypes.New ? (isAr ? "زيارة أولى" : "first visit") : null,
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: a.PatientPhoto ?? string.Empty,
				Initials: HospitalUi.Initials(a.PatientName),
				Url: "/Hospital/Appointments?date=" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))).ToList();

			var facts = new List<string>();
			foreach (var st in new[] { HospitalAppointmentStatus.Booked, HospitalAppointmentStatus.Arrived,
									   HospitalAppointmentStatus.InRoom, HospitalAppointmentStatus.Done,
									   HospitalAppointmentStatus.NoShow })
			{
				int n = rows.Count(a => a.Status == st);
				if (n > 0) facts.Add(isAr
					? $"{StatusText(st).Ar}: {PageSay.Ar(n, Slots)}."
					: $"{StatusText(st).En}: {PageSay.En(n, "appointment", "appointments")}.");
			}
			if (rows.Count > list.Count)
				facts.Add(isAr ? $"معروض أمامك {PageSay.Ar(list.Count, Slots)} منها، بترتيب الوقت."
								: $"{PageSay.En(list.Count, "appointment is", "appointments are")} listed here, in time order.");

			// EVERY ANSWER NAMES ITS DAY, even when the day is today — see the file header.
			string who = doctor == null ? "" : (isAr ? $" عند {Name(doctor, true)}" : $" with {Name(doctor, false)}");
			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = rows.Count == 0
					? AskText.Of($"لا مواعيد{who} {dayWord.Ar}.", $"No appointments{who} {dayWord.En}.")
					: AskText.Of($"{dayWord.Ar}{who}: {PageSay.Ar(rows.Count, Slots)}.",
						$"{dayWord.En}{who}: {PageSay.En(rows.Count, "appointment", "appointments")}."),
				Notes = AskText.Of(
					"هذه مواعيد اليوم المذكور. الحجز وتغيير الموعد يتمّان من الشبكة نفسها بصلاحيتهما.",
					"These are that day's appointments. Booking and moving a slot happen on the grid itself, under their own permission."),
				People = list,
			};
		}

		/// <summary>The doctor the sentence names, from the hospital's own practitioners.</summary>
		internal static HospitalPractitionerView? DoctorIn(HashSet<string> said, IReadOnlyList<HospitalPractitionerView> docs)
		{
			HospitalPractitionerView? best = null;
			int bestScore = 0;
			foreach (var d in docs)
			{
				int score = Math.Max(
					ArabicLexicon.Weigh(said, d.Row.Name),
					string.IsNullOrWhiteSpace(d.Row.NameEn) ? 0 : ArabicLexicon.Weigh(said, d.Row.NameEn!));
				if (score > bestScore) { bestScore = score; best = d; }
			}
			return best;
		}

		internal static string Name(HospitalPractitionerView p, bool isAr) =>
			isAr ? p.Row.Name : (string.IsNullOrWhiteSpace(p.Row.NameEn) ? p.Row.Name : p.Row.NameEn!);

		/// <summary>A CLINIC, said so that it cannot be read as a person.</summary>
		/// <remarks>
		/// Six sentences across this screen and the front desk used to put a clinic noun, a colon
		/// and a bare doctor's name together: «فارغة تمامًا الآن: خالد حسن.» The model repeated one
		/// of them as «هناك عيادة فاضية تمامًا الآن: خالد حسن», and I wrote that down as a model
		/// slip before reading the line it came from. It was not a slip. Rule 4 of the system
		/// prompt tells the model to copy names exactly, and it did — the sentence the PRODUCT
		/// writes presents a person as the identity of a room, and nothing downstream, human or
		/// otherwise, can recover which of the two was meant.
		///
		/// The possessive is therefore spelled out: «عيادة خالد حسن» is one thing. The room number
		/// joins it when the practitioner has one, because a room is what somebody on the desk can
		/// actually send a patient to. The job title is NOT used — «د.» would be a credential
		/// invented from a column that does not promise one.
		///
		/// It lives beside <see cref="Name"/> because both screens say this, and a second copy of
		/// a naming rule is how the two screens drift into disagreeing about what a clinic is.
		/// </remarks>
		internal static string Clinic(HospitalClinicCard c, bool isAr)
		{
			var named = isAr ? $"عيادة {Name(c.Practitioner, true)}" : $"{Name(c.Practitioner, false)}'s clinic";
			var room = c.Practitioner.ClinicRoomNumber;
			return string.IsNullOrWhiteSpace(room)
				? named
				: isAr ? $"{named} (غرفة {room})" : $"{named} (room {room})";
		}

		internal static readonly PageSay.ArNoun Slots = new("لا مواعيد", "موعد واحد", "موعدان", "مواعيد", "موعدًا");
		internal static readonly PageSay.ArNoun Clinics = new("لا عيادات", "عيادة واحدة", "عيادتان", "عيادات", "عيادة");
	}
}
