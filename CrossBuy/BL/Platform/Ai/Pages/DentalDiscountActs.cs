using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// TREATMENT-PLAN DISCOUNTS, read aloud on the plans screen — and a manager's decision, said instead of pressed.
	//
	//   · «كم طلب خصم ينتظر الموافقة؟»     → every discount waiting, with its plan, percent, reason and who asked.
	//   · «كم الخصم على خطة TP-2026-0005؟» → the discount in force, what it has saved, and the plan's requests.
	//   · «وافق على خصم الخطة TP-…»         → the act: approve the waiting discount.
	//   · «ارفض خصم الخطة TP-… لأن …»       → the act: refuse it, with the reason (the service requires one).
	//
	// From dental phase 3c: up to the billing settings' limit a discount applies at once; above it, it waits for a
	// manager OTHER than the one who asked. NOTHING HERE DECIDES: HospitalDentalDiscountService.DecideAsync asks the
	// authority (manage), the status and the four-eyes rule again on confirm. This layer reads the same rules into
	// the plan so a refusal is said before the confirm.
	// =================================================================================================
	public static class DentalDiscounts
	{
		internal static HospitalDentalDiscountService Svc(IServiceProvider sp) => ActivatorUtilities.CreateInstance<HospitalDentalDiscountService>(sp);

		internal static readonly PageSay.ArNoun Requests = new("لا طلبات", "طلب واحد", "طلبان", "طلبات", "طلبًا");

		/// A plan as a sentence names it.
		public sealed record PlanRef(int Id, string PlanNo, string Patient, string PatientEn, string Mrn, string? Photo, int? CurrencyId, decimal? DiscountPct)
		{
			public string PatientName(bool ar) => ar || string.IsNullOrWhiteSpace(PatientEn) ? Patient : PatientEn;
		}

		/// A discount waiting for a manager.
		public sealed record Waiting(int Id, PlanRef Plan, decimal Pct, string Reason, int RequestedBy, string Requester, string RequesterEn, DateTime RequestedAt);

		internal static async Task<IReadOnlyList<PlanRef>> PlansAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var rows = await (from p in db.Set<HospitalDentalPlan>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId)
							  join pt in db.HospitalPatients.AsNoTracking() on p.PatientId equals pt.ID
							  orderby p.ID descending
							  select new { p.ID, p.PlanNo, p.PatientId, pt.Name, pt.NameEn, pt.Mrn, pt.PhotoPath, p.CurrencyId, p.DiscountPct }).Take(2000).ToListAsync(ct);
			// step 4: a restricted file's plan is named by its number only, and no typed name reaches it
			var mask = await HospitalNameMask.ForAsync(db, sp.GetRequiredService<IHospitalAccessService>(), ctx, ct);
			return rows.Select(r => new PlanRef(r.ID, r.PlanNo, mask.Name(r.PatientId, r.Name), r.NameEn == null ? null! : mask.NameEn(r.PatientId, r.NameEn), r.Mrn, mask.Detail(r.PatientId, r.PhotoPath), r.CurrencyId, r.DiscountPct)).ToList();
		}

		internal static async Task<IReadOnlyList<Waiting>> WaitingAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, IReadOnlyList<PlanRef> plans, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			try
			{
				var rows = await db.Set<HospitalDentalDiscount>().AsNoTracking()
					.Where(d => d.CompanyId == ctx.CompanyId && d.Status == HospitalDentalDiscountStatus.Pending)
					.OrderBy(d => d.RequestedAt).Take(200).ToListAsync(ct);
				var ids = rows.Select(r => r.RequestedByEmployeeId).Distinct().ToList();
				var names = await db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, ct);
				var byId = plans.ToDictionary(p => p.Id);
				return rows.Where(r => byId.ContainsKey(r.PlanId)).Select(r => new Waiting(r.ID, byId[r.PlanId], r.Pct, r.Reason, r.RequestedByEmployeeId,
					names.TryGetValue(r.RequestedByEmployeeId, out var n) ? n.FullName ?? "" : "",
					names.TryGetValue(r.RequestedByEmployeeId, out var m) ? DisplayName.Or(m.FullNameEn, m.FullName) : "", r.RequestedAt)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<Waiting>(); }
		}

		/// <summary>Does the sentence speak of a discount? Exposed for the tests.</summary>
		public static bool AsksDiscount(string? question)
			=> ArabicText.Words(question).Any(w =>
				w.Contains("خصم", StringComparison.Ordinal) || w.Contains("خصوم", StringComparison.Ordinal) || w.Contains("تخفيض", StringComparison.Ordinal)
				|| w.StartsWith("discount", StringComparison.Ordinal));

		/// <summary>The plan the sentence names by its number («TP-2026-0005»). Exposed for the tests.</summary>
		public static PlanRef? PlanNamed(string? question, IReadOnlyList<PlanRef> plans)
			=> plans.Where(p => ArabicText.SaysCode(question, p.PlanNo)).OrderByDescending(p => p.PlanNo.Length).FirstOrDefault();

		/// <summary>The reason a refusal gives: the words after «لأن» / «السبب» / "because". Exposed for the tests.</summary>
		public static string? ReasonGiven(string? question)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;
			var m = Regex.Match(question, @"(?:\bلأن|\bلان|\bلإن|\bعشان|\bعلشان|\bبسبب|\bالسبب|\bbecause|\breason\s*:?)\s*(.+)$", RegexOptions.IgnoreCase);
			if (!m.Success) return null;
			var why = Regex.Replace(m.Groups[1].Value, @"_p\d+\b", "").Trim().TrimEnd('.', '؟', '?', '!');
			return why.Length >= 3 ? why : null;
		}

		/// The discount service's refusal, in words.
		public static AskText Refusal(HospitalResult r) => r.Error switch
		{
			HospitalDentalDiscountRules.SameApprover => AskText.Of("لا يعتمد الخصم من طلبه — يلزم مدير آخر", "a discount is approved by someone other than who asked for it"),
			"This discount is already decided" => AskText.Of("بُتّ في هذا الخصم من قبل", "this discount is already decided"),
			"Say why the discount is refused" => AskText.Of("اذكر سبب الرفض، مثل: «ارفض خصم الخطة … لأن …»", "say why it is refused, e.g. “reject the discount on plan … because …”"),
			"A text is too long" => AskText.Of("النص أطول من 300 حرف", "the text is longer than 300 characters"),
			"forbidden" => AskText.Of("البت في الخصومات للإدارة", "deciding discounts is for management"),
			"not_found" => AskText.Of("لم يُعثر على طلب الخصم", "the discount request was not found"),
			_ => AskText.Of(r.Error ?? "", r.Error ?? ""),
		};

		internal static string Pct(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "%";

		/// The plans-screen answer about discounts, or null when the sentence is not about one.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, bool ar, CancellationToken ct)
		{
			if (!AsksDiscount(question)) return null;
			var plans = await PlansAsync(sp, ctx, ct);
			var waiting = await WaitingAsync(sp, ctx, plans, ct);
			var pricing = sp.GetRequiredService<HospitalPricingService>();

			// ONE PLAN, NAMED.
			if (PlanNamed(question, plans) is PlanRef p)
			{
				var v = await Svc(sp).ViewAsync(ctx, p.Id, ct);
				var cur = await pricing.CurrencyOfAsync(ctx, p.CurrencyId, ct);
				var pending = v.Rows.FirstOrDefault(r => r.Discount.Status == HospitalDentalDiscountStatus.Pending);
				string Status(string s) => s switch
				{
					HospitalDentalDiscountStatus.Pending => ar ? "ينتظر الموافقة" : "waiting for approval",
					HospitalDentalDiscountStatus.Applied => ar ? "مطبّق" : "applied",
					HospitalDentalDiscountStatus.Rejected => ar ? "مرفوض" : "refused",
					HospitalDentalDiscountStatus.Withdrawn => ar ? "سُحب" : "withdrawn",
					_ => s,
				};
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"الخطة ⁦{p.PlanNo}⁩ لـ{p.Patient}: " + (v.InForce is decimal f ? $"خصم {Pct(f)} مطبّق، وفّر حتى الآن {BillingPage.Money(v.Saved, cur)}." : "لا خصم مطبّق عليها.")
							+ (pending != null ? $" وطلب خصم {Pct(pending.Discount.Pct)} ينتظر الموافقة." : ""),
						$"Plan {p.PlanNo} for {p.PatientName(false)}: " + (v.InForce is decimal g ? $"a {Pct(g)} discount is applied, saving {BillingPage.Money(v.Saved, cur)} so far." : "no discount is applied.")
							+ (pending != null ? $" A {Pct(pending.Discount.Pct)} request is waiting for approval." : "")),
					Facts = v.Rows.Take(10).Select(r => ar
						? $"• {Pct(r.Discount.Pct)} — {Status(r.Discount.Status)} — {r.Discount.Reason} — طلبه {r.RequestedBy}" + (r.DecidedBy is string d && r.Discount.DecidedByEmployeeId != r.Discount.RequestedByEmployeeId ? $"، وبتّ فيه {d}" : "")
						: $"• {Pct(r.Discount.Pct)} — {Status(r.Discount.Status)} — {r.Discount.Reason} — asked by {r.RequestedByEn}" + (r.DecidedByEn is string e && r.Discount.DecidedByEmployeeId != r.Discount.RequestedByEmployeeId ? $", decided by {e}" : "")).ToList(),
					Notes = v.Limit is decimal vl
						? AskText.Of($"حتى {Pct(vl)} يُطبّق الخصم فورًا؛ وما فوقه ينتظر موافقة مدير غير من طلبه.", $"Up to {Pct(vl)} a discount applies at once; above it, it waits for a manager other than who asked.")
						: AskText.Of("لا حدّ معرّف للخصم في إعدادات الفوترة، فكل خصم ينتظر موافقة مدير.", "No discount limit is set in billing settings, so every discount waits for a manager."),
				};
			}

			// EVERY DISCOUNT WAITING.
			var limit = (await sp.GetRequiredService<HospitalBillingService>().SettingsAsync(ctx, ct)).DentalDiscountLimitPct;
			int applied = plans.Count(x => x.DiscountPct != null);
			if (waiting.Count == 0)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						"لا طلب خصم ينتظر الموافقة." + (applied > 0 ? $" خطط عليها خصم مطبّق: {applied}." : ""),
						"No discount is waiting for approval." + (applied > 0 ? $" {PageSay.En(applied, "plan has", "plans have")} a discount applied." : "")),
					Facts = plans.Where(x => x.DiscountPct != null).Take(10).Select(x => $"• ⁦{x.PlanNo}⁩ — {x.PatientName(ar)} — {Pct(x.DiscountPct!.Value)}").ToList(),
				};
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"طلبات خصم تنتظر الموافقة: {PageSay.Ar(waiting.Count, Requests)}.",
					$"{PageSay.En(waiting.Count, "discount is", "discounts are")} waiting for approval."),
				Facts = waiting.Take(25).Select(w => ar
					? $"• ⁦{w.Plan.PlanNo}⁩ — {w.Plan.Patient} — {Pct(w.Pct)} — {w.Reason} — طلبه {w.Requester}"
					: $"• {w.Plan.PlanNo} — {w.Plan.PatientName(false)} — {Pct(w.Pct)} — {w.Reason} — asked by {w.RequesterEn}").ToList(),
				Notes = AskText.Of(
					(limit is decimal l ? $"هذه فوق حدّ {Pct(l)}. " : "") + "يعتمدها مدير غير من طلبها: قل «وافق على خصم الخطة …» أو «ارفض خصم الخطة … لأن …».",
					(limit is decimal m ? $"These are above the {Pct(m)} limit. " : "") + "A manager other than who asked decides: say “approve the discount on plan …” or “reject the discount on plan … because …”."),
			};
		}
	}

	/// Approve or refuse a waiting discount — the same plan, two verbs.
	public abstract class DentalDiscountDecideBase : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		/// The patient, for a sentence that names them instead of the plan number. Narrow's rule.
		public virtual IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		protected DentalDiscountDecideBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		protected abstract bool Approve { get; }

		public string Page => DentalPlansPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// DecideAsync is `manage`.
		public string Action => HospitalActions.Manage;
		public abstract string Key { get; }
		public abstract PageUndo Undo { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح «خطط العلاج» ثم الخطة.", "Open “Treatment plans”, then the plan."),
			AskText.Of("في بطاقة الخصم: الطلب المنتظر عليه زرّا «اعتماد» و«رفض» (الرفض يحتاج سببًا).", "On the discount card the waiting request carries “Approve” and “Refuse” (refusing needs a reason)."),
			AskText.Of("يعتمده مدير غير من طلبه.", "A manager other than the one who asked decides it."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FReq = AskText.Of("طلب الخصم", "Discount request");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"_p(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			bool ar = IsAr;
			var plans = await DentalDiscounts.PlansAsync(_sp, ctx, ct);
			var waiting = await DentalDiscounts.WaitingAsync(_sp, ctx, plans, ct);

			DentalDiscounts.Waiting? w = null;
			if (Pressed(q) is int id) w = waiting.FirstOrDefault(x => x.Id == id);
			else if (DentalDiscounts.PlanNamed(q, plans) is { } p)
			{
				w = waiting.FirstOrDefault(x => x.Plan.Id == p.Id);
				if (w == null)
					return Blocked(FReq, AskText.Of($"لا طلب خصم ينتظر الموافقة على الخطة ⁦{p.PlanNo}⁩.", $"No discount is waiting for approval on plan {p.PlanNo}."));
			}
			if (w == null && Pressed(q) == null)
				w = PageSubject.Narrow(new List<DentalDiscounts.Waiting>(), (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
					f => f, f => waiting.Where(x => PageSubject.NameIs(f, x.Plan.Patient, x.Plan.PatientEn)).ToList()).SingleOrDefault();
			if (w == null)
			{
				if (waiting.Count == 0)
					return Blocked(FReq, AskText.Of("لا طلب خصم ينتظر الموافقة.", "No discount is waiting for approval."));
				return Blocked(FReq, AskText.Of("أي طلب تقصد؟ هذه طلبات تنتظر الموافقة:", "Which request? These are waiting for approval:"),
					waiting.Take(12).Select(x => new PageChoice(
						Label: x.Plan.PlanNo + " · " + x.Plan.PatientName(ar) + " · " + DentalDiscounts.Pct(x.Pct),
						Detail: x.Reason + " · " + (ar ? x.Requester : x.RequesterEn),
						Photo: x.Plan.Photo ?? string.Empty,
						Question: q.Trim() + " _p" + x.Id.ToString(CultureInfo.InvariantCulture),
						Initials: HospitalUi.Initials(x.Plan.Patient))).ToList());
			}

			var keep = new List<PagePlanField>
			{
				new("plan", AskText.Of("الخطة", "Plan"), w.Plan.PlanNo, Detail: w.Plan.PatientName(ar) + " · " + w.Plan.Mrn),
				new("pct", AskText.Of("الخصم", "Discount"), DentalDiscounts.Pct(w.Pct)),
				new("reason", AskText.Of("سبب الطلب", "Reason asked"), w.Reason),
				new("by", AskText.Of("طلبه", "Asked by"), ar ? w.Requester : w.RequesterEn),
			};

			// THE SERVICE'S OWN RULES, before the confirm — DecideAsync asks them again on run.
			if (ctx.EmployeeId is not int me)
				return Blocked(FReq, AskText.Of("لا موظف مرتبط بحسابك، والبت في الخصم يُسجَّل باسم موظف.", "Your account has no employee, and a decision is recorded under an employee."), null, keep.ToArray());
			if (w.RequestedBy == me)
				return Blocked(FReq, AskText.Of(DentalDiscounts.Refusal(HospitalResult.Fail(HospitalDentalDiscountRules.SameApprover)).Ar + ".", DentalDiscounts.Refusal(HospitalResult.Fail(HospitalDentalDiscountRules.SameApprover)).En + "."), null, keep.ToArray());
			var why = Approve ? null : DentalDiscounts.ReasonGiven(q) ?? PageSubject.Words((reading ?? PageReading.Nothing).Said(PageSubject.ReasonKey), 3);
			if (!Approve && why == null)
				return Blocked(AskText.Of("سبب الرفض", "Reason for refusing"), AskText.Of(DentalDiscounts.Refusal(HospitalResult.Fail("Say why the discount is refused")).Ar + ".", DentalDiscounts.Refusal(HospitalResult.Fail("Say why the discount is refused")).En + "."), null, keep.ToArray());
			if (why?.Length > 300)
				return Blocked(AskText.Of("سبب الرفض", "Reason for refusing"), DentalDiscounts.Refusal(HospitalResult.Fail("A text is too long")), null, keep.ToArray());

			if (Approve)
			{
				// What it changes: every planned line not yet billed is priced from its fee before any discount.
				var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
				var fees = await db.Set<HospitalDentalPlanLine>().AsNoTracking()
					.Where(l => l.CompanyId == ctx.CompanyId && l.PlanId == w.Plan.Id && l.Status == HospitalDentalLineStatus.Planned && l.BillLineId == null)
					.Select(l => new { l.Fee, l.ListFee }).ToListAsync(ct);
				var cur = await _sp.GetRequiredService<HospitalPricingService>().CurrencyOfAsync(ctx, w.Plan.CurrencyId, ct);
				decimal before = fees.Sum(f => f.Fee), after = fees.Sum(f => HospitalDentalDiscountRules.Discounted(f.ListFee ?? f.Fee, w.Pct, cur.Decimals));
				keep.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
					? $"يُطبّق الخصم على {fees.Count} من الأعمال غير المفوترة: من {BillingPage.Money(before, cur)} إلى {BillingPage.Money(after, cur)}. العمل المفوتر لا يتغير، وأي خصم سابق يُستبدل ولا يُجمع."
					: $"The discount prices {fees.Count} unbilled lines: from {BillingPage.Money(before, cur)} to {BillingPage.Money(after, cur)}. Billed work keeps its price; an earlier discount is replaced, never stacked."));
			}
			else
				keep.Add(new PagePlanField("why", AskText.Of("سبب الرفض", "Reason for refusing"), why));

			return new PagePlan
			{
				Page = Page,
				Summary = Approve
					? AskText.Of($"سيُعتمد خصم {DentalDiscounts.Pct(w.Pct)} على الخطة ⁦{w.Plan.PlanNo}⁩. يُرفع لاحقًا بـ«إزالة الخصم» من الخطة.",
						$"A {DentalDiscounts.Pct(w.Pct)} discount on plan {w.Plan.PlanNo} will be approved. It can be taken off later with “Remove discount” on the plan.")
					: AskText.Of($"سيُرفض خصم {DentalDiscounts.Pct(w.Pct)} على الخطة ⁦{w.Plan.PlanNo}⁩. يمكن تقديم طلب جديد بعده.",
						$"The {DentalDiscounts.Pct(w.Pct)} discount on plan {w.Plan.PlanNo} will be refused. A new request can be made after it."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["discount"] = w.Id.ToString(CultureInfo.InvariantCulture),
					["plan"] = w.Plan.Id.ToString(CultureInfo.InvariantCulture),
					["planNo"] = w.Plan.PlanNo,
					["why"] = why,
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("discount"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (ctx.EmployeeId is not int me) return new PageDone(false, AskText.Of("لا موظف مرتبط بحسابك.", "Your account has no employee."), "no_employee");
			var no = plan.Parameters.GetValueOrDefault("planNo") ?? "";

			// The service asks everything again: manage, still pending, not the requester, a reason for a refusal.
			var r = await DentalDiscounts.Svc(_sp).DecideAsync(ctx, id, new HospitalDentalDiscountDecideInput { Approve = Approve, Note = plan.Parameters.GetValueOrDefault("why") }, me, DateTime.UtcNow, ct);
			if (!r.Ok)
			{
				var why = DentalDiscounts.Refusal(r);
				return new PageDone(false, AskText.Of($"لم يُبتّ في خصم الخطة {no}: {why.Ar}", $"The discount on plan {no} was not decided: {why.En}"), r.Error);
			}
			return new PageDone(true, Approve
					? AskText.Of($"اعتُمد الخصم على الخطة {no}، وأُعيد تسعير الأعمال غير المفوترة.", $"The discount on plan {no} is approved, and the unbilled work is repriced.")
					: AskText.Of($"رُفض الخصم على الخطة {no}.", $"The discount on plan {no} is refused."),
				null, r.Id, "/Hospital/Dental/Plan/" + plan.Parameters.GetValueOrDefault("plan"));
		}
	}

	// «وافق على خصم الخطة TP-2026-0005»
	public sealed class DentalDiscountApproveAction : DentalDiscountDecideBase
	{
		public DentalDiscountApproveAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		protected override bool Approve => true;
		public override string Key => "dental.discount.approve";
		/// Taken off later with "Remove discount": the unbilled lines go back to their fee before it.
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("اعتماد خصم خطة علاج", "Approve a plan discount");
		public override AskText Example => AskText.Of("وافق على خصم الخطة TP-2026-0005", "Approve the discount on plan TP-2026-0005");
		/// <summary>EVERY PHRASE SAYS «خصم» WITH A VERB OF APPROVING.</summary>
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"وافق علي الخصم", "وافق علي خصم", "اعتمد الخصم", "اعتمد خصم", "موافقه علي الخصم", "موافقه علي خصم", "اقبل الخصم", "اقبل خصم",
			"approve the discount", "approve discount", "accept the discount",
		};
	}

	// «ارفض خصم الخطة TP-2026-0005 لأن …»
	public sealed class DentalDiscountRejectAction : DentalDiscountDecideBase
	{
		public DentalDiscountRejectAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		protected override bool Approve => false;
		public override string Key => "dental.discount.reject";
		/// The reason too: the service refuses a refusal without one, and «لأن» is not the only way to give it.
		public override IReadOnlyList<PageField> Reads => PageSubject.PatientAndReason;
		/// A refusal stands; the desk may ask a new discount after it.
		public override PageUndo Undo => PageUndo.Final;
		public override AskText Title => AskText.Of("رفض خصم خطة علاج", "Refuse a plan discount");
		public override AskText Example => AskText.Of("ارفض خصم الخطة TP-2026-0005 لأن النسبة كبيرة", "Reject the discount on plan TP-2026-0005 because it is too high");
		/// <summary>EVERY PHRASE SAYS «خصم» WITH A VERB OF REFUSING.</summary>
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"ارفض الخصم", "ارفض خصم", "رفض الخصم", "رفض خصم", "ارفض طلب الخصم",
			"reject the discount", "reject discount", "decline the discount", "refuse the discount",
		};
	}
}
