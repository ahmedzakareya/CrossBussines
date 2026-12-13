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
	// THE COUNTER'S OWN WORK — and, as at the bench, the line the assistant does not cross.
	//
	// The pharmacy screen has had an assistant that could READ it since the front desk got one. It
	// could say what was waiting and who had waited longest, and it could do nothing at all, which
	// made it the one screen in the hospital where the assistant was a commentator. These are its
	// two hands: review a prescription, and dispense a reviewed one. Both call the method the
	// screen's own button calls, so the formulary rules, the committee approvals, the compounding
	// release, the batch picking and the patient's bill stay the pharmacy's and are not re-stated
	// here in a second, drifting copy.
	//
	// A PRESCRIPTION CARRYING A WARNING IS NOT REVIEWED BY TYPING A SENTENCE.
	// HospitalPharmacyService marks a row with a warning when a prescribed drug meets something in
	// the patient's allergy list, or when the same item appears twice. The screen then shows the
	// pharmacist WHICH drug and WHICH allergy, and they decide with that in front of them. This
	// panel cannot show it — the queue deliberately names no medicines, because it is read at a
	// counter with patients standing on the other side of it — so a "verify" typed here would be a
	// signature given blind on exactly the prescriptions where the signature is the whole point.
	// So those stop, with the reason under the field and a link to the prescription. The assistant
	// does the paperwork; it does not take the clinical decision, and it does not pretend the
	// decision was taken because a sentence was typed.
	//
	// DISPENSING IS ALL-OR-NOTHING, AND THE PLAN SAYS SO. The act gives every line everything it
	// still owes — the button's own default. Giving PART of a prescription means a quantity per
	// line, which is a form, not a sentence; a partial fill stays on the screen where the numbers
	// are typed. If the store is short, the service refuses the whole thing and its words are
	// repeated verbatim rather than softened.
	// =================================================================================================

	/// Shared machinery for the counter's acts: which prescription, and why not.
	public abstract class PharmacyActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected PharmacyActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PharmacyPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// BOTH ACTS CARRY `pharmacy`, WHICH THE PAGE'S READ DELIBERATELY DOES NOT. Saying aloud
		/// what is already drawn on the screen is a `read`; signing a review and taking stock out
		/// of the store are not, and that is where the authority genuinely differs.
		public string Action => HospitalActions.Pharmacy;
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

		protected static readonly AskText FieldRx = AskText.Of("الروشتة", "Prescription");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldState = AskText.Of("الحالة", "State");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		/// <summary>What is left of the sentence once the act's own words are taken out.</summary>
		/// <remarks>
		/// Name-safe stems on both sides. The ordinary stem takes the first letter off a short word
		/// when it looks like a preposition, which is how «ليان» came to be the same word as
		/// «بيان» and a child's name was subtracted from her own question.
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

		/// The page's words, not a second set beside them — two tables of the same five states
		/// drift, and the drift shows up as the queue and the plan disagreeing about one row.
		protected static AskText Stage(string status) => PharmacyPage.Stage(status);

		/// <summary>Does every word of <paramref name="typed"/> appear in the row's patient name?</summary>
		private static bool NameMatches(string typed, HospitalRxRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.PatientName) + " " + ArabicText.Fold(r.PatientNameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}


		/// <summary>The prescription this act is about — or a problem, or the rows it could be.</summary>
		/// <param name="eligible">The rows this act can act on; everything else is context for a better refusal.</param>
		protected async Task<(HospitalRxRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, Func<HospitalRxRow, bool> eligible,
			AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var all = await PharmacyPage.Svc(Sp).QueueAsync(ctx, null, ct);
			var open = all.Where(eligible).ToList();
			var typed = Subject(question);

			// NOTHING NAMED IS NOT A REFUSAL. «اصرف الروشتة» with four reviewed and waiting means
			// "show me the four"; pressing one re-runs this act, gate and all, with a number that
			// resolves to exactly one row.
			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي روشتة تقصد؟", "Which prescription?"), Offer(open, question));

			// THE PRESCRIPTION NUMBER FIRST, THEN THE FILE NUMBER. Both are printed, both are
			// unique, and neither can be two people.
			var byCode = all.FirstOrDefault(r => ArabicText.SaysCode(typed, r.RxNo) || ArabicText.SaysCode(typed, r.Mrn));
			if (byCode != null)
			{
				// FOUND BUT NOT ACTIONABLE — and saying WHICH is the useful half. "No such
				// prescription" and "that one is already dispensed" send a pharmacist to two
				// completely different places.
				if (!eligible(byCode))
					return (null, AskText.Of(
						$"الروشتة {byCode.RxNo} ({byCode.PatientName}) حالتها: {Stage(byCode.Status).Ar}.",
						$"Prescription {byCode.RxNo} ({NameEn(byCode)}) is {Stage(byCode.Status).En}."), none);
				return (byCode, null, none);
			}

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => Subject(s), s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من روشتة تطابق «{typed}». اختر الروشتة:",
					$"More than one prescription matches “{typed}”. Choose which:"), Offer(byName, question));

			// The name reached nothing this act can touch, but it may well reach a prescription in
			// another state — which is the thing the person at the counter actually needs told.
			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0)
				return (null, AskText.Of(
					$"لا توجد روشتة لـ«{typed}» في الحالة المطلوبة. أقرب ما وجدت: {elsewhere[0].RxNo} — {Stage(elsewhere[0].Status).Ar}.",
					$"No prescription for “{typed}” is in the right state. The nearest: {elsewhere[0].RxNo} — {Stage(elsewhere[0].Status).En}."), none);

			return (null, AskText.Of(
				$"لم أجد روشتة تطابق «{typed}».",
				$"No prescription matches “{typed}”."), none);
		}

		/// <summary>The rows as things to press — each re-asking the SAME SENTENCE with the number.</summary>
		/// <remarks>
		/// The question is the person's own words plus the prescription number, never the act's
		/// keyword plus the number: rebuilding it from the keyword throws away everything else the
		/// sentence said, which at the front desk silently deleted the doctor's name from a
		/// walk-in and left the act blocked on a question it had just been answered.
		/// </remarks>
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalRxRow> rows, string asked) =>
			rows.OrderByDescending(r => HospitalRxPriority.Rank(r.Priority) == 0)
				.ThenBy(r => r.PrescribedAt)
				.Take(12)
				.Select(r => new PageChoice(
					Label: r.PatientName,
					Detail: r.RxNo + " · " + (IsAr ? PageSay.Ar(r.Items, PageSay.Items) : PageSay.En(r.Items, "item", "items")),
					Photo: r.PatientPhoto ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.RxNo,
					Initials: HospitalUi.Initials(r.PatientName)))
				.ToList();

		protected static string NameEn(HospitalRxRow r) =>
			string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn;

		protected PagePlanField PatientField(HospitalRxRow r) => new(
			"patient", FieldPatient, IsAr ? r.PatientName : NameEn(r),
			Photo: r.PatientPhoto ?? string.Empty,
			Detail: r.Mrn,
			Initials: HospitalUi.Initials(r.PatientName));

		/// The prescription as a line: its number, how many items, and who wrote it — never which
		/// medicines. Same rule the queue draws, for the same reason: people are standing there.
		protected PagePlanField RxField(HospitalRxRow r) => new(
			"rx", FieldRx,
			r.RxNo + " · " + (IsAr ? PageSay.Ar(r.Items, PageSay.Items) : PageSay.En(r.Items, "item", "items")),
			Detail: string.Join(" · ", new[]
			{
				IsAr ? r.Doctor : (string.IsNullOrWhiteSpace(r.DoctorEn) ? r.Doctor : r.DoctorEn),
				r.Priority == HospitalRxPriority.Stat ? (IsAr ? "عاجلة" : "Stat") : null,
			}.Where(x => !string.IsNullOrWhiteSpace(x))));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("rxId"), out var id) ? id : null;

		/// The screen opens straight onto this prescription: the queue GET takes an `rx`.
		protected static string Url(int id) => "/Hospital/Pharmacy?rx=" + id.ToString(CultureInfo.InvariantCulture);
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "راجع الروشتة ..." — the pharmacist's review, which is a signature.
	// -------------------------------------------------------------------------------------------------
	public sealed class PharmacyVerifyAction : PharmacyActionBase
	{
		public PharmacyVerifyAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "pharmacy.verify";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← الصيدلية ← «قائمة الصرف».",
				"From the menu: Hospital → Pharmacy → “Dispensing queue”."),
			AskText.Of("افتح الروشتة من قائمة الروشتات المنتظرة المراجعة.",
				"Open the prescription from the list awaiting review."),
			AskText.Of("راجع الجرعة والتعارضات والحساسية المسجَّلة على المريض. هذا عمل الصيدلي، وليس ختمًا.",
				"Check the dose, the interactions and the patient's recorded allergies. This is the pharmacist's work, not a rubber stamp."),
			AskText.Of("اضغط «مراجعة». لا تُصرَف الوصفة قبل هذه المراجعة.",
				"Press “Review”. The prescription cannot be dispensed before this review."),
		};
		public override AskText Title => AskText.Of("مراجعة روشتة", "Review a prescription");
		public override AskText Example => AskText.Of("راجع روشتة RX-00042", "Review prescription RX-00042");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"راجع الروشتة", "مراجعة الروشتة", "راجع", "مراجعة", "اعتمد الروشتة", "اعتماد الروشتة",
			"وافق على الروشتة", "خلص المراجعة",
			"review prescription", "review", "verify prescription", "approve prescription",
		};

		private static bool Eligible(HospitalRxRow r) => r.Status == HospitalDispenseStatus.New;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد روشتة تنتظر المراجعة.", "No prescription is waiting to be reviewed."), ct);
			if (problem != null) return Blocked(FieldRx, problem, choices);

			// THE ONE THAT STOPS HERE. A warning means a prescribed drug met the patient's allergy
			// list, or the same item was written twice. Deciding that needs the drug, the allergy
			// and the pharmacist's judgement side by side — which is the prescription screen, and
			// cannot be this panel without naming medicines out loud at a counter. So this does not
			// offer a signature it cannot inform.
			if (row!.HasWarning)
				return Blocked(AskText.Of("تنبيه دوائي", "Drug warning"), AskText.Of(
					$"الروشتة {row.RxNo} عليها تنبيه دوائي (تعارض مع حساسية المريض أو صنف مكرر)."
						+ " المراجعة هنا توقيع بلا رؤية التفاصيل — افتح الروشتة وراجعها على الشاشة.",
					$"Prescription {row.RxNo} carries a drug warning (a clash with the patient's allergies, or a"
						+ " repeated item). Reviewing it here would be a signature without the detail — open the"
						+ " prescription and review it on the screen."),
					null, PatientField(row), RxField(row));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُسجَّل مراجعتك لروشتة {row.PatientName} ({row.RxNo}) وتصبح جاهزة للصرف.",
					$"Your review of {NameEn(row)}'s prescription ({row.RxNo}) will be recorded and it becomes ready to dispense."),
				Fields = new List<PagePlanField>
				{
					PatientField(row), RxField(row),
					new("state", FieldState, IsAr ? Stage(row.Status).Ar : Stage(row.Status).En),
					new("act", FieldAct, IsAr
						? "تصبح حالة الروشتة: روجعت، ويُسجَّل وقت المراجعة واسمك. لا يخرج دواء من المخزن بهذه الخطوة."
						: "The prescription becomes Reviewed, with the time and your name. No medicine leaves the store at this step."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["rxId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["rxNo"] = row.RxNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("rxNo") ?? "";
			var r = await PharmacyPage.Svc(Sp).VerifyAsync(ctx, id, null, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"روجعت الروشتة {no}.", $"Prescription {no} reviewed."),
					null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم تُسجَّل المراجعة: {r.Error}", $"Not reviewed: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "اصرف الروشتة ..." — the medicine leaves the store and the patient is charged.
	// -------------------------------------------------------------------------------------------------
	public sealed class PharmacyDispenseAction : PharmacyActionBase
	{
		public PharmacyDispenseAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "pharmacy.dispense";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← الصيدلية ← «قائمة الصرف».",
				"From the menu: Hospital → Pharmacy → “Dispensing queue”."),
			AskText.Of("افتح الروشتة المراجَعة.",
				"Open the reviewed prescription."),
			AskText.Of("جهّز الأصناف وتأكد من الكميات. يُخصم الصرف من رصيد الصيدلية فعليًا.",
				"Prepare the items and check the quantities. Dispensing draws the stock down for real."),
			AskText.Of("اضغط «صرف». هذه خطوة لا تُستردّ: صار الدواء مع المريض، وأي تصحيح يكون واقعة جديدة مسجَّلة لا حذفًا للقديمة.",
				"Press “Dispense”. This does not come back: the medicine is now with the patient, and any correction is a new recorded event rather than an erasure of the old one."),
		};
		public override AskText Title => AskText.Of("صرف روشتة", "Dispense a prescription");
		public override AskText Example => AskText.Of("اصرف روشتة RX-00042", "Dispense prescription RX-00042");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اصرف الروشتة", "صرف الروشتة", "اصرف", "صرف", "سلم الدواء", "تسليم الدواء",
			"اعطي الدواء", "خلص الروشتة",
			"dispense", "dispense prescription", "hand over medicine", "give medicine",
		};

		private static bool Eligible(HospitalRxRow r) => HospitalDispenseStatus.Dispensable(r.Status);

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد روشتة مراجَعة تنتظر الصرف.", "No reviewed prescription is waiting to be dispensed."), ct);
			if (problem != null) return Blocked(FieldRx, problem, choices);

			var fields = new List<PagePlanField>
			{
				PatientField(row!), RxField(row!),
				new("state", FieldState, IsAr ? Stage(row!.Status).Ar : Stage(row!.Status).En),
				// SAYING WHAT IT COSTS BEFORE IT IS CONFIRMED. Dispensing moves stock AND bills the
				// patient; a confirmation that only mentions the medicine is a half-truth about an
				// act that reaches the ledger.
				new("act", FieldAct, IsAr
					? "يخرج كل ما هو مستحق على كل سطر من مخزن الصيدلية، ويُضاف ما خرج إلى فاتورة المريض."
						+ " العملية كلٌّ لا يتجزأ: إن تعذّر سطر لم يخرج شيء."
					: "Everything each line still owes leaves the pharmacy store, and what left is added to the"
						+ " patient's bill. It is all-or-nothing: if one line cannot be given, nothing is."),
			};
			if (row!.Status == HospitalDispenseStatus.Partial)
				fields.Add(new PagePlanField("partial", AskText.Of("صرف سابق", "Earlier dispense"),
					IsAr ? "صُرف جزء من هذه الروشتة من قبل؛ سيخرج الآن الباقي المستحق فقط."
						 : "Part of this prescription was already dispensed; only what is still owed will leave now."));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُصرف لـ{row.PatientName} ما هو مستحق على روشتة {row.RxNo} ({PageSay.Ar(row.Items, PageSay.Items)}) ويُحمَّل على الفاتورة.",
					$"What is owed on {NameEn(row)}'s prescription {row.RxNo} ({row.Items} items) will be dispensed and billed."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["rxId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["rxNo"] = row.RxNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("rxNo") ?? "";
			// No quantities: every line gives all it still owes, which is the screen button's own
			// default. A partial fill is a number per line and belongs on the screen that has them.
			var r = await PharmacyPage.Svc(Sp).DispenseAsync(ctx, id, ctx.EmployeeId, ctx.UserId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"صُرفت الروشتة {no}.", $"Prescription {no} dispensed."),
					null, r.Id, Url(id))
				// THE SERVICE'S OWN WORDS, UNSOFTENED. "Map the cost-of-goods account first" and
				// "this needs the formulary committee" are different problems with different people
				// to go to, and a tidy "could not dispense" would hide which one happened.
				: new PageDone(false, AskText.Of($"لم تُصرف الروشتة: {r.Error}", $"Not dispensed: {r.Error}"), r.Error);
		}
	}
}
