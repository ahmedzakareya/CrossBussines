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
	// TAKING A CONSULTATION, AND WITHDRAWING ONE — the two ends of a request that are not the ANSWER.
	//
	// ANSWERING IS NOT HERE, AND IT IS THE WHOLE REASON THIS SCREEN EXISTS. An answer is findings
	// and recommendations: a specialist's opinion on a patient they have gone and seen. Those are
	// the words that go into the record and that the attending will act on. There is no version of
	// this assistant that should be composing them, and no version that should be saving an empty
	// pair of them to make a red number go down.
	//
	// WHAT ACCEPTING ACTUALLY DOES, AND WHY IT IS WORTH A SENTENCE: it tells the doctor who asked
	// that somebody has picked the request up. Until then the request sits in a list looking
	// identical to one nobody has read, and the asking team has no way to tell the difference. It
	// is a message, it costs nothing, and it is forgotten constantly — exactly the kind of thing
	// worth being able to say from wherever you are standing when you read the request on a phone.
	//
	// CANCELLING IS THE ASKER'S, NOT THE CONSULTANT'S. The service enforces that; this does not
	// restate the rule, it simply surfaces the refusal in the asker's own words.
	// =================================================================================================

	public abstract class ConsultActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected ConsultActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => ConsultsPage.PageKey;
		/// ALSO ON THE WARD. A consultation is read and taken at the bedside far more often than at
		/// a desk, and which screen somebody happens to have open is not a fact about the request.
		public virtual IReadOnlyCollection<string> AlsoOn => new[] { WardPage.PageKey };
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Consult;
		public abstract string Key { get; }

		/// <summary>The by-hand path. Empty until the act writes one — and 27 of 30 never did.</summary>
		/// <remarks>
		/// VIRTUAL so an act can fill it in. It is a default interface member on IPageAction,
		/// which a derived class cannot override unless the base restates it — so for the whole
		/// hospital this was silently unfillable, and every how-to answer about it came back
		/// "Here is how:" followed by nothing at all.
		/// </remarks>
		public virtual IReadOnlyList<AskText> Steps => System.Array.Empty<AskText>();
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

		protected static readonly AskText FieldRequest = AskText.Of("الاستشارة", "Consultation");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldAsk = AskText.Of("السؤال", "The question");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");
		protected static readonly AskText NotInstalled = AskText.Of(
			"وحدة الاستشارات غير مثبَّتة على قاعدة البيانات هذه.",
			"The consultations module is not installed on this database.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.ConsultQueue, AskVocabulary.ConsultAsked);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", ArabicText.Words(string.Join(" ", kept)).Where(w => !w.All(char.IsDigit))).Trim();
		}

		private static bool NameMatches(string typed, HospitalConsultRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			// The DEPARTMENT counts as a name here: «اقبل استشارة الباطنة» names the specialty, not
			// a person, and it is the commonest way a consultant refers to their own queue.
			var have = string.Join(" ", new[]
			{
				ArabicText.Fold(r.Name), ArabicText.Fold(r.NameEn ?? ""),
				ArabicText.Fold(r.Department), ArabicText.Fold(r.DepartmentEn ?? ""),
			}).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>The request this act is about — or a problem, or the rows it could be.</summary>
		protected async Task<(HospitalConsultRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, string scope, Func<HospitalConsultRow, bool> eligible,
			AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var (all, _, ready) = await ConsultsPage.Svc(Sp).ListAsync(ctx, scope, null, null, null, 1, 200, DateTime.UtcNow, ct);
			if (!ready) return (null, NotInstalled, none);
			var open = all.Where(eligible).ToList();

			var byCode = all.FirstOrDefault(r => ArabicText.SaysCode(question, r.Request.RequestNo)
				|| ArabicText.SaysCode(question, r.Mrn));
			if (byCode != null)
				return eligible(byCode)
					? (byCode, null, none)
					: (null, AskText.Of(
						$"الاستشارة {byCode.Request.RequestNo} ({byCode.Name}) حالتها: {ConsultsPage.StatusText(byCode.Request.Status).Ar}.",
						$"Consultation {byCode.Request.RequestNo} ({ConsultsPage.NameEn(byCode)}) is {ConsultsPage.StatusText(byCode.Request.Status).En}."), none);

			var typed = Subject(question);
			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي استشارة تقصد؟", "Which consultation?"), Offer(open, question));

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => Subject(s), s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من استشارة تطابق «{typed}». اختر الاستشارة:",
					$"More than one consultation matches “{typed}”. Choose which:"), Offer(byName, question));

			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0)
				return (null, AskText.Of(
					$"لا توجد استشارة لـ«{typed}» في الحالة المطلوبة. أقرب ما وجدت: {elsewhere[0].Request.RequestNo} — {ConsultsPage.StatusText(elsewhere[0].Request.Status).Ar}.",
					$"No consultation for “{typed}” is in the right state. The nearest: {elsewhere[0].Request.RequestNo} — {ConsultsPage.StatusText(elsewhere[0].Request.Status).En}."), none);

			return (null, AskText.Of($"لم أجد استشارة تطابق «{typed}».", $"No consultation matches “{typed}”."), none);
		}

		/// Latest and most urgent first, each re-asking the whole sentence with the request number.
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalConsultRow> rows, string asked) =>
			rows.OrderByDescending(r => r.Overdue)
				.ThenBy(r => r.Request.DueAt)
				.Take(12)
				.Select(r => new PageChoice(
					Label: IsAr ? r.Name : ConsultsPage.NameEn(r),
					Detail: r.Request.RequestNo + " · "
						+ (IsAr ? r.Department : (string.IsNullOrWhiteSpace(r.DepartmentEn) ? r.Department : r.DepartmentEn))
						+ " · " + (IsAr ? ConsultsPage.UrgencyText(r.Request.Urgency).Ar : ConsultsPage.UrgencyText(r.Request.Urgency).En),
					Photo: r.Photo ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.Request.RequestNo,
					Initials: HospitalUi.Initials(r.Name)))
				.ToList();

		protected PagePlanField PatientField(HospitalConsultRow r) => new(
			"patient", FieldPatient, IsAr ? r.Name : ConsultsPage.NameEn(r),
			Photo: r.Photo ?? string.Empty,
			Detail: string.Join(" · ", new[] { r.Mrn, r.Bed }.Where(x => !string.IsNullOrWhiteSpace(x))),
			Initials: HospitalUi.Initials(r.Name));

		protected PagePlanField RequestField(HospitalConsultRow r) => new(
			"request", FieldRequest,
			r.Request.RequestNo + " · " + (IsAr ? r.Department : (string.IsNullOrWhiteSpace(r.DepartmentEn) ? r.Department : r.DepartmentEn)),
			Detail: string.Join(" · ", new[]
			{
				IsAr ? ConsultsPage.UrgencyText(r.Request.Urgency).Ar : ConsultsPage.UrgencyText(r.Request.Urgency).En,
				IsAr ? ConsultsPage.StatusText(r.Request.Status).Ar : ConsultsPage.StatusText(r.Request.Status).En,
				r.Overdue ? (IsAr ? "تجاوزت وقتها" : "past its deadline") : null,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		/// THE CLINICAL QUESTION, SHOWN IN FULL BEFORE ANYTHING IS CONFIRMED. Taking a consultation
		/// without reading what is being asked is how one gets taken by the wrong specialty.
		protected PagePlanField QuestionField(HospitalConsultRow r) => new(
			"question", FieldAsk, r.Request.Question);

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("requestId"), out var id) ? id : null;
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "اقبل استشارة ..." — somebody has it, and the asking team is told so.
	// -------------------------------------------------------------------------------------------------
	public sealed class ConsultAcceptAction : ConsultActionBase
	{
		public ConsultAcceptAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "consult.accept";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «الاستشارات».",
				"From the menu: Hospital → Inpatient → “Consultations”."),
			AskText.Of("افتح طلب الاستشارة من قائمة الطلبات الواردة لك.",
				"Open the consultation request from the list of requests addressed to you."),
			AskText.Of("اضغط «قبول». يُسجَّل اسمك ووقت القبول، ويصير الطلب مسؤوليتك من هذه اللحظة.",
				"Press “Accept”. Your name and the time are recorded, and the request becomes yours from that moment."),
			AskText.Of("إن لم تستطع الكشف عليه فاسحبه بدلاً من تركه مقبولاً غير مُنجَز — فالطلب المقبول يختفي من طابور الباقين.",
				"If you cannot see the patient, withdraw it rather than leaving it accepted and undone — an accepted request leaves everybody else's queue."),
		};
		public override AskText Title => AskText.Of("قبول استشارة", "Accept a consultation");
		public override AskText Example => AskText.Of("اقبل استشارة سالم", "Accept Salem's consultation");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			// «عليا» IS NOT HERE, AND THAT IS THE POINT. It means "owed by me" — a question about a
			// pile, not an instruction to take one — and claiming it as an act keyword made
			// «الاستشارات اللي عليا» plan an acceptance instead of answering. An act's keywords must
			// be things somebody is TELLING the system to do; the nouns belong to the concept.
			"اقبل الاستشارة", "قبول الاستشارة", "اقبل", "استلمتها", "اخدتها", "هشوفه",
			"accept", "accept consultation", "take it", "i will see", "picked up",
		};

		private static bool Eligible(HospitalConsultRow r) =>
			r.Request.Status == HospitalConsultRequestStatus.Requested && r.CanAnswer;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, "mine", Eligible, AskText.Of(
				"لا توجد استشارة تنتظر القبول عندك.", "No consultation is waiting for you to accept."), ct);
			if (problem != null) return Blocked(FieldRequest, problem, choices);

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُسجَّل باسمك استشارة {row!.Name} ({row.Request.RequestNo}) ويُعلَم الطبيب الطالب أنها معك.",
					$"{ConsultsPage.NameEn(row!)}'s consultation ({row.Request.RequestNo}) will be recorded as yours and the asking doctor told you have it."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), RequestField(row), QuestionField(row),
					// SAYING WHAT THIS IS NOT. Accepting is a message, not an opinion, and people
					// read a green state as "dealt with" unless told otherwise.
					new("act", FieldAct, IsAr
						? "تصبح حالة الاستشارة: مقبولة، باسمك ووقت القبول. هذا إشعار بأنك أخذتها — ولا يُعدّ إجابة،"
							+ " والمهلة تظل تَجري حتى تُكتب الإجابة على الاستشارة نفسها."
						: "The consultation becomes Accepted, in your name and with the time. This says you have taken it —"
							+ " it is not an answer, and the clock keeps running until the answer is written on the consultation itself."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["requestId"] = row.Request.ID.ToString(CultureInfo.InvariantCulture),
					["no"] = row.Request.RequestNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("no") ?? "";
			var r = await ConsultsPage.Svc(Sp).AcceptAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"قُبلت الاستشارة {no} باسمك.", $"Consultation {no} is accepted in your name."),
					null, r.Id, "/Hospital/Consults")
				: new PageDone(false, AskText.Of($"لم تُقبل: {r.Error}", $"Not accepted: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "اسحب استشارة ..." — the asker no longer needs it.
	// -------------------------------------------------------------------------------------------------
	public sealed class ConsultCancelAction : ConsultActionBase
	{
		public ConsultCancelAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "consult.cancel";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التنويم ← «الاستشارات».",
				"From the menu: Hospital → Inpatient → “Consultations”."),
			AskText.Of("افتح الاستشارة واضغط «سحب».",
				"Open the consultation and press “Withdraw”."),
			AskText.Of("اكتب السبب. هذا يُعيد الطلب إلى طابور القسم بدلاً من أن يبقى معلّقًا باسمك.",
				"Give the reason. This returns the request to the department's queue instead of leaving it held in your name."),
		};
		public override AskText Title => AskText.Of("سحب استشارة", "Withdraw a consultation");
		public override AskText Example => AskText.Of("اسحب استشارة سالم — خرج من المستشفى", "Withdraw Salem's consultation — discharged");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اسحب الاستشارة", "الغ الاستشارة", "اسحب", "مش محتاجينها", "لم تعد مطلوبة", "استغنينا",
			"withdraw", "cancel consultation", "no longer needed", "retract",
		};

		private static bool Eligible(HospitalConsultRow r) =>
			HospitalConsultRequestStatus.Open(r.Request.Status) && r.CanCancel;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			// "asked" — the pile this person requested. Withdrawing is the asker's, and the service
			// says so; looking in their own pile means the refusal is about state, not about whose.
			var (row, problem, choices) = await FindAsync(ctx, question, reading, "asked", Eligible, AskText.Of(
				"لا توجد استشارة طلبتها ويمكن سحبها.", "You have no consultation that can be withdrawn."), ct);
			if (problem != null) return Blocked(FieldRequest, problem, choices);

			// THE REASON IS THE RECORD. A request withdrawn with no reason tells the specialty
			// nothing, and the next person to look at this patient cannot tell whether the question
			// was answered elsewhere or simply dropped.
			var reason = Reason(question, row!);
			if (string.IsNullOrWhiteSpace(reason))
				return Blocked(AskText.Of("السبب", "Reason"), AskText.Of(
					$"لماذا تُسحب؟ اكتب السبب في الجملة: «اسحب استشارة {row!.Request.RequestNo} — خرج من المستشفى».",
					$"Why withdraw it? Say the reason in the sentence: “Withdraw consultation {row!.Request.RequestNo} — the patient was discharged”."),
					null, PatientField(row), RequestField(row), QuestionField(row));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُسحب استشارة {row.Name} ({row.Request.RequestNo}) من {row.Department}، بسبب: {reason}.",
					$"{ConsultsPage.NameEn(row)}'s consultation ({row.Request.RequestNo}) to {row.Department} will be withdrawn, because: {reason}."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), RequestField(row), QuestionField(row),
					new("reason", AskText.Of("السبب", "Reason"), reason),
					new("act", FieldAct, IsAr
						? "تصبح حالة الاستشارة: ملغاة، بسببك ووقتك، وتخرج من قائمة التخصص. لا يمكن التراجع — تُطلب من جديد."
						: "The consultation becomes Cancelled, with your reason and the time, and leaves the specialty's list."
							+ " It cannot be undone — it is requested again instead."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["requestId"] = row.Request.ID.ToString(CultureInfo.InvariantCulture),
					["no"] = row.Request.RequestNo,
					["reason"] = reason,
				},
			};
		}

		/// <summary>The words after the dash or colon — the person's own reason, kept verbatim.</summary>
		/// <remarks>
		/// Not stemmed and not rebuilt. A reason is a record somebody will read later, so what goes
		/// in is what was typed. Failing a separator, the subject is used — which is what a short
		/// «اسحب الاستشارة لأنه خرج» leaves behind.
		/// </remarks>
		private string Reason(string question, HospitalConsultRow row)
		{
			var text = (question ?? "").Trim();
			int cut = text.IndexOfAny(new[] { '—', '-', ':', '：', '؛' });
			if (cut >= 0 && cut + 1 < text.Length)
			{
				var tail = text[(cut + 1)..].Trim();
				if (tail.Length >= 3) return tail;
			}
			var left = Subject(question);
			// what is left after the patient's name and the request number is the reason
			var drop = (ArabicText.Fold(row.Name) + " " + ArabicText.Fold(row.NameEn ?? "") + " "
						+ ArabicText.Fold(row.Department)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
						.ToHashSet(StringComparer.Ordinal);
			var kept = ArabicText.Words(left).Where(w => !drop.Contains(w)).ToList();
			return kept.Count >= 2 ? string.Join(" ", kept) : "";
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("no") ?? "";
			var reason = plan.Parameters.GetValueOrDefault("reason");
			var r = await ConsultsPage.Svc(Sp).CancelAsync(ctx, id, reason, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُحبت الاستشارة {no}.", $"Consultation {no} is withdrawn."),
					null, r.Id, "/Hospital/Consults")
				: new PageDone(false, AskText.Of($"لم تُسحب: {r.Error}", $"Not withdrawn: {r.Error}"), r.Error);
		}
	}
}
