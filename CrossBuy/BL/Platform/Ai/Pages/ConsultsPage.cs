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
	// CONSULTATION REQUESTS — one doctor asking another, with a clock running on the answer.
	//
	// WHAT MAKES THIS SCREEN DIFFERENT FROM EVERY OTHER QUEUE IN THE HOSPITAL: a consultation has a
	// DEADLINE that its urgency sets — an hour for an emergency, longer for the rest — and the
	// request sitting past it is not "slow", it is a patient whose specialist opinion was promised
	// and has not come. The service computes Overdue; this page leads with it and never buries it
	// under a count.
	//
	// TWO PILES THAT MUST NOT BE MIXED. «اللي عليّ» is what MY specialty has been asked to answer;
	// «اللي طلبته» is what I asked somebody else for. They are the same rows from opposite ends and
	// a doctor asking for one does not want the other, so the sentence decides and the default is
	// the one a consultant opens this screen for: what is owed BY them.
	//
	// THE QUESTION IS SHOWN, THE ANSWER IS NOT WRITTEN. A row carries the clinical question so the
	// consultant can see what is being asked. Writing the findings and recommendations is the act
	// this assistant does not do — see ConsultsActions.
	// =================================================================================================
	public sealed class ConsultsPage : IPageAi
	{
		public const string PageKey = "hospital.consults";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public ConsultsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الاستشارات", "Consultations");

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
		private static readonly Screen Me = Screen.At("Hospital", "Consults");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.ConsultAsked, AskVocabulary.ConsultQueue };

		internal static HospitalConsultRequestService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalConsultRequestService>(sp);

		internal static AskText StatusText(string s) => s switch
		{
			HospitalConsultRequestStatus.Requested => AskText.Of("مطلوبة ولم تُقبل", "requested, not yet accepted"),
			HospitalConsultRequestStatus.Accepted => AskText.Of("قُبلت ولم تُجب", "accepted, not yet answered"),
			HospitalConsultRequestStatus.Answered => AskText.Of("أُجيبت", "answered"),
			HospitalConsultRequestStatus.Cancelled => AskText.Of("أُلغيت", "cancelled"),
			_ => AskText.Of(s, s),
		};

		internal static AskText UrgencyText(string u) => u switch
		{
			HospitalConsultUrgency.Emergency => AskText.Of("طارئة", "emergency"),
			HospitalConsultUrgency.Urgent => AskText.Of("عاجلة", "urgent"),
			_ => AskText.Of("روتينية", "routine"),
		};

		/// <summary>Which pile the sentence is about: what is owed BY me, or what I asked FOR.</summary>
		/// <remarks>
		/// The default is "mine" — the rows this person's specialty must answer — because that is
		/// what a consultant opens this screen to see and it is the pile with a clock on it. Asking
		/// for the other one is an explicit sentence, never a guess.
		/// </remarks>
		internal static (string Scope, AskText Said) ScopeIn(HashSet<string> said)
		{
			// A RELATIVE CLAUSE IS NOT A SENTENCE, AND THIS ONE WAS BEING SPOKEN AS ONE.
			//
			// These used to read «التي طلبتها» and «التي عليك» — clauses with no noun in front of
			// them — and the answer below prints the word followed by a colon. Measured on the live
			// screen, the reply came out «التي عليك: استشارة واحدة مفتوحة.», which is not Arabic:
			// it is a fragment waiting for the noun it describes. The model had copied it exactly,
			// as rule 4 of the system prompt tells it to.
			//
			// So the noun travels with the clause. Same defect, and same cure, as a clinic named by
			// a bare doctor's name — see AppointmentsPage.Clinic. When the product hands the model
			// half a sentence, the model hands the person half a sentence.
			if (AskVocabulary.Of(AskVocabulary.ConsultAsked).Any(p => ArabicLexicon.Weigh(said, p) > 0))
				return ("asked", AskText.Of("الاستشارات التي طلبتها", "Consultations you asked for"));
			return ("mine", AskText.Of("الاستشارات التي عليك", "Consultations owed by you"));
		}

		private static int Mins(DateTime fromUtc, DateTime nowUtc) =>
			Math.Max(0, (int)(nowUtc - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;
			var svc = Svc(_sp);

			// THE SERVICE'S OWN "ready" FLAG IS RESPECTED. Consultations are an optional slice; on a
			// database that has not had it applied the tables are simply absent, and saying
			// "nothing is pending" there would be a lie dressed as good news.
			var (mineRows, mineTotal, ready) = await svc.ListAsync(ctx, "mine", "open", null, null, 1, 200, now, ct);
			if (!ready)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of(
					"وحدة الاستشارات غير مثبَّتة على قاعدة البيانات هذه.",
					"The consultations module is not installed on this database."));
			var (askedRows, askedTotal, _) = await svc.ListAsync(ctx, "asked", "open", null, null, 1, 200, now, ct);

			var overdue = mineRows.Where(r => r.Overdue).ToList();
			var emergency = mineRows.Where(r => r.Request.Urgency == HospitalConsultUrgency.Emergency).ToList();
			int unaccepted = mineRows.Count(r => r.Request.Status == HospitalConsultRequestStatus.Requested);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("mine", AskText.Of("مفتوحة عليك", "Open, owed by you"), N(mineTotal), mineTotal > 0),
				new("overdue", AskText.Of("تجاوزت وقتها", "Past their deadline"), N(overdue.Count), overdue.Count > 0),
				new("emergency", AskText.Of("طارئة", "Emergency"), N(emergency.Count), emergency.Count > 0),
				new("unaccepted", AskText.Of("لم تُقبل بعد", "Not yet accepted"), N(unaccepted), unaccepted > 0),
				new("asked", AskText.Of("طلبتها ولم تُجب", "You asked, not answered"), N(askedTotal)),
			};

			var findings = new List<PageFinding>();
			// ORDERED BY THE PATIENT WHO IS WAITING LONGEST ON A PROMISE, not by count.
			foreach (var r in overdue.OrderBy(r => r.Request.DueAt).Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"تجاوزت وقتها: {r.Request.RequestNo} لـ{r.Name} ({UrgencyText(r.Request.Urgency).Ar}) — مطلوبة منذ {PageSay.Wait(Mins(r.Request.RequestedAt, now)).Ar}.",
					$"Past its deadline: {r.Request.RequestNo} for {NameEn(r)} ({UrgencyText(r.Request.Urgency).En}) — asked {PageSay.Wait(Mins(r.Request.RequestedAt, now)).En} ago.")));
			if (emergency.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"طارئة ومفتوحة: {PageSay.Ar(emergency.Count, Requests)} — نافذة الإجابة ساعة واحدة.",
					$"Emergency and open: {PageSay.En(emergency.Count, "consultation", "consultations")} — the answer window is one hour.")));
			if (unaccepted > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"لم يقبلها أحد بعد: {PageSay.Ar(unaccepted, Requests)}؛ القبول يُعلم الطبيب الطالب أن أحدًا أخذها.",
					$"Nobody has accepted yet: {PageSay.En(unaccepted, "consultation", "consultations")}; accepting tells the asking doctor somebody has it.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا شيء متأخر: كل الاستشارات المفتوحة ما زالت داخل وقتها.",
					"Nothing is late: every open consultation is still inside its window."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"عليك {PageSay.Ar(mineTotal, Requests)} مفتوحة"
						+ (overdue.Count > 0 ? $"، منها {PageSay.Ar(overdue.Count, Requests)} تجاوزت وقتها." : "، كلها داخل وقتها."),
					$"{PageSay.En(mineTotal, "consultation is", "consultations are")} open on you"
						+ (overdue.Count > 0 ? $", {overdue.Count} past their deadline." : ", all inside their window.")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalConsultRequests", "HospitalDepartments", "HospitalPatients" },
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

			bool asks = AskVocabulary.Of(AskVocabulary.ConsultQueue).Any(p => ArabicLexicon.Weigh(said, p) > 0)
				|| AskVocabulary.Of(AskVocabulary.ConsultAsked).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asks) return null;

			var now = DateTime.UtcNow;
			var (which, whichWord) = ScopeIn(said);
			var (rows, total, ready) = await Svc(_sp).ListAsync(ctx, which, "open", null, null, 1, 100, now, ct);
			if (!ready) return null;

			var ordered = rows
				.OrderByDescending(r => r.Overdue)
				.ThenBy(r => r.Request.Urgency == HospitalConsultUrgency.Emergency ? 0
						   : r.Request.Urgency == HospitalConsultUrgency.Urgent ? 1 : 2)
				.ThenBy(r => r.Request.DueAt)
				.ToList();

			var people = ordered.Take(25).Select(r => new PagePerson(
				Name: isAr ? r.Name : NameEn(r),
				Detail: string.Join(" · ", new[]
				{
					r.Request.RequestNo,
					isAr ? r.Department : (string.IsNullOrWhiteSpace(r.DepartmentEn) ? r.Department : r.DepartmentEn),
					isAr ? UrgencyText(r.Request.Urgency).Ar : UrgencyText(r.Request.Urgency).En,
					isAr ? StatusText(r.Request.Status).Ar : StatusText(r.Request.Status).En,
					r.Bed,
					r.Overdue
						? (isAr ? $"تجاوزت وقتها بـ{PageSay.Wait(Mins(r.Request.DueAt, now)).Ar}" : $"overdue by {PageSay.Wait(Mins(r.Request.DueAt, now)).En}")
						: (isAr ? $"مطلوبة منذ {PageSay.Wait(Mins(r.Request.RequestedAt, now)).Ar}" : $"asked {PageSay.Wait(Mins(r.Request.RequestedAt, now)).En} ago"),
					// THE CLINICAL QUESTION ITSELF, clipped. A consultation row without the question
					// on it is a row nobody can triage.
					Clip(r.Request.Question, 90),
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: r.Photo ?? string.Empty,
				Initials: HospitalUi.Initials(r.Name),
				Url: "/Hospital/Consults")).ToList();

			var facts = new List<string>();
			int overdue = ordered.Count(r => r.Overdue);
			if (overdue > 0)
				facts.Add(isAr
					? $"تجاوزت وقتها: {PageSay.Ar(overdue, Requests)}."
					: $"Past their deadline: {PageSay.En(overdue, "consultation", "consultations")}.");
			var worst = ordered.FirstOrDefault(r => r.Overdue);
			if (worst != null)
				facts.Add(isAr
					? $"أكثرها تأخرًا: {worst.Request.RequestNo} لـ{worst.Name} — {PageSay.Wait(Mins(worst.Request.DueAt, now)).Ar}."
					: $"The latest: {worst.Request.RequestNo} for {NameEn(worst)} — {PageSay.Wait(Mins(worst.Request.DueAt, now)).En}.");
			if (total > people.Count)
				facts.Add(isAr
					? $"معروض أمامك {PageSay.Ar(people.Count, Requests)} منها، الأكثر تأخرًا أولًا."
					: $"{PageSay.En(people.Count, "consultation is", "consultations are")} listed here, latest first.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = total == 0
					? AskText.Of($"لا استشارات مفتوحة من {whichWord.Ar}.", $"No open consultations among {whichWord.En}.")
					: AskText.Of($"{whichWord.Ar}: {PageSay.Ar(total, Requests)} مفتوحة.",
						$"{whichWord.En}: {PageSay.En(total, "open consultation", "open consultations")}."),
				Notes = AskText.Of(
					"هذه الاستشارات المفتوحة بترتيب التأخر. نص الإجابة يُكتب على الاستشارة نفسها.",
					"These are the open consultations, latest first. The answer itself is written on the consultation."),
				People = people,
			};
		}

		internal static string NameEn(HospitalConsultRow r) =>
			string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn;

		private static string? Clip(string? s, int max) =>
			string.IsNullOrWhiteSpace(s) ? null
			: (s.Trim().Length <= max ? s.Trim() : s.Trim()[..max] + "…");

		internal static readonly PageSay.ArNoun Requests =
			new("لا استشارات", "استشارة واحدة", "استشارتان", "استشارات", "استشارة");
	}
}
