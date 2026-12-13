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
	// THE BENCH'S OWN WORK, DONE BY THE ASSISTANT — and the one act deliberately LEFT OUT.
	//
	// COLLECTING A SPECIMEN IS NOT HERE, AND THAT IS THE MOST IMPORTANT LINE IN THIS FILE.
	// HospitalLabService.CollectAsync refuses unless a wristband and a tube label were SCANNED, or
	// an explicit reason is given for why they could not be. That rule exists because drawing blood
	// from the wrong patient is one of the ways a laboratory kills somebody. An assistant cannot
	// scan a wristband, so the only way it could offer "سجّل سحب العينة" is by sending the override
	// — which would turn a safety control into a sentence anybody can type. A capability that can
	// only be delivered by defeating a safety rule is not a capability; it is the rule's exit.
	//
	// WHAT IS HERE IS THE PAPERWORK AROUND THE BENCH, never the clinical judgement:
	//   · receiving a specimen the lab is holding,
	//   · releasing a result whose values are already entered,
	//   · recording that a doctor was told about a critical value.
	// Every one calls the service method the screen's own button calls, so the state machine, the
	// two-person rule on verification, the microbiology hand-off and the patient's SMS are the
	// bench's, not a second implementation that will drift from it.
	//
	// AN ORDER IS NAMED BY ITS ACCESSION NUMBER, AND THAT IS WHY THIS IS SAFER THAN THE DESK'S.
	// A barcode is unique and it is printed on the tube in the person's hand. A patient name is
	// accepted too, because people speak in names — but a name that reaches more than one order
	// stops and asks, exactly as the desk does. And an act with nothing named at all does not
	// refuse: it offers the rows it COULD act on as things to press, which is the whole list of
	// work the act is for.
	// =================================================================================================

	/// Shared machinery for the bench's acts: resolving which order, and saying why not.
	public abstract class LabActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected LabActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => LabPage.PageKey;
		/// The bench's acts belong on the lab screens and nowhere else. Unlike the desk's "the
		/// patient is here", none of these is something a person elsewhere in the hospital does.
		public string Module => EntityRegistry.ScopeHospital;
		public abstract string Action { get; }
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

		protected static readonly AskText FieldOrder = AskText.Of("الطلب", "Order");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldState = AskText.Of("الحالة", "State");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>What is left of the sentence once the act's own words are taken out.</summary>
		/// <remarks>
		/// The same subtraction the desk's acts use, and for the same reason: it is never turned
		/// into a query. What survives is handed to a match over rows the caller is already
		/// permitted to see, so the worst a bad subtraction can do is fail to find something.
		/// </remarks>
		protected string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems();
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		protected static AskText Stage(string status) => status switch
		{
			HospitalLabStatus.Ordered => AskText.Of("مطلوبة، لم تُسحب العينة", "ordered, no specimen yet"),
			HospitalLabStatus.Collected => AskText.Of("سُحبت العينة ولم تصل المختبر", "collected, not yet received"),
			HospitalLabStatus.Received => AskText.Of("في المختبر ولم تُدخل النتيجة", "in the lab, no result entered"),
			HospitalLabStatus.Resulted => AskText.Of("أُدخلت النتيجة وتنتظر الاعتماد", "resulted, awaiting verification"),
			HospitalLabStatus.Verified => AskText.Of("معتمدة", "verified"),
			_ => AskText.Of(status, status),
		};

		/// <summary>Does every word of <paramref name="typed"/> appear in the row's patient name?</summary>
		/// <remarks>
		/// BY WORDS AND BY STEM, NOT BY SUBSTRING. A substring match treats «سالم» as a hit inside
		/// «مُسالم», and a raw comparison fails on the definite article, which attaches to the word
		/// — so «المريض احمد» and «أحمد» must meet. Stemming both sides answers both at once.
		/// </remarks>
		private static bool NameMatches(string typed, HospitalLabRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.PatientName) + " " + ArabicText.Fold(r.PatientNameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// <summary>The order this act is about — or a problem, or the rows it could be.</summary>
		/// <param name="eligible">The rows this act can actually act on; everything else is context.</param>
		protected async Task<(HospitalLabRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, Func<HospitalLabRow, bool> eligible,
			AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var all = await LabPage.Svc(Sp).WorklistAsync(ctx, null, null, ct);
			var open = all.Where(eligible).ToList();
			var typed = Subject(question);

			// NOTHING NAMED. Not a refusal — the work itself is the answer. «اعتمد النتيجة» with
			// three results waiting means "show me the three", and pressing one re-runs the whole
			// act, gate and all, with the accession number that resolves to exactly one row.
			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي طلب تقصد؟", "Which order?"), Offer(open, question));

			// THE BARCODE FIRST. It is printed on the tube in their hand, it is unique, and it
			// cannot be two people.
			// THE SEPARATORS COME OFF BOTH SIDES. «24-000123» folds to two words, so comparing it
			// against a typed word — or against the whole folded sentence — could never match, and
			// the act answered its own printed barcode with "no order matches". ArabicText.SaysCode
			// reduces both to letters and digits, which is what a person means when they write it
			// as «24-000123», «24 000123» or «24000123».
			var byAccession = all.FirstOrDefault(r => ArabicText.SaysCode(typed, r.AccessionNo));
			if (byAccession != null)
			{
				// FOUND, BUT PERHAPS NOT ACTIONABLE — and saying WHICH is the useful half. "There
				// is no such order" and "that one has not been resulted yet" send a technician to
				// two completely different places.
				if (!eligible(byAccession))
					return (null, AskText.Of(
						$"الطلب {byAccession.AccessionNo} ({byAccession.PatientName}) حالته: {Stage(byAccession.Status).Ar}.",
						$"Order {byAccession.AccessionNo} ({byAccession.PatientNameEn}) is {Stage(byAccession.Status).En}."), none);
				return (byAccession, null, none);
			}

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => Subject(s), s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من طلب يطابق «{typed}». اختر الطلب:",
					$"More than one order matches “{typed}”. Choose which:"), Offer(byName, question));

			// The name reached nothing this act can touch — but it may well reach an order in
			// another state, and that is what the person needs told.
			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0)
				return (null, AskText.Of(
					$"لا يوجد طلب لـ«{typed}» في الحالة المطلوبة. أقرب ما وجدت: {elsewhere[0].AccessionNo} — {Stage(elsewhere[0].Status).Ar}.",
					$"No order for “{typed}” is in the right state. The nearest: {elsewhere[0].AccessionNo} — {Stage(elsewhere[0].Status).En}."), none);

			return (null, AskText.Of(
				$"لم أجد طلبًا يطابق «{typed}».",
				$"No order matches “{typed}”."), none);
		}

		/// <summary>The rows as things to press, each re-asking the SAME SENTENCE with the barcode.</summary>
		/// <remarks>
		/// WHAT IS PRESSED MUST SAY EVERYTHING THAT WAS TYPED. This used to rebuild the question
		/// from the act's first keyword plus the accession number, which works for an act that
		/// takes nothing else and silently destroys one that does: «بلغت د. أحمد زكريا بالنتيجة»
		/// became «بلغت 24-000123», the name of the person who was called went with it, and the
		/// act then blocked on «مَن أبلغت؟» — having just been told. The owner met the same shape
		/// at the front desk and called the behaviour what it was. So the person's own words are
		/// carried through, and only the barcode is added.
		///
		/// Each row carries the patient's face: a list of accession numbers with no person
		/// attached is a list nobody can check.
		/// </remarks>
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalLabRow> rows, string asked) =>
			rows.OrderByDescending(r => r.Priority == HospitalLabPriority.Stat)
				.ThenBy(r => r.OrderedAt)
				.Take(12)
				.Select(r => new PageChoice(
					Label: r.PatientName,
					Detail: r.AccessionNo + " · " + (IsAr ? r.Name : (string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn)),
					Photo: r.PatientPhoto ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.AccessionNo,
					Initials: HospitalUi.Initials(r.PatientName)))
				.ToList();

		protected PagePlanField PatientField(HospitalLabRow r) => new(
			"patient", FieldPatient,
			IsAr ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn),
			Photo: r.PatientPhoto ?? string.Empty,
			Detail: r.Mrn,
			Initials: HospitalUi.Initials(r.PatientName));

		protected PagePlanField OrderField(HospitalLabRow r) => new(
			"order", FieldOrder,
			r.AccessionNo + " · " + (IsAr ? r.Name : (string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn)),
			Detail: r.Priority == HospitalLabPriority.Stat ? (IsAr ? "عاجل" : "Stat")
				: r.Priority == HospitalLabPriority.Urgent ? (IsAr ? "مستعجل" : "Urgent") : null);

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("orderId"), out var id) ? id : null;
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "استلم العينة ..." — the specimen reaches the bench.
	// -------------------------------------------------------------------------------------------------
	public sealed class LabReceiveAction : LabActionBase
	{
		public LabReceiveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "lab.receive";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «المختبر».",
				"From the menu: Hospital → Diagnostics → “Laboratory”."),
			AskText.Of("من قائمة العينات الواردة، ابحث عن العينة ببيانات المريض أو برقم الطلب.",
				"From the incoming specimens list, find it by patient details or request number."),
			AskText.Of("اضغط «استلام». يسجّل هذا أن العينة صارت في عهدة المختبر، باسمك ووقتك.",
				"Press “Receive”. This records that the specimen is now in the laboratory's custody, with your name and the time."),
			AskText.Of("الاستلام خطوة منفصلة عن إدخال النتيجة عن قصد — ليتبيّن الفرق بين عينة ضاعت في الطريق وعينة وصلت ولم تُشغَّل بعد.",
				"Receiving is deliberately separate from entering the result — so a specimen lost in transit is distinguishable from one that arrived and has not been worked yet."),
		};
		public override string Action => HospitalActions.Lab;
		public override AskText Title => AskText.Of("استلام عينة في المختبر", "Receive a specimen");
		public override AskText Example => AskText.Of("استلم العينة 24-000123", "Receive specimen 24-000123");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"استلم العينة", "استلام العينة", "استلم", "وصلت العينة", "تسلمت العينة", "دخلت المختبر",
			"receive specimen", "receive sample", "received", "specimen arrived",
		};

		private static bool Eligible(HospitalLabRow r) => r.Status == HospitalLabStatus.Collected;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد عينة مسحوبة تنتظر الاستلام.", "No collected specimen is waiting to be received."), ct);
			if (problem != null) return Blocked(FieldOrder, problem, choices);

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل استلام عينة {row!.PatientName} (الطلب {row.AccessionNo}) في المختبر.",
					$"Specimen for {row!.PatientNameEn} (order {row.AccessionNo}) will be recorded as received in the lab."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), OrderField(row),
					new("state", FieldState, IsAr ? Stage(row.Status).Ar : Stage(row.Status).En),
					new("act", FieldAct, IsAr
						? "تصبح حالة الطلب: في المختبر، ويُسجَّل وقت الاستلام واسم المستلم"
						: "The order becomes Received, with the time and who received it"),
				},
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			var r = await LabPage.Svc(Sp).ReceiveAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"استُلمت عينة الطلب {acc}.", $"Specimen for order {acc} received."),
					null, r.Id, "/Hospital/Lab/" + id.ToString(CultureInfo.InvariantCulture))
				: new PageDone(false, AskText.Of($"لم يُسجَّل الاستلام: {r.Error}", $"Not received: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "اعتمد نتيجة ..." — the result is released to the doctor.
	// -------------------------------------------------------------------------------------------------
	public sealed class LabVerifyAction : LabActionBase
	{
		public LabVerifyAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "lab.verify";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «المختبر».",
				"From the menu: Hospital → Diagnostics → “Laboratory”."),
			AskText.Of("افتح النتيجة من قائمة النتائج المنتظرة الاعتماد.",
				"Open the result from the list awaiting verification."),
			AskText.Of("راجع القيم. بعد الاعتماد يرى الطبيب النتيجة وقد يبني عليها قرارًا علاجيًا.",
				"Check the values. Once verified the doctor sees the result and may act on it clinically."),
			AskText.Of("اضغط «اعتماد». يرفض النظام أن يكون من أدخل النتيجة هو نفسه من يعتمدها — وليس هذا تعويقًا، بل هو المراجعة.",
				"Press “Verify”. The system refuses to let the person who entered a result be the one who verifies it — that is not an obstacle, it is the check."),
			AskText.Of("وإن كانت القيمة حرجة تولَّد تنبيه يجب تبليغه للطبيب وتسجيل التبليغ.",
				"If a value is critical an alert is raised, and the call to the doctor must be made and recorded."),
		};
		/// NOT `lab`. Releasing a result to a doctor is the lab's second signature and it has its
		/// own permission; the service additionally refuses the person who entered the values.
		/// Neither rule is restated here — both are the bench's, and this act only reaches them.
		public override string Action => HospitalActions.LabVerify;
		public override AskText Title => AskText.Of("اعتماد نتيجة", "Verify a result");
		public override AskText Example => AskText.Of("اعتمد نتيجة 24-000123", "Verify result 24-000123");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اعتمد النتيجة", "اعتماد النتيجة", "اعتمد", "اعتماد", "صدق النتيجة", "اطلق النتيجة",
			"افرج عن النتيجة", "وقع النتيجة",
			"verify", "verify result", "release result", "sign out", "approve result",
		};

		private static bool Eligible(HospitalLabRow r) => r.Status == HospitalLabStatus.Resulted;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد نتيجة تنتظر الاعتماد.", "No result is waiting to be verified."), ct);
			if (problem != null) return Blocked(FieldOrder, problem, choices);

			var fields = new List<PagePlanField>
			{
				PatientField(row!), OrderField(row!),
				new("state", FieldState, IsAr ? Stage(row!.Status).Ar : Stage(row!.Status).En),
				new("act", FieldAct, IsAr
					? "تُعتمد النتيجة ويراها الطبيب، وتُرسل للمريض رسالة أن نتيجته جاهزة"
					: "The result is released to the doctor, and the patient is texted that it is ready"),
			};
			// A CRITICAL VALUE IS SAID OUT LOUD BEFORE THE SIGNATURE, not after it. Verifying does
			// not tell anybody; a phone call does, and that call is a separate act below.
			if (row!.CriticalOpen)
				fields.Add(new PagePlanField("critical", AskText.Of("تنبيه", "Warning"), null,
					AskText.Of(
						"هذه نتيجة حرجة ولم يُسجَّل تبليغ الطبيب بها. الاعتماد لا يُبلِّغ أحدًا — بلِّغ أولًا ثم اعتمد.",
						"This is a critical result and no one has been recorded as told. Verifying notifies nobody — call first, then verify.")));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُعتمد نتيجة {row.PatientName} (الطلب {row.AccessionNo}) ويراها الطبيب.",
					$"The result for {row.PatientNameEn} (order {row.AccessionNo}) will be released to the doctor."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			var now = DateTime.UtcNow;
			var r = await LabPage.Svc(Sp).VerifyAsync(ctx, id, ctx.EmployeeId, now, ct);
			if (!r.Ok)
				return new PageDone(false, AskText.Of($"لم تُعتمد النتيجة: {r.Error}", $"Not verified: {r.Error}"), r.Error);

			// THE SCREEN'S BUTTON DOES THIS TOO, so this does it: an urgent result out of range
			// tells the doctor who asked for it. Leaving it out would make the assistant's path a
			// quieter one than the button's, which is the worst kind of difference between them.
			await LabAlerts(Sp).NotifyAbnormalAsync(ctx, HospitalAlertSource.Lab, id, ctx.EmployeeId, now, ct);

			return new PageDone(true, AskText.Of($"اعتُمدت نتيجة الطلب {acc}.", $"Result for order {acc} verified."),
				null, r.Id, "/Hospital/Lab/" + id.ToString(CultureInfo.InvariantCulture));
		}

		private static HospitalLabAlertService LabAlerts(IServiceProvider sp) =>
			Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<HospitalLabAlertService>(sp);
	}

	// -------------------------------------------------------------------------------------------------
	// 3. "بلّغت د. فلان بالنتيجة الحرجة" — the call that was made, written down.
	// -------------------------------------------------------------------------------------------------
	public sealed class LabAcknowledgeCriticalAction : LabActionBase
	{
		public LabAcknowledgeCriticalAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "lab.critical.ack";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← التشخيص ← «المختبر».",
				"From the menu: Hospital → Diagnostics → “Laboratory”."),
			AskText.Of("افتح النتيجة الحرجة من قائمة التنبيهات.",
				"Open the critical result from the alerts list."),
			AskText.Of("كلّم الطبيب فعلًا أولًا. هذه الخطوة تسجّل مكالمة وقعت، ولا تُجري المكالمة.",
				"Actually call the doctor first. This step records that a call happened; it does not make the call."),
			AskText.Of("اكتب من أُبلِغ ومتى. يُسجَّل هذا باسمك ووقتك ويبقى في ملف المريض دائمًا.",
				"Record who was told and when. It is stored with your name and the time and stays in the patient's file permanently."),
		};
		public override string Action => HospitalActions.Lab;
		public override AskText Title => AskText.Of("تسجيل تبليغ نتيجة حرجة", "Record a critical-result call");
		public override AskText Example => AskText.Of(
			"بلغت د. أحمد زكريا بنتيجة 24-000123", "Told Dr Ahmed Zakarya about result 24-000123");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"بلغت", "ابلغت", "تبليغ", "بلغ", "اتصلت", "كلمت", "تم التبليغ", "سجل التبليغ",
			"told", "informed", "called", "notified", "acknowledge critical", "read back",
		};

		private static bool Eligible(HospitalLabRow r) => r.CriticalOpen;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد نتيجة حرجة تنتظر التبليغ.", "No critical result is waiting to be reported."), ct);
			if (problem != null) return Blocked(FieldOrder, problem, choices);

			// WHOM YOU TOLD IS THE RECORD, not a decoration on it. The service refuses an empty
			// note and this refuses it earlier, with the reason under the field, because a critical
			// value signed off as "acknowledged by nobody in particular" is a record that proves
			// nothing on the day somebody asks who was called.
			var whom = Whom(question, row!);
			if (string.IsNullOrWhiteSpace(whom))
				return Blocked(AskText.Of("مَن أبلغت؟", "Whom did you tell?"), AskText.Of(
					"اكتب اسم مَن أبلغته بالنتيجة: «بلغت د. أحمد زكريا بنتيجة " + row!.AccessionNo + "».",
					"Name the person you told: “Told Dr Ahmed Zakarya about result " + row!.AccessionNo + "”."),
					null, PatientField(row), OrderField(row));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل أنك أبلغت «{whom}» بالنتيجة الحرجة للطلب {row!.AccessionNo}.",
					$"It will be recorded that you told “{whom}” about the critical result on order {row!.AccessionNo}."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), OrderField(row),
					new("whom", AskText.Of("مَن أُبلغ", "Who was told"), whom),
					new("act", FieldAct, IsAr
						? "يُسجَّل وقت التبليغ واسمك ومَن أبلغته، وتخرج النتيجة من قائمة الحرجة المعلّقة"
						: "The time, your name and whom you told are recorded, and the result leaves the pending-critical list"),
				},
				Parameters = new Dictionary<string, string?>
				{
					["orderId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["accession"] = row.AccessionNo,
					["note"] = whom,
				},
			};
		}

		/// <summary>Whom the sentence says was told — the words left after the act's and the order's.</summary>
		private string Whom(string question, HospitalLabRow row)
		{
			var typed = Subject(question);
			if (typed.Length == 0) return "";
			var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				ArabicText.Fold(row.AccessionNo), ArabicText.Fold(row.Mrn),
			};
			// The patient's own name is not whom you told; it is which result you are talking about.
			foreach (var w in (ArabicText.Fold(row.PatientName) + " " + ArabicText.Fold(row.PatientNameEn ?? ""))
					.Split(' ', StringSplitOptions.RemoveEmptyEntries))
				drop.Add(w);
			var kept = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => !drop.Contains(w)).ToList();
			return string.Join(" ", kept).Trim();
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var note = plan.Parameters.GetValueOrDefault("note");
			var acc = plan.Parameters.GetValueOrDefault("accession") ?? "";
			var r = await LabPage.Svc(Sp).AcknowledgeCriticalAsync(ctx, id, note, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"سُجِّل تبليغ النتيجة الحرجة للطلب {acc}.",
						$"The critical-result call for order {acc} is recorded."),
					null, r.Id, "/Hospital/Lab/" + id.ToString(CultureInfo.InvariantCulture))
				: new PageDone(false, AskText.Of($"لم يُسجَّل التبليغ: {r.Error}", $"Not recorded: {r.Error}"), r.Error);
		}
	}
}
