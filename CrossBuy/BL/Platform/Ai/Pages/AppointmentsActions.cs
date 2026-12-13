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
	// THE TWO THINGS A BOOK CLERK SAYS OUT LOUD — and the one they must not say to a machine.
	//
	// BOOKING A NEW APPOINTMENT IS NOT HERE, and that is a judgement about accuracy rather than
	// about safety. A booking is a patient, a doctor, a DATE and a SLOT, and the slot is the whole
	// point: it has to be free, it has to be inside that doctor's session that day, and it is
	// chosen by looking at a grid. A sentence can carry four of those badly or three of them well,
	// and a confidently wrong slot is worse than no booking at all — the patient is told a time
	// nobody is expecting them at. The grid books; the assistant does what the grid cannot.
	//
	// WHAT IT DOES:
	//   · CANCEL — a phone call that comes in all day and needs no grid at all.
	//   · CALL NEXT — the clinic's own button, said rather than clicked, which matters because the
	//     person saying it usually has their hands full.
	//
	// CANCELLING NAMES THE DAY IT CANCELS. The book is open on some day, the caller is talking
	// about another, and «الغِ موعد سالم» is ambiguous in a way that costs somebody their place.
	// So the plan states the date and the time it is about, in full, before anything is written.
	// =================================================================================================

	public abstract class AppointmentActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected AppointmentActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => AppointmentsPage.PageKey;
		/// VIRTUAL, AND DECLARED HERE. IPageAction.AlsoOn has a default interface implementation;
		/// a member added only on a derived class would never be reached THROUGH the interface,
		/// so the act would silently claim no extra screens while appearing to claim one.
		public virtual IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeHospital;
		/// The same authority the grid's own buttons need.
		public string Action => HospitalActions.Book;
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

		/// <summary>WHAT THESE ACTS ASK TO HAVE READ — the patient, and nothing else.</summary>
		/// <remarks>
		/// VIRTUAL AND DECLARED HERE for the same reason AlsoOn and Steps are: Reads is a default
		/// interface member, so a derived class cannot override it unless the base restates it, and
		/// the act would declare nothing through the interface while appearing to declare something.
		/// </remarks>
		public virtual IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		/// <summary>Without a reading — exactly what these acts did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldAppt = AskText.Of("الموعد", "Appointment");
		protected static readonly AskText FieldClinic = AskText.Of("العيادة", "Clinic");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected string Subject(string question, params string[] alsoDrop)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.ApptBook, AskVocabulary.ApptFree);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var w in alsoDrop)
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);
			// The day words are not part of anybody's name either — «الغِ موعد سالم بكرة» must not
			// go looking for a patient called «سالم بكرة».
			foreach (var w in DayWords)
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", ArabicText.Words(string.Join(" ", kept)).Where(w => !w.All(char.IsDigit))).Trim();
		}

		private static readonly string[] DayWords =
		{
			"بكرة", "بكره", "غدا", "امبارح", "امس", "البارحة", "اليوم", "بعد بكرة", "بعد غد",
			"السبت", "الاحد", "الاثنين", "الثلاثاء", "الاربعاء", "الخميس", "الجمعة",
			"today", "tomorrow", "yesterday", "saturday", "sunday", "monday", "tuesday",
			"wednesday", "thursday", "friday",
		};

		protected static bool NameMatches(string typed, HospitalAppointmentView a)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(a.PatientName) + " " + ArabicText.Fold(a.PatientNameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		protected PagePlanField PatientField(HospitalAppointmentView a) => new(
			"patient", FieldPatient,
			IsAr ? a.PatientName : (string.IsNullOrWhiteSpace(a.PatientNameEn) ? a.PatientName : a.PatientNameEn),
			Photo: a.PatientPhoto ?? string.Empty,
			Detail: a.Mrn,
			Initials: HospitalUi.Initials(a.PatientName));

		/// The appointment as a line that names its DAY — see the file header.
		protected PagePlanField ApptField(HospitalAppointmentView a, HospitalPractitionerView? doc) => new(
			"appt", FieldAppt,
			a.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " · " + AppointmentsPage.Hhmm(a.StartMinute),
			Detail: string.Join(" · ", new[]
			{
				doc == null ? null : AppointmentsPage.Name(doc, IsAr),
				IsAr ? AppointmentsPage.StatusText(a.Status).Ar : AppointmentsPage.StatusText(a.Status).En,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "الغِ موعد سالم بكرة" — the call that comes in all day.
	// -------------------------------------------------------------------------------------------------
	public sealed class ApptCancelAction : AppointmentActionBase
	{
		public ApptCancelAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "appt.cancel";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «المواعيد».",
				"From the menu: Hospital → Patients & front desk → “Appointments”."),
			AskText.Of("ابحث عن الموعد بالاسم أو برقم الملف أو برقم الموعد.",
				"Find the appointment by patient name, medical record number or appointment number."),
			AskText.Of("اضغط «إلغاء» واكتب السبب. يُسجَّل السبب مع الإلغاء ولا يختفي.",
				"Press “Cancel” and give the reason. The reason is recorded with the cancellation, not discarded."),
			AskText.Of("يعود وقت الموعد متاحًا لمريض آخر، ويبقى الإلغاء في تاريخ المريض. وإن أراد المريض موعدًا آخر فهذا تأجيل لا إلغاء.",
				"The slot is released for another patient and the cancellation stays in the patient's history. If the patient wants another date this is a postponement, not a cancellation."),
		};
		public override AskText Title => AskText.Of("إلغاء موعد", "Cancel an appointment");
		public override AskText Example => AskText.Of("الغِ موعد سالم بكرة", "Cancel Salem's appointment tomorrow");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"الغ الموعد", "الغاء الموعد", "الغ", "الغي", "اتصل وقال مش جاي", "مش جاي", "اعتذر",
			"شيل الموعد", "احذف الموعد",
			"cancel", "cancel appointment", "cancelled", "call off", "drop the appointment",
		};

		/// A visit that has already started cannot be "cancelled" — the patient is in the building.
		private static bool Eligible(HospitalAppointmentView a) =>
			a.Status is HospitalAppointmentStatus.Booked or HospitalAppointmentStatus.Arrived;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			reading ??= PageReading.Nothing;

			var svc = AppointmentsPage.Svc(Sp);
			var now = DateTime.UtcNow;
			var (today, _, _) = FrontDeskPage.Clock(now);
			var (day, dayWord) = AppointmentsPage.DayIn(question, today);
			var docs = await svc.PractitionersAsync(ctx, ct);
			var byId = docs.ToDictionary(d => d.Row.ID);

			var all = await svc.DayAsync(ctx, day, ct);
			var open = all.Where(Eligible).ToList();

			// A PRESSED CHOICE CARRIES #id AND THAT SETTLES IT. Two of a patient's appointments on
			// one day share a name and a doctor and differ only by a time, so matching a pressed
			// row by its words would reach both — the ambiguity pressing was meant to end.
			var marked = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (marked.Success && int.TryParse(marked.Groups[1].Value, out var pressed))
			{
				var one = open.FirstOrDefault(a => a.Id == pressed);
				if (one == null)
					return Blocked(FieldAppt, AskText.Of(
						"هذا الموعد لم يعد قابلًا للإلغاء.", "That appointment can no longer be cancelled."),
						Offer(open, byId, ""));
				byId.TryGetValue(one.PractitionerId, out var od);
				return PlanFor(one, od, dayWord);
			}

			var typed = Subject(question);

			if (typed.Length < 2)
				return open.Count == 0
					? Blocked(FieldAppt, AskText.Of(
						$"لا مواعيد قابلة للإلغاء {dayWord.Ar}.", $"No appointment {dayWord.En} can be cancelled."))
					: Blocked(FieldAppt, AskText.Of("أي موعد تقصد؟", "Which appointment?"), Offer(open, byId, question));

			var hits = open.Where(a => NameMatches(typed, a)).ToList();
			// Only consulted where the subtractive reader came back with none or with several —
			// see PageSubject.Narrow for why that ordering is the whole safety argument.
			hits = PageSubject.Narrow(hits, reading.Said(PageSubject.PatientKey), s => Subject(s),
				s => open.Where(a => NameMatches(s, a)).ToList());
			if (hits.Count == 0)
			{
				// THE DAY IS THE USUAL MISTAKE, so the refusal says which day it looked at and
				// whether the person has an appointment on another one.
				var elsewhere = all.Where(a => NameMatches(typed, a)).ToList();
				if (elsewhere.Count > 0)
					return Blocked(FieldAppt, AskText.Of(
						$"موعد «{typed}» {dayWord.Ar} حالته {AppointmentsPage.StatusText(elsewhere[0].Status).Ar} ولا يُلغى.",
						$"“{typed}”'s appointment {dayWord.En} is {AppointmentsPage.StatusText(elsewhere[0].Status).En} and cannot be cancelled."));
				return Blocked(FieldAppt, AskText.Of(
					$"لا يوجد موعد لـ«{typed}» {dayWord.Ar}. غيِّر اليوم في الجملة إن كان موعده في يوم آخر.",
					$"No appointment for “{typed}” {dayWord.En}. Say a different day in the sentence if theirs is on another one."),
					Offer(open, byId, question));
			}
			if (hits.Count > 1)
				return Blocked(FieldAppt, AskText.Of(
					$"أكثر من موعد يطابق «{typed}» {dayWord.Ar}. اختر الموعد:",
					$"More than one appointment matches “{typed}” {dayWord.En}. Choose which:"), Offer(hits, byId, question));

			byId.TryGetValue(hits[0].PractitionerId, out var doc);
			return PlanFor(hits[0], doc, dayWord);
		}

		private PagePlan PlanFor(HospitalAppointmentView appt, HospitalPractitionerView? doc, AskText dayWord)
		{
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُلغى موعد {appt.PatientName} {dayWord.Ar} الساعة {AppointmentsPage.Hhmm(appt.StartMinute)}"
						+ (doc == null ? "." : $" عند {AppointmentsPage.Name(doc, true)}."),
					$"{(string.IsNullOrWhiteSpace(appt.PatientNameEn) ? appt.PatientName : appt.PatientNameEn)}'s appointment {dayWord.En}"
						+ $" at {AppointmentsPage.Hhmm(appt.StartMinute)}"
						+ (doc == null ? "" : $" with {AppointmentsPage.Name(doc, false)}") + " will be cancelled."),
				Fields = new List<PagePlanField>
				{
					PatientField(appt), ApptField(appt, doc),
					new("act", FieldAct, IsAr
						? "يصبح الموعد ملغى ويختفي من شبكة اليوم، ويصير وقته متاحًا لمريض آخر. لا يمكن التراجع — يُحجز من جديد."
						: "The appointment becomes Cancelled, leaves the day's grid and frees its slot for somebody else."
							+ " It cannot be undone — it is booked again instead."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["apptId"] = appt.Id.ToString(CultureInfo.InvariantCulture),
					["when"] = appt.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + AppointmentsPage.Hhmm(appt.StartMinute),
				},
			};
		}

		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalAppointmentView> rows,
			IReadOnlyDictionary<int, HospitalPractitionerView> byId, string asked) =>
			rows.OrderBy(a => a.StartMinute).Take(12).Select(a => new PageChoice(
				Label: IsAr ? a.PatientName : (string.IsNullOrWhiteSpace(a.PatientNameEn) ? a.PatientName : a.PatientNameEn),
				Detail: AppointmentsPage.Hhmm(a.StartMinute)
					+ (byId.TryGetValue(a.PractitionerId, out var d) ? " · " + AppointmentsPage.Name(d, IsAr) : ""),
				Photo: a.PatientPhoto ?? string.Empty,
				// The appointment's own id, because two of a patient's appointments on one day have
				// the same name and the same doctor and differ only by a time.
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim())
					+ " #" + a.Id.ToString(CultureInfo.InvariantCulture),
				Initials: HospitalUi.Initials(a.PatientName))).ToList();

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("apptId"), out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var when = plan.Parameters.GetValueOrDefault("when") ?? "";
			var r = await AppointmentsPage.Svc(Sp).MoveAsync(ctx, id, HospitalAppointmentStatus.Cancelled,
				ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"أُلغي الموعد {when}.", $"The appointment on {when} is cancelled."),
					null, r.Id, "/Hospital/Appointments")
				: new PageDone(false, AskText.Of($"لم يُلغَ الموعد: {r.Error}", $"Not cancelled: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "نادِ التالي عند د. أحمد" — the button said instead of clicked.
	// -------------------------------------------------------------------------------------------------
	public sealed class ApptCallNextAction : AppointmentActionBase
	{
		public ApptCallNextAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "appt.callnext";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «المواعيد».",
				"From the menu: Hospital → Patients & front desk → “Appointments”."),
			AskText.Of("اختر الطبيب. النداء دائمًا لطبيب بعينه لا للعيادة كلها.",
				"Choose the doctor. The call is always for one doctor, not for the clinic as a whole."),
			AskText.Of("اضغط «نداء التالي». يأخذ النظام من جاء دوره فعلًا حسب الطابور، لا من تظنّه أنت.",
				"Press “Call next”. The system takes whoever is genuinely next in the queue, not whoever you had in mind."),
			AskText.Of("وإن كان الطابور فارغًا أخبرك بذلك بدلاً من أن ينادي أحدًا.",
				"If the queue is empty it says so rather than calling anybody."),
		};

		/// <summary>Calling the next patient records nothing against anybody; it can simply be done again.</summary>
		public override PageUndo Undo => PageUndo.Reversible;
		/// ALSO ON THE DESK AND THE CLINIC BOARD. "Call the next one" is said by whoever is nearest
		/// the door, and which screen they happen to be on is not a fact about the instruction.
		public override IReadOnlyCollection<string> AlsoOn => new[] { FrontDeskPage.PageKey };
		/// THE SUBJECT HERE IS THE DOCTOR, NOT THE PATIENT — the act never names who goes in, the
		/// queue does. Declaring "patient" would invite the model to answer with the person the
		/// sentence is about, and this sentence is about whose room they are going into.
		public override IReadOnlyList<PageField> Reads => PageSubject.DoctorOnly;
		public override AskText Title => AskText.Of("نداء المريض التالي", "Call the next patient");
		public override AskText Example => AskText.Of("نادِ التالي عند د. أحمد زكريا", "Call the next patient for Dr Ahmed Zakarya");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			// «التالي» ALONE IS NOT HERE. «مين التالي؟» is the desk's commonest QUESTION, and an act
			// that claims the bare word answers it by planning a call instead. Every phrasing kept
			// here carries a verb, which is what makes it an instruction.
			"ناد التالي", "نادي التالي", "ادخل التالي", "اللي بعده", "نده للتالي",
			"call next", "next patient", "call the next", "send in the next",
		};

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			reading ??= PageReading.Nothing;

			var svc = AppointmentsPage.Svc(Sp);
			var now = DateTime.UtcNow;
			var (today, minute, _) = FrontDeskPage.Clock(now);
			var said = ArabicLexicon.Said(question);
			var docs = await svc.PractitionersAsync(ctx, ct);
			var doc = AppointmentsPage.DoctorIn(said, docs);

			// ONLY WHERE THE WORDS ALONE DID NOT FIND ONE. «نادِ التالي عند دكتور الأسنان أحمد» puts
			// a speciality between the title and the name, and the word match reaches no doctor;
			// the name the sentence actually gave does. A doctor already matched is never disturbed.
			if (doc == null && PageSubject.Words(reading.Said(PageSubject.DoctorKey)) is string namedDoc)
				doc = AppointmentsPage.DoctorIn(ArabicLexicon.Said(namedDoc), docs);

			var cards = await svc.BoardAsync(ctx, today, minute, now, ct);
			var working = cards.Where(c => c.WorksToday).ToList();

			// WHICH DOCTOR. Not guessed when several are working: calling the wrong clinic's next
			// patient takes somebody out of a waiting room for nothing.
			if (doc == null)
			{
				var withQueue = working.Where(c => c.Waiting.Count > 0).ToList();
				if (withQueue.Count == 0)
					return Blocked(FieldClinic, AskText.Of(
						"لا أحد في الانتظار عند أي عيادة الآن.", "Nobody is waiting at any clinic right now."));
				if (withQueue.Count > 1)
					return Blocked(FieldClinic, AskText.Of("أي عيادة؟", "Which clinic?"),
						withQueue.OrderByDescending(c => c.Waiting.Count).Take(12).Select(c => new PageChoice(
							Label: AppointmentsPage.Name(c.Practitioner, IsAr),
							Detail: IsAr ? $"في الانتظار {PageSay.Ar(c.Waiting.Count, AppointmentsPage.Slots)}"
										 : $"{PageSay.En(c.Waiting.Count, "waiting", "waiting")}",
							Photo: c.Practitioner.PhotoPath ?? string.Empty,
							Question: question.Trim() + " " + c.Practitioner.Row.Name,
							Initials: HospitalUi.Initials(c.Practitioner.Row.Name))).ToList());
				doc = withQueue[0].Practitioner;
			}

			var card = working.FirstOrDefault(c => c.Practitioner.Row.ID == doc.Row.ID);
			if (card == null)
				return Blocked(FieldClinic, AskText.Of(
					$"لا عيادة لـ{AppointmentsPage.Name(doc, true)} اليوم.",
					$"{AppointmentsPage.Name(doc, false)} is not holding a clinic today."));
			if (card.Current != null)
				return Blocked(FieldClinic, AskText.Of(
					$"{AppointmentsPage.Name(doc, true)} معه {card.Current.PatientName} في الغرفة الآن — أنهِ زيارته أولًا.",
					$"{AppointmentsPage.Name(doc, false)} has {card.Current.PatientNameEn ?? card.Current.PatientName} in the room — finish that visit first."));
			if (card.Waiting.Count == 0)
				return Blocked(FieldClinic, AskText.Of(
					$"لا أحد في انتظار {AppointmentsPage.Name(doc, true)}.",
					$"Nobody is waiting for {AppointmentsPage.Name(doc, false)}."));

			var next = card.Waiting[0];
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيدخل {next.PatientName} (الدور {next.QueueNumber}) إلى {AppointmentsPage.Name(doc, true)}.",
					$"{(string.IsNullOrWhiteSpace(next.PatientNameEn) ? next.PatientName : next.PatientNameEn)}"
						+ $" (queue {next.QueueNumber}) will go in to {AppointmentsPage.Name(doc, false)}."),
				Fields = new List<PagePlanField>
				{
					PatientField(next),
					new("clinic", FieldClinic, AppointmentsPage.Name(doc, IsAr),
						Photo: doc.PhotoPath ?? string.Empty,
						Detail: doc.Department?.Name,
						Initials: HospitalUi.Initials(doc.Row.Name)),
					new("queue", AskText.Of("بقية الطابور", "Rest of the queue"),
						IsAr ? PageSay.Ar(card.Waiting.Count - 1, AppointmentsPage.Slots) + " بعده"
							 : PageSay.En(card.Waiting.Count - 1, "patient", "patients") + " after them"),
					new("act", FieldAct, IsAr
						? "يصبح المريض «مع الطبيب»، ويُسجَّل وقت الدخول، ويخرج من طابور الانتظار."
						: "The patient becomes In room, the time is recorded and they leave the waiting queue."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["practitionerId"] = doc.Row.ID.ToString(CultureInfo.InvariantCulture),
					["doctor"] = AppointmentsPage.Name(doc, IsAr),
					["patient"] = next.PatientName,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("practitionerId"), out var docId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var who = plan.Parameters.GetValueOrDefault("patient") ?? "";
			var now = DateTime.UtcNow;
			var (today, _, _) = FrontDeskPage.Clock(now);
			// THE CLINIC'S OWN "call next" rather than a move by id: it re-reads the queue at the
			// moment it runs, so a patient called by somebody else in the meantime is not called twice.
			var r = await AppointmentsPage.Svc(Sp).CallNextAsync(ctx, docId, today, ctx.EmployeeId, now, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"دخل {who} إلى الطبيب.", $"{who} has gone in."),
					null, r.Id, "/Hospital/Appointments")
				: new PageDone(false, AskText.Of($"لم يُنادَ أحد: {r.Error}", $"Nobody was called: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 3. "أجّل موعد سالم إلى الخميس" — the second commonest call, and until now the one the
	//    assistant answered by reading out instructions.
	//
	// THIS WAS A DESCRIPTION PRETENDING TO BE A CAPABILITY. The product already had every part of
	// the job: HospitalFrontDeskWorkService.RescheduleAsync checks the authority, refuses a move
	// the rules forbid, verifies the new slot is genuinely free, and cancels and rebooks inside one
	// transaction that rolls back together. What the assistant had was a PageTask — four sentences
	// telling the person to go and do it on the screen. So the layer knew the job existed, knew
	// where it lived, and handed it back.
	//
	// WHICH DAY IS THE NEW ONE. A postponement names its TARGET: «أجّل موعد سالم للخميس» is asking
	// for Thursday, not telling us his appointment is on Thursday. So the day in the sentence is
	// read as where it is going, and the appointment being moved is the patient's next booked one.
	// That is also the only reading under which the sentence has one meaning — asking which of the
	// two days was meant would be asking the person to say again what they already said.
	//
	// WHICH HOUR. Not guessed, ever. A move with no hour in it offers the doctor's genuinely free
	// slots to press; the schedule decides what is free, exactly as the screen's own list does.
	// -------------------------------------------------------------------------------------------------
	public sealed class ApptRescheduleAction : AppointmentActionBase
	{
		public ApptRescheduleAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "appt.reschedule";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المرضى والاستقبال ← «المواعيد».",
				"From the menu: Hospital → Patients & front desk → “Appointments”."),
			AskText.Of("ابحث عن المريض بالاسم أو برقم الملف، وافتح موعده.",
				"Find the patient by name or medical record number and open the appointment."),
			AskText.Of("اختر اليوم والوقت الجديد. لا يظهر إلا المتاح — فالجدول هو الذي يقرّر، لا الشاشة.",
				"Choose the new day and time. Only what is genuinely free is offered — the schedule decides this, not the screen."),
			AskText.Of("احفظ. يُلغى الموعد القديم ويحلّ الجديد محلّه، ويبقى كلاهما في تاريخ المريض.",
				"Save. The old slot is released and the new one takes its place; both stay in the patient's history."),
		};

		/// <summary>A move is two writes that commit together, and undoing it is another move.</summary>
		public override PageUndo Undo => PageUndo.Final;
		/// Said at the desk as often as it is said on the appointments screen.
		public override IReadOnlyCollection<string> AlsoOn => new[] { FrontDeskPage.PageKey };
		public override AskText Title => AskText.Of("تأجيل موعد أو تغييره", "Postpone or change an appointment");
		public override AskText Example => AskText.Of("أجّل موعد سالم إلى الخميس", "Postpone Salem's appointment to Thursday");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اجل موعد", "تاجيل موعد", "تأجيل موعد", "اجل مريض", "تاجيل مريض", "اؤجل",
			"غير موعد", "تغيير موعد", "تغيير الموعد", "نقل موعد", "موعد تاني", "اعادة جدولة",
			"postpone appointment", "reschedule", "move appointment", "change appointment",
		};

		private static readonly AskText FieldWhenNew = AskText.Of("الموعد الجديد", "New appointment");

		/// Only a booked appointment moves — the same rule the service enforces, asked here so the
		/// refusal says which appointment and why rather than failing after the person confirmed.
		private static bool Eligible(HospitalAppointmentView a) => a.Status == HospitalAppointmentStatus.Booked;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			reading ??= PageReading.Nothing;

			var svc = AppointmentsPage.Svc(Sp);
			var now = DateTime.UtcNow;
			var (today, _, _) = FrontDeskPage.Clock(now);
			var (target, dayWord) = AppointmentsPage.DayIn(question, today);

			// A DAY THAT HAS GONE IS NOT A DESTINATION. Said before anything is looked up, because
			// the answer does not depend on which patient was meant.
			if (target.Date < today.Date)
				return Blocked(FieldWhenNew, AskText.Of(
					$"لا يُنقل موعد إلى {dayWord.Ar} — اليوم مضى.",
					$"An appointment cannot be moved to {dayWord.En} — that day has gone."));

			// ---- WHOSE APPOINTMENT ---------------------------------------------------------------
			var typed = Subject(question);
			var desk = FrontDeskPage.Desk(Sp);

			// A FILE NUMBER IS READ BEFORE ANY NAME — and it is read off the SENTENCE, not off the
			// subject. Subject() finds the subject by subtraction and then drops the all-digit
			// words, so «أجّل موعد MRN-100006 إلى بكرة» folded down to «mrn»: the number — the one
			// thing in that sentence that names a person exactly — was the part thrown away, and
			// the act refused a question it could have answered.
			//
			// The comparison is ArabicText.SaysCode and not string equality, because folding splits
			// «MRN-100006» into two words: the digit token alone never equals the stored file
			// number, and the whole fold never equals it either. SaysCode takes the separators off
			// both sides, so either half can carry the match. See FrontDeskActions.FindAsync, which
			// learned this first and where the same two lines sit.
			var numbered = PageSubject.Numbered(question);
			var found = new List<HospitalDeskCandidate>();
			if (numbered != null)
			{
				var exact = await desk.SearchAsync(ctx, numbered, today, 8, ct);
				// THE WHOLE SENTENCE CARRIES THE COMPARISON, not the token. SaysCode asks whether
				// the stored number appears anywhere in what the person wrote, so «MRN-100006» and
				// a bare «100006» both land: the first matches outright, the second only through
				// the lone-result fallback underneath — which is why that fallback is kept, and why
				// it is safe to keep now that an hour can no longer reach it.
				var one = exact.FirstOrDefault(h => ArabicText.SaysCode(question, h.Mrn))
					?? (exact.Count == 1 ? exact[0] : null);
				if (one != null) { found.Add(one); typed = numbered; }
			}

			// ASKED FOR A NAME ONLY ONCE A NUMBER HAS BEEN LOOKED FOR AND NOT FOUND. This guard used
			// to stand above the lookup, and «أجّل موعد 100006 إلى بكرة» was refused for naming
			// nobody — the subtraction drops an all-digit word, so a sentence carrying nothing BUT
			// a file number arrives here empty. The number is a name; it is simply not spelled.
			if (found.Count == 0 && typed.Length < 2)
				return Blocked(FieldPatient, AskText.Of(
					"لم تذكر المريض. اكتب الاسم أو رقم الملف.",
					"You did not name the patient. Give a name or a medical record number."));

			if (found.Count == 0)
				found = (await desk.SearchAsync(ctx, typed, today, 8, ct)).ToList();

			// CONSULTED ONLY WHERE THE WORDS ALONE DID NOT SETTLE IT — the same rule as everywhere
			// else in this layer (PageSubject.Narrow), written out here because the second search is
			// awaited: wrapping an async call in a synchronous lambda to reuse the helper would have
			// meant blocking a request thread on it, which is a worse thing than five lines.
			if (found.Count != 1 && PageSubject.Words(reading.Said(PageSubject.PatientKey)) is string named)
			{
				var cleaned = Subject(named);
				if (cleaned.Length >= 2 && !string.Equals(cleaned, typed, StringComparison.Ordinal))
				{
					var narrowed = (await desk.SearchAsync(ctx, cleaned, today, 8, ct)).ToList();
					if (narrowed.Count == 1) { found = narrowed; typed = cleaned; }
				}
			}

			if (found.Count == 0)
				return Blocked(FieldPatient, AskText.Of(
					$"لم أجد مريضًا يطابق «{typed}».", $"No patient matches “{typed}”."));
			if (found.Count > 1)
				return Blocked(FieldPatient, AskText.Of("أي مريض تقصد؟", "Which patient?"),
					found.Take(12).Select(p => new PageChoice(
						Label: IsAr ? p.Name : (string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn!),
						Detail: p.Mrn,
						Photo: p.Photo ?? string.Empty,
						Question: question.Trim() + " " + p.Mrn,
						Initials: HospitalUi.Initials(p.Name))).ToList());

			var who = found[0];

			// ---- WHICH APPOINTMENT: the next one still booked ------------------------------------
			var mine = (await svc.PatientAppointmentsAsync(ctx, who.PatientId, ct))
				.Where(a => Eligible(a) && a.Date.Date >= today.Date)
				.OrderBy(a => a.Date).ThenBy(a => a.StartMinute).ToList();

			if (mine.Count == 0)
				return Blocked(FieldAppt, AskText.Of(
					$"لا يوجد موعد محجوز قادم لـ{who.Name} ليُنقل.",
					$"{who.NameEn ?? who.Name} has no upcoming booked appointment to move."));

			var appt = mine[0];
			var docs = await svc.PractitionersAsync(ctx, ct);
			var byId = docs.ToDictionary(d => d.Row.ID);
			byId.TryGetValue(appt.PractitionerId, out var doc);

			// ---- WHICH HOUR: pressed, or offered. Never invented ---------------------------------
			var free = await FrontDeskPage.DeskWork(Sp).SlotsAsync(ctx, appt.PractitionerId, target, today, ct);
			var asked = MinuteIn(question);

			if (asked is int want)
			{
				if (!free.Contains(want))
					return Blocked(FieldWhenNew, AskText.Of(
						$"الساعة {AppointmentsPage.Hhmm(want)} ليست متاحة {dayWord.Ar}. المتاح:",
						$"{AppointmentsPage.Hhmm(want)} is not free {dayWord.En}. What is free:"),
						Offer(free, question, target), PatientField(appt), ApptField(appt, doc));
				return PlanFor(appt, doc, who, target, dayWord, want);
			}

			if (free.Count == 0)
				return Blocked(FieldWhenNew, AskText.Of(
					$"لا يوجد وقت شاغر عند {(doc == null ? "الطبيب" : AppointmentsPage.Name(doc, true))} {dayWord.Ar}.",
					$"No slot is free with {(doc == null ? "the doctor" : AppointmentsPage.Name(doc, false))} {dayWord.En}."),
					null, PatientField(appt), ApptField(appt, doc));

			return Blocked(FieldWhenNew, AskText.Of(
				$"إلى أي ساعة {dayWord.Ar}؟", $"To what time {dayWord.En}?"),
				Offer(free, question, target), PatientField(appt), ApptField(appt, doc));
		}

		/// <summary>An hour written in the sentence: «الساعة 10»، «10:30»، «at 14:00».</summary>
		/// <remarks>
		/// READ OFF THE RAW SENTENCE, not the folded one, because folding turns 10:30 into two
		/// numbers. A bare hour with no minutes is taken as the hour exactly; a number that cannot
		/// be an hour of a clinic day is not an hour at all and is left alone — a file number and a
		/// civil id are both runs of digits in the same sentence.
		/// </remarks>
		internal static int? MinuteIn(string? question)
		{
			var m = System.Text.RegularExpressions.Regex.Match(question ?? "", @"(?<![\d/\-.])(\d{1,2})\s*[:.]\s*(\d{2})(?![\d/\-.])");
			if (m.Success
				&& int.TryParse(m.Groups[1].Value, out var h) && int.TryParse(m.Groups[2].Value, out var mi)
				&& h is >= 0 and <= 23 && mi is >= 0 and <= 59)
				return h * 60 + mi;

			// «الساعة 10» / «at 10» — the hour has to be ANNOUNCED by a word, or every number in
			// the sentence becomes a candidate time.
			var w = System.Text.RegularExpressions.Regex.Match(question ?? "",
				@"(?:الساعه|الساعة|عند|at)\s*(\d{1,2})(?![\d:.])");
			if (w.Success && int.TryParse(w.Groups[1].Value, out var only) && only is >= 0 and <= 23)
				return only * 60;
			return null;
		}

		private PagePlan PlanFor(HospitalAppointmentView appt, HospitalPractitionerView? doc,
			HospitalDeskCandidate who, DateTime target, AskText dayWord, int minute)
		{
			var when = target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + AppointmentsPage.Hhmm(minute);
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُنقل موعد {appt.PatientName} من {appt.Date:yyyy-MM-dd} الساعة {AppointmentsPage.Hhmm(appt.StartMinute)}"
						+ $" إلى {dayWord.Ar} الساعة {AppointmentsPage.Hhmm(minute)}"
						+ (doc == null ? "." : $" عند {AppointmentsPage.Name(doc, true)}."),
					$"{(string.IsNullOrWhiteSpace(appt.PatientNameEn) ? appt.PatientName : appt.PatientNameEn)}'s appointment"
						+ $" moves from {appt.Date:yyyy-MM-dd} {AppointmentsPage.Hhmm(appt.StartMinute)}"
						+ $" to {dayWord.En} at {AppointmentsPage.Hhmm(minute)}"
						+ (doc == null ? "." : $" with {AppointmentsPage.Name(doc, false)}.")),
				Fields = new List<PagePlanField>
				{
					PatientField(appt),
					ApptField(appt, doc),
					new("new", FieldWhenNew, when,
						Detail: doc == null ? null : AppointmentsPage.Name(doc, IsAr)),
					new("act", FieldAct, IsAr
						? "يُلغى الموعد القديم ويُحجز الجديد معًا في عملية واحدة — إن فشل الحجز عاد القديم كما كان."
							+ " ويبقى الاثنان في تاريخ المريض. لا يمكن التراجع — يُنقل من جديد."
						: "The old appointment is cancelled and the new one booked in a single transaction — if the"
							+ " booking fails the old one comes back. Both stay in the patient's history. It cannot be"
							+ " undone — it is moved again instead."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["apptId"] = appt.Id.ToString(CultureInfo.InvariantCulture),
					["doctorId"] = appt.PractitionerId.ToString(CultureInfo.InvariantCulture),
					["day"] = target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					["minute"] = minute.ToString(CultureInfo.InvariantCulture),
					["when"] = when,
				},
			};
		}

		private IReadOnlyList<PageChoice> Offer(IReadOnlyList<int> free, string asked, DateTime target) =>
			free.Take(12).Select(m => new PageChoice(
				Label: AppointmentsPage.Hhmm(m),
				Detail: target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				Photo: string.Empty,
				Question: (asked ?? "").Trim() + " " + AppointmentsPage.Hhmm(m),
				Initials: string.Empty)).ToList();

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("apptId"), out var id)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("doctorId"), out var docId)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("minute"), out var minute)
				|| !DateTime.TryParseExact(plan.Parameters.GetValueOrDefault("day"), "yyyy-MM-dd",
					CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var now = DateTime.UtcNow;
			var (todayLocal, _, _) = FrontDeskPage.Clock(now);
			var when = plan.Parameters.GetValueOrDefault("when") ?? "";

			// THE SERVICE IS ASKED, NOT REIMPLEMENTED. Every rule that matters — the authority, the
			// statuses that may move, the slot still being free at this instant, the cancel and the
			// rebook committing or rolling back together — lives in there and is checked AGAIN now,
			// because the plan was made before the person read it and a slot can go in between.
			var r = await FrontDeskPage.DeskWork(Sp).RescheduleAsync(ctx, id, docId, day.Date, minute,
				ctx.EmployeeId, todayLocal, now, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"نُقل الموعد إلى {when}.", $"The appointment moved to {when}."),
					null, r.Id, "/Hospital/Appointments")
				: new PageDone(false, AskText.Of($"لم يُنقل الموعد: {r.Error}", $"Not moved: {r.Error}"), r.Error);
		}
	}
}
