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
	// THE DENTAL LAB SCREEN, read aloud — and billing a lab case, said instead of pressed.
	//
	//   · «كم ندين للمعامل؟» / «أي الحالات لم تُفوتر؟»  → received work with no supplier bill yet, the total,
	//     and for each case WHY it is not billed (the lab has no supplier, the account is not mapped).
	//   · «ما رقم فاتورة LC-0008؟»                       → one case: its stage, its lab, its cost, its bill.
	//   · «فوتر حالة المعمل LC-0006»                     → the act: the lab's supplier bill for that case.
	//
	// From dental phase 0a (commit aab7b65a): a received case becomes the lab's supplier bill — but only when
	// the lab is linked to a supplier and the expense account is mapped. Otherwise the case waits as "received,
	// not billed", which is money the clinic owes that the ledger does not show. That number is the point of
	// this page: it is invisible everywhere else.
	//
	// NOTHING HERE DECIDES WHETHER A CASE MAY BE BILLED. HospitalDentalLabBillingRules.BillRefusal does, and
	// HospitalDentalPracticeService.BillCaseAsync asks it again on confirm, with the authority (bill or
	// manage), and writes the bill through PayableService — so the ledger is written by JournalEntryService,
	// as everywhere else. This layer reads the same rule into the plan so a refusal is said BEFORE the
	// confirm, in words, rather than after it as an error code.
	// =================================================================================================
	public sealed class DentalLabPage : IPageAi
	{
		public const string PageKey = "hospital.dental.lab";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalLabPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.DentalLab is `read`).
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("حالات معمل الأسنان", "Dental lab cases");

		private static readonly Screen Me = Screen.At("Hospital", "DentalLab");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// Shares the billing words with the patient-bills screen so this screen keeps first refusal on itself;
		/// AnswerAsync then answers only a sentence that names a lab or a lab case. See AskVocabulary.DentalLab.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DentalLab };

		/// Built the way HospitalController builds it — insurance, then dental, then practice — because neither of
		/// the first two is registered in DI; asking the container for the chain failed on the first live probe.
		internal static HospitalDentalPracticeService Svc(IServiceProvider sp)
		{
			var insurance = ActivatorUtilities.CreateInstance<HospitalInsuranceService>(sp);
			var dental = ActivatorUtilities.CreateInstance<HospitalDentalService>(sp, insurance);
			return ActivatorUtilities.CreateInstance<HospitalDentalPracticeService>(sp, dental);
		}

		internal static readonly PageSay.ArNoun LabCases = PageSay.Cases;

		internal static AskText Stage(string stage) => stage switch
		{
			HospitalLabCaseStage.Prescribed => AskText.Of("وُصفت ولم تُرسل بعد", "prescribed, not sent yet"),
			HospitalLabCaseStage.Sent => AskText.Of("أُرسلت إلى المعمل", "sent to the lab"),
			HospitalLabCaseStage.Fabricating => AskText.Of("قيد التصنيع", "being made"),
			HospitalLabCaseStage.Shipped => AskText.Of("شُحنت من المعمل", "shipped by the lab"),
			HospitalLabCaseStage.Received => AskText.Of("استُلمت من المعمل", "received from the lab"),
			HospitalLabCaseStage.Fitted => AskText.Of("رُكّبت للمريض", "fitted"),
			HospitalLabCaseStage.Remake => AskText.Of("أُعيدت للتصنيع", "sent back for a remake"),
			_ => AskText.Of(stage, stage),
		};

		internal static AskText Work(string type) => type switch
		{
			"Crown" => AskText.Of("تاج", "crown"),
			"Bridge" => AskText.Of("جسر", "bridge"),
			"Veneer" => AskText.Of("قشرة", "veneer"),
			"Inlay" => AskText.Of("حشوة مصبوبة", "inlay"),
			"ImplantCrown" => AskText.Of("تاج على زرعة", "implant crown"),
			"Denture" => AskText.Of("طقم أسنان", "denture"),
			"Retainer" => AskText.Of("مثبّت", "retainer"),
			"Aligner" => AskText.Of("مصفف شفاف", "aligner"),
			"NightGuard" => AskText.Of("واقي ليلي", "night guard"),
			_ => AskText.Of(type, type),
		};

		/// The billing rule's refusal, said in words a receptionist can act on.
		public static AskText Refusal(string why) => why switch
		{
			HospitalDentalLabBillingRules.AlreadyBilled => AskText.Of("فُوترت هذه الحالة من قبل", "this case is already billed"),
			HospitalDentalLabBillingRules.NotReceived => AskText.Of("تُفوتر الحالة بعد استلام عمل المعمل", "a case is billed once the lab's work is received"),
			HospitalDentalLabBillingRules.NoCost => AskText.Of("لا تكلفة مسجلة على هذه الحالة", "this case has no cost to bill"),
			HospitalDentalLabBillingRules.NoSupplier => AskText.Of("المعمل غير مربوط بمورّد — اربطه من «المعامل» في هذه الشاشة", "the lab is not linked to a supplier — link it under “Labs” on this screen"),
			HospitalDentalLabBillingRules.NoAccount => AskText.Of("حساب مصروف معمل الأسنان غير معرّف في إعدادات الفوترة", "the dental lab expense account is not mapped in billing settings"),
			_ => AskText.Of(why, why),
		};

		internal static string LabName(HospitalLabCaseRow r, bool ar) => ar ? r.Lab : (string.IsNullOrWhiteSpace(r.LabEn) ? r.Lab : r.LabEn);
		internal static string PatientName(HospitalLabCaseRow r, bool ar) => ar ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn);

		/// Everything a billing answer needs: the cases, each lab's supplier, the mapped account, the currency.
		internal sealed record Ledger(IReadOnlyList<HospitalLabCaseRow> Cases, IReadOnlyDictionary<int, int?> VendorOfLab, int? AccountId, HospitalPriceCurrency? Currency)
		{
			/// Why this case cannot be billed now — the rule's own answer — or null when it can.
			public string? Why(HospitalLabCaseRow r) => HospitalDentalLabBillingRules.BillRefusal(
				r.Case.ReceivedAt, r.Case.Cost, r.Case.PurchaseInvoiceId, VendorOfLab.GetValueOrDefault(r.Case.LabId), AccountId);

			public IReadOnlyList<HospitalLabCaseRow> Unbilled => Cases
				.Where(r => HospitalDentalLabBillingRules.Unbilled(r.Case.ReceivedAt, r.Case.Cost, r.Case.PurchaseInvoiceId))
				.OrderBy(r => r.Case.ReceivedAt).ToList();

			public string Money(decimal v) => BillingPage.Money(v, Currency);
		}

		internal static async Task<Ledger> LedgerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, CancellationToken ct)
		{
			var svc = Svc(sp);
			var cases = await svc.CasesAsync(ctx, DateTime.Now, ct);
			var labs = await svc.LabsAsync(ctx, ct);
			var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var account = await db.HospitalBillingSettings.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId)
				.Select(s => s.DentalLabExpenseAccountId).FirstOrDefaultAsync(ct);
			var currency = await ActivatorUtilities.CreateInstance<HospitalPricingService>(sp).FacilityCurrencyAsync(ctx, ct);
			return new Ledger(cases, labs.ToDictionary(l => l.ID, l => l.VendorId), account, currency);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var stats = await Svc(_sp).LabStatsAsync(ctx, DateTime.Now.Date, ct);
			var l = await LedgerAsync(_sp, ctx, ct);
			var atRisk = l.Cases.Where(r => r.AtRisk).OrderBy(r => r.FitAt).ToList();
			var remakes = l.Cases.Where(r => r.Case.Stage == HospitalLabCaseStage.Remake).ToList();
			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			static string Pct(decimal? v) => v == null ? "—" : v.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";

			var findings = new List<PageFinding>();
			if (stats.UnbilledCases > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"عمل استُلم من المعامل ولم تصدر له فاتورة مورّد: {PageSay.Ar(stats.UnbilledCases, LabCases)} بقيمة {l.Money(stats.Unbilled)} — دين على العيادة لا يظهر في الدفاتر.",
					$"Work received from the labs with no supplier bill: {PageSay.En(stats.UnbilledCases, "case", "cases")} worth {l.Money(stats.Unbilled)} — owed by the clinic and not in the books.")));
			foreach (var r in atRisk.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"موعد تركيب {r.PatientName} في خطر: الحالة ⁦{r.Case.CaseNo}⁩ {Stage(r.Case.Stage).Ar}.",
					$"{PatientName(r, false)}'s fit is at risk: case {r.Case.CaseNo} is {Stage(r.Case.Stage).En}.")));
			if (remakes.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"أُعيدت للتصنيع: {PageSay.Ar(remakes.Count, LabCases)}؛ أولها ⁦{remakes[0].Case.CaseNo}⁩ لدى {remakes[0].Lab}.",
					$"Sent back for a remake: {PageSay.En(remakes.Count, "case", "cases")}; the first is {remakes[0].Case.CaseNo} at {LabName(remakes[0], false)}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of("المعمل منضبط: لا عمل مستلم بلا فاتورة، ولا تركيب في خطر.",
					"The lab is clear: no received work unbilled and no fit at risk."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"حالات مفتوحة لدى المعامل: {PageSay.Ar(stats.Open, LabCases)}"
						+ (stats.UnbilledCases > 0 ? $"، ومستحق للمعامل لم يُفوتر: {l.Money(stats.Unbilled)}." : "، ولا عمل مستلم بلا فاتورة."),
					$"{PageSay.En(stats.Open, "case is", "cases are")} open at the labs"
						+ (stats.UnbilledCases > 0 ? $", and {l.Money(stats.Unbilled)} owed to the labs is not billed." : ", and no received work is unbilled.")),
				Figures = new List<PageFigure>
				{
					new("open", AskText.Of("حالات مفتوحة", "Open cases"), N(stats.Open)),
					new("unbilled", AskText.Of("مستلم بلا فاتورة", "Received, not billed"), l.Money(stats.Unbilled), stats.UnbilledCases > 0),
					new("unbilledCases", AskText.Of("عدد الحالات بلا فاتورة", "Cases not billed"), N(stats.UnbilledCases), stats.UnbilledCases > 0),
					new("atRisk", AskText.Of("تركيب في خطر", "Fits at risk"), N(atRisk.Count), atRisk.Count > 0),
					new("costMonth", AskText.Of("تكلفة المعامل هذا الشهر", "Lab cost this month"), l.Money(stats.CostThisMonth)),
					new("onTime", AskText.Of("التسليم في الموعد", "Delivered on time"), Pct(stats.OnTimeRate)),
					new("remakeRate", AskText.Of("نسبة الإعادة", "Remake rate"), Pct(stats.RemakeRate)),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDentalLabCases", "HospitalDentalLabs", "PurchaseInvoices", "HospitalBillingSettings" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		/// <summary>Does the sentence ask about bills, what is owed, or what is not billed? Exposed for the tests.</summary>
		public static bool AsksBilling(string? question)
			=> ArabicText.Words(question).Any(w =>
				w.Contains("فوتر", StringComparison.Ordinal) || w.Contains("فاتور", StringComparison.Ordinal) || w.Contains("فواتير", StringComparison.Ordinal)
				|| w is "مستحق" or "المستحق" or "مستحقات" or "المستحقات" or "ندين" or "مديونيه" or "ديون" or "الديون" or "دين" or "الدين" or "علينا"
				|| w.StartsWith("bill", StringComparison.Ordinal) || w.StartsWith("unbill", StringComparison.Ordinal) || w.StartsWith("invoice", StringComparison.Ordinal)
				|| w is "owe" or "owed" or "owing" or "payable" or "payables");

		/// <summary>Does the sentence name a lab, or the lab's cases? Exposed for the tests.</summary>
		/// <remarks>The billing words are shared with the patient-bills screen, so a billing answer from this page
		/// needs one of these too: «كم ندين للمعامل؟» is the lab's, «كم المستحق على المرضى؟» is not.</remarks>
		public static bool SaysLab(string? question)
			=> ArabicText.Words(question).Any(w =>
				w.Contains("معمل", StringComparison.Ordinal) || w.Contains("معامل", StringComparison.Ordinal) || w.Contains("مختبر", StringComparison.Ordinal)
				|| w.Contains("تركيب", StringComparison.Ordinal)
				|| w is "حاله" or "الحاله" or "حالات" or "الحالات" or "لحاله" or "case" or "cases" or "lab" or "labs");

		/// A question about what the labs are owed: a billing word AND a lab word.
		public static bool AsksLabBilling(string? question) => AsksBilling(question) && SaysLab(question);

		/// <summary>The case the sentence names: «LC-0008», «lc 8», «الحالة 8 اتفوترت؟». Exposed for the tests.</summary>
		public static HospitalLabCaseRow? CaseNamed(string? question, IReadOnlyList<HospitalLabCaseRow> cases)
		{
			// The printed number first, the longest that fits — «LC-0001» is inside «LC-00010».
			var byCode = cases.Where(r => ArabicText.SaysCode(question, r.Case.CaseNo)).OrderByDescending(r => r.Case.CaseNo.Length).FirstOrDefault();
			if (byCode != null) return byCode;
			// A bare number only beside a word that says it is a case: «lc 8» — or «الحالة 8», "case 8" when the
			// sentence is also about the lab or its bill, because «الحالة 3» on its own is any department's patient.
			var words = ArabicText.Words(question);
			bool labContext = AsksBilling(question) || words.Any(w => w.Contains("معمل", StringComparison.Ordinal) || w.Contains("معامل", StringComparison.Ordinal) || w is "lab" or "labs");
			for (int i = 0; i + 1 < words.Length; i++)
			{
				if (!(words[i] == "lc" || (labContext && words[i] is "حاله" or "الحاله" or "لحاله" or "case"))) continue;
				var digits = Digits(words[i + 1]);
				if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0) continue;
				var hit = cases.FirstOrDefault(r => int.TryParse(Regex.Replace(r.Case.CaseNo, @"\D", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m == n);
				if (hit != null) return hit;
			}
			return null;
		}

		internal static string Digits(string w) => new(w.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰')) : c).ToArray());

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var l = await LedgerAsync(_sp, ctx, ct);

			// FACTS, NOT ROWS, in both answers. With rows the chat hands the answer to the model to phrase, and the
			// radiology answer showed what that costs: the counts came back wrong and the breakdown dropped. Here the
			// sum and each case's reason ARE the answer, so they pass through as the page wrote them.

			// ONE CASE, NAMED.
			if (CaseNamed(question, l.Cases) is HospitalLabCaseRow c)
			{
				var why = l.Why(c);
				var bill = c.BillNo != null
					? AskText.Of($"فاتورة المورّد: ⁦{c.BillNo}⁩.", $"Supplier bill: {c.BillNo}.")
					: HospitalDentalLabBillingRules.Unbilled(c.Case.ReceivedAt, c.Case.Cost, c.Case.PurchaseInvoiceId)
						? AskText.Of($"استُلمت ولم تُفوتر بعد — {Refusal(why ?? "").Ar}.", $"Received and not billed yet — {Refusal(why ?? "").En}.")
						: AskText.Of("لا فاتورة بعد: تُفوتر الحالة عند استلام عمل المعمل.", "No bill yet: a case is billed when the lab's work is received.");
				if (why == null && c.BillNo == null && HospitalDentalLabBillingRules.Unbilled(c.Case.ReceivedAt, c.Case.Cost, c.Case.PurchaseInvoiceId))
					bill = AskText.Of("استُلمت ولم تُفوتر بعد، ولا شيء يمنع فوترتها: قل «فوتر حالة المعمل " + c.Case.CaseNo + "».",
						"Received and not billed yet, and nothing stops it: say “bill lab case " + c.Case.CaseNo + "”.");
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"الحالة ⁦{c.Case.CaseNo}⁩ لـ{c.PatientName}: {Work(c.Case.CaseType).Ar} لدى {c.Lab}، {Stage(c.Case.Stage).Ar}، بتكلفة {l.Money(c.Case.Cost)}. {bill.Ar}",
						$"Case {c.Case.CaseNo} for {PatientName(c, false)}: a {Work(c.Case.CaseType).En} at {LabName(c, false)}, {Stage(c.Case.Stage).En}, costing {l.Money(c.Case.Cost)}. {bill.En}"),
				};
			}

			if (!AsksLabBilling(question)) return null;

			// WHAT IS OWED AND NOT BILLED.
			var unbilled = l.Unbilled;
			if (unbilled.Count == 0)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of("كل عمل استُلم من المعامل صدرت له فاتورة مورّد؛ لا مستحق خارج الدفاتر.",
						"Every piece of work received from the labs has its supplier bill; nothing owed is off the books."),
				};
			var facts = unbilled.Take(25).Select(r =>
			{
				var why = l.Why(r);
				return ar
					? $"• ⁦{r.Case.CaseNo}⁩ — {r.PatientName} — {Work(r.Case.CaseType).Ar} لدى {r.Lab} — {l.Money(r.Case.Cost)} — " + (why == null ? "جاهزة للفوترة" : Refusal(why).Ar)
					: $"• {r.Case.CaseNo} — {PatientName(r, false)} — {Work(r.Case.CaseType).En} at {LabName(r, false)} — {l.Money(r.Case.Cost)} — " + (why == null ? "ready to bill" : Refusal(why).En);
			}).ToList();
			int ready = unbilled.Count(r => l.Why(r) == null);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"مستحق للمعامل لم يُفوتر: {l.Money(unbilled.Sum(r => r.Case.Cost))}، عدد الحالات: {PageSay.Ar(unbilled.Count, LabCases)}؛ "
						+ (ready == unbilled.Count ? "كلها جاهزة للفوترة." : ready == 0 ? "لا شيء منها يمكن فوترته الآن — السبب أمام كل حالة." : $"جاهز للفوترة منها {PageSay.Ar(ready, LabCases)}."),
					$"{l.Money(unbilled.Sum(r => r.Case.Cost))} owed to the labs is not billed, across {PageSay.En(unbilled.Count, "case", "cases")}; "
						+ (ready == unbilled.Count ? "all of them can be billed now." : ready == 0 ? "none can be billed yet — the reason is beside each case." : $"{ready} can be billed now.")),
				Facts = facts,
				Notes = AskText.Of(
					"الفوترة تُنشئ فاتورة مورّد للمعمل (مدين: مصروف معمل الأسنان، دائن: المورّد). تتطلب ربط المعمل بمورّد وتعريف الحساب في إعدادات الفوترة، وصلاحية الفوترة أو الإدارة.",
					"Billing raises the lab's supplier bill (Dr dental lab expense, Cr the supplier). It needs the lab linked to a supplier, the account mapped in billing settings, and the bill or manage permission."),
			};
		}
	}

	// «فوتر حالة المعمل LC-0006»
	public sealed class DentalLabBillAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalLabBillAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => DentalLabPage.PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// BillCaseAsync accepts bill OR manage; `bill` is the narrower of the two, and every manager role holds it.
		public string Action => HospitalActions.Bill;
		public string Key => "dental.lab.bill";
		/// A supplier bill is reversed by accounting (a reversing entry), never deleted.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("فوترة حالة معمل", "Bill a lab case");
		public AskText Example => AskText.Of("فوتر حالة المعمل LC-0006", "Bill lab case LC-0006");

		/// <summary>EVERY PHRASE NAMES THE LAB OR ITS CASE.</summary>
		/// <remarks>«فوتر» alone is a patient's bill on the billing screen; only the verb WITH the lab is this act.</remarks>
		/// The patient, for a sentence that names them instead of the case number. Narrow's rule.
		public IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"فوتر حاله المعمل", "فوتر المعمل", "فوتره المعمل", "فاتوره المعمل", "فاتوره معمل", "فوتر حاله معمل",
			"اعمل فاتوره المعمل", "سجل فاتوره المعمل", "اصدر فاتوره المعمل", "فاتوره مورد المعمل",
			"bill the lab", "bill lab case", "bill the lab case", "lab bill", "lab invoice", "invoice the lab",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("افتح شاشة «حالات معمل الأسنان».", "Open the “Dental lab cases” screen."),
			AskText.Of("الحالة المستلمة بلا فاتورة عليها شارة «لم تُفوتر» وزر «فوتر المعمل».", "A received case with no bill carries “Not billed” and a “Bill the lab” button."),
			AskText.Of("قبلها: اربط المعمل بمورّد من «المعامل»، وعرّف حساب مصروف معمل الأسنان في إعدادات الفوترة.", "Before that: link the lab to a supplier under “Labs”, and map the dental lab expense account in billing settings."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static readonly AskText FCase = AskText.Of("الحالة", "Case");
		private static readonly AskText FBill = AskText.Of("الفوترة", "Billing");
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
			var l = await DentalLabPage.LedgerAsync(_sp, ctx, ct);

			var c = Pressed(q) is int id ? l.Cases.FirstOrDefault(r => r.Case.ID == id) : DentalLabPage.CaseNamed(q, l.Cases);
			// No case number: the patient's one unbilled case, when the sentence named the patient — Narrow's rule.
			if (c == null && Pressed(q) == null)
				c = PageSubject.Narrow(new List<HospitalLabCaseRow>(), (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
					f => f, f => l.Unbilled.Where(r => PageSubject.NameIs(f, r.PatientName, r.PatientNameEn)).ToList()).SingleOrDefault();
			if (c == null)
			{
				var unbilled = l.Unbilled;
				if (unbilled.Count == 0)
					return Blocked(FCase, AskText.Of("لا حالة مستلمة تنتظر فاتورتها؛ كل عمل استُلم فُوتر.", "No received case is waiting for its bill; everything received is billed."));
				return Blocked(FCase, AskText.Of("أي حالة تقصد؟ هذه الحالات استُلمت ولم تُفوتر:", "Which case? These were received and not billed:"),
					unbilled.Take(12).Select(r => new PageChoice(
						Label: r.Case.CaseNo + " · " + DentalLabPage.PatientName(r, ar),
						Detail: DentalLabPage.LabName(r, ar) + " · " + l.Money(r.Case.Cost) + (l.Why(r) is string w ? " · " + (ar ? DentalLabPage.Refusal(w).Ar : DentalLabPage.Refusal(w).En) : ""),
						Photo: r.PatientPhoto ?? string.Empty,
						Question: q.Trim() + " _p" + r.Case.ID.ToString(CultureInfo.InvariantCulture),
						Initials: HospitalUi.Initials(r.PatientName))).ToList());
			}

			var keep = new List<PagePlanField>
			{
				new("case", FCase, c.Case.CaseNo + " · " + (ar ? DentalLabPage.Work(c.Case.CaseType).Ar : DentalLabPage.Work(c.Case.CaseType).En),
					Detail: DentalLabPage.PatientName(c, ar) + " · " + c.Mrn),
				new("lab", AskText.Of("المعمل", "Lab"), DentalLabPage.LabName(c, ar)),
				new("amount", AskText.Of("المبلغ", "Amount"), l.Money(c.Case.Cost)),
				new("stage", AskText.Of("المرحلة", "Stage"), ar ? DentalLabPage.Stage(c.Case.Stage).Ar : DentalLabPage.Stage(c.Case.Stage).En),
			};

			// THE RULE'S OWN REFUSAL, before the confirm and in words — the service asks it again on run.
			if (l.Why(c) is string why)
				return Blocked(FBill, AskText.Of(DentalLabPage.Refusal(why).Ar + (c.BillNo != null ? $" (⁦{c.BillNo}⁩)." : "."),
					DentalLabPage.Refusal(why).En + (c.BillNo != null ? $" ({c.BillNo})." : ".")), null, keep.ToArray());

			keep.Add(new PagePlanField("entry", AskText.Of("ما سيُحفظ", "What will be saved"), ar
				? "فاتورة مورّد للمعمل بسطر واحد: مدين مصروف معمل الأسنان، دائن المورّد — وتُختم الحالة بها فلا تُفوتر مرتين."
				: "A one-line supplier bill for the lab: Dr dental lab expense, Cr the supplier — and the case is stamped with it, so it cannot be billed twice."));
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستصدر فاتورة مورّد لـ{c.Lab} بمبلغ {l.Money(c.Case.Cost)} عن الحالة ⁦{c.Case.CaseNo}⁩. تصحيحها بقيد عكسي من المحاسبة.",
					$"A supplier bill of {l.Money(c.Case.Cost)} will be raised for {DentalLabPage.LabName(c, false)} for case {c.Case.CaseNo}. Accounting corrects it with a reversing entry."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["case"] = c.Case.ID.ToString(CultureInfo.InvariantCulture),
					["caseNo"] = c.Case.CaseNo,
				},
			};
		}

		/// AI-4: the case's cost, re-read now, in the facility currency (the company's default currency). No approval
		/// workflow exists for a lab bill, so above the assistant's limit it is refused and done on the lab screen.
		public async Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("case"), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			var l = await DentalLabPage.LedgerAsync(_sp, ctx, ct);
			var c = l.Cases.FirstOrDefault(x => x.Case.ID == id);
			return c == null ? null : new MoneyAmount(c.Case.Cost, l.Currency?.Id);
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("case"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			var no = plan.Parameters.GetValueOrDefault("caseNo") ?? "";

			// The service asks everything again — authority, the rule, the account — and writes through PayableService.
			var r = await DentalLabPage.Svc(_sp).BillCaseAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			if (!r.Ok)
			{
				var why = DentalLabPage.Refusal(r.Error ?? "");
				return new PageDone(false, AskText.Of($"لم تُفوتر الحالة {no}: {why.Ar}", $"Case {no} was not billed: {why.En}"), r.Error);
			}
			return new PageDone(true, AskText.Of($"صدرت فاتورة المورّد للحالة {no}.", $"The supplier bill for case {no} is raised."), null, r.Id, "/Hospital/Dental/Lab");
		}
	}
}
