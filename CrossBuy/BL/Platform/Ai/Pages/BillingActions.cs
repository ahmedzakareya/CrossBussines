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
	// THE CASHIER'S TWO HANDS — taking money, and closing a bill to the books.
	//
	// THIS IS THE FIRST ACT ON THIS LAYER THAT TOUCHES THE LEDGER, and the rules it works under are
	// not relaxed one inch for being reached by a sentence:
	//
	//   · NOTHING IS GUESSED ABOUT MONEY. An amount that was not said is not invented — it is the
	//     whole balance, stated in the plan in figures and in its currency, or the act stops. A
	//     payment method that was not said is NEVER defaulted: "cash" is a drawer that gets counted
	//     at the end of the shift, and writing it because nobody said otherwise puts a hole in
	//     somebody's till that they will find at midnight and cannot explain.
	//
	//   · THE SERVICE'S REFUSALS ARE REPEATED WORD FOR WORD. "Open your cashier shift first", "the
	//     amount is more than the patient owes", "map the cash, bank and receivable accounts",
	//     "a foreign-currency bill is collected after it is closed" — four different problems with
	//     four different people to go to. A tidy "could not take the payment" would hide which.
	//
	//   · THE AUTHORITY IS `bill`, NOT THE PAGE'S `read`. Reading the list aloud is reading; taking
	//     money and posting a close are not, and the gate is re-derived on BOTH the plan and the run.
	//
	// WHAT IS NOT HERE: writing off, waiving, discounting, refunding and crediting. Each of those
	// is somebody deciding that the hospital will not be paid, which is a decision with an approver
	// and a reason, taken on a screen that asks for both — not a sentence.
	// =================================================================================================

	public abstract class BillingActionBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected BillingActionBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => BillingPage.PageKey;
		/// THE TILL SERVES THIS SAME PAGE rather than a key of its own: a cashier's questions and
		/// a cashier's acts are the same whether they are looking at the list of bills or at their
		/// own shift, and a second key would be a boundary drawn by the code's filing system and
		/// by nothing in the job. Cashier.cshtml names BillingPage.PageKey for that reason.
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Bill;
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

		/// <summary>WHAT THESE ACTS ASK TO HAVE READ. Restated here, not inherited: Reads is a
		/// default interface member, so a derived class cannot override one the base never named.</summary>
		public virtual IReadOnlyList<PageField> Reads => PageSubject.PatientOnly;

		/// <summary>Without a reading — exactly what these acts did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static readonly AskText FieldBill = AskText.Of("الفاتورة", "Bill");
		protected static readonly AskText FieldPatient = AskText.Of("المريض", "Patient");
		protected static readonly AskText FieldAmount = AskText.Of("المبلغ", "Amount");
		protected static readonly AskText FieldMethod = AskText.Of("طريقة الدفع", "Payment method");
		protected static readonly AskText FieldAct = AskText.Of("ما سيُحفظ", "What will be saved");
		protected static readonly AskText NoCompany = AskText.Of(
			"لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		protected static string NameEn(HospitalBillRow b) =>
			string.IsNullOrWhiteSpace(b.PatientNameEn) ? b.PatientName : b.PatientNameEn;

		/// <summary>What is left of the sentence once the act's words, and the money words, are out.</summary>
		protected string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.BillsOpen, AskVocabulary.BillsSettled);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var m in MethodWords.SelectMany(kv => kv.Value))
				drop.Add(ArabicLexicon.NameSafeStem(ArabicText.Fold(m)));

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		/// How each payment method is actually said. Deposit is absent on purpose: it is not a way
		/// to take money (the money came in when the deposit did) and the service refuses it.
		protected static readonly IReadOnlyDictionary<string, string[]> MethodWords =
			new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				[HospitalPaymentMethods.Cash] = new[] { "كاش", "نقدا", "نقدي", "نقد", "cash" },
				[HospitalPaymentMethods.Card] = new[] { "فيزا", "بطاقة", "كارت", "شبكة", "مدى", "card", "visa", "knet" },
				[HospitalPaymentMethods.Transfer] = new[] { "تحويل", "حوالة", "بنكي", "transfer", "bank" },
				[HospitalPaymentMethods.Wallet] = new[] { "محفظة", "محفظه", "wallet" },
			};

		/// <summary>The payment method the sentence names, or null when it names none.</summary>
		/// <remarks>
		/// NULL IS AN ANSWER AND IT IS NOT "CASH". The caller stops and asks. A method invented
		/// here would be a line in the shift's cash count that nobody put money behind.
		/// </remarks>
		protected internal static string? MethodIn(string question)
		{
			var said = ArabicLexicon.Said(question);
			foreach (var (method, words) in MethodWords)
				if (words.Any(w => ArabicLexicon.Weigh(said, w) > 0))
					return method;
			return null;
		}

		/// <summary>The amount the sentence names, or null for "all of it".</summary>
		/// <remarks>
		/// READ OFF THE RAW SENTENCE, NOT THE FOLDED ONE. The folder treats punctuation as a gap,
		/// so «12.5» folds to «12 5» and a decimal would be read as twelve. Arabic-Indic digits are
		/// mapped here because the folder deliberately leaves them alone elsewhere.
		///
		/// A number that is part of a printed CODE is not an amount: a bill number and a file
		/// number are made of digits too, so anything attached to letters or dashes is skipped.
		/// </remarks>
		// protected INTERNAL: the accounting receipt and payment acts read money the same way.
		protected internal static decimal? AmountIn(string question)
		{
			var text = question ?? "";
			var token = new System.Text.StringBuilder();
			var candidates = new List<string>();
			bool poisoned = false;   // this run touched a letter or a dash: it is a code, not money

			void Flush()
			{
				if (token.Length > 0 && !poisoned) candidates.Add(token.ToString());
				token.Clear();
				poisoned = false;
			}

			foreach (var ch in text)
			{
				char c = ch >= '٠' && ch <= '٩' ? (char)('0' + (ch - '٠'))
					   : ch >= '۰' && ch <= '۹' ? (char)('0' + (ch - '۰'))
					   : ch;
				if (char.IsDigit(c)) { token.Append(c); continue; }
				if (c is '.' or ',' or '٫')
				{
					// a separator INSIDE a run of digits is a decimal point; anywhere else it ends it
					if (token.Length > 0 && !token.ToString().Contains('.')) { token.Append('.'); continue; }
					Flush();
					continue;
				}
				if (char.IsLetter(c) || c == '-' || c == '_' || c == '/')
				{
					if (token.Length > 0) poisoned = true;
					else { token.Clear(); poisoned = true; }
					continue;
				}
				Flush();
			}
			Flush();

			foreach (var cand in candidates)
			{
				var t = cand.TrimEnd('.');
				if (t.Length == 0) continue;
				if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0)
					return v;
			}
			return null;
		}

		/// <summary>The bill this act is about — or a problem, or the rows it could be.</summary>
		protected async Task<(HospitalBillRow? Row, AskText? Problem, IReadOnlyList<PageChoice> Choices)> FindAsync(
			BusinessContext ctx, string question, PageReading reading, Func<HospitalBillRow, bool> eligible,
			AskText emptyHint, CancellationToken ct)
		{
			var none = Array.Empty<PageChoice>();
			var all = await BillingPage.Svc(Sp).BillsAsync(ctx, null, null, DateTime.UtcNow, ct);
			var open = all.Where(eligible).ToList();

			// THE PRINTED NUMBERS FIRST, AND MATCHED AGAINST THE WHOLE SENTENCE. Not against what
			// is left after the subtraction: «BILL-000007» folds to the two words «bill 000007»,
			// and «bill» is on the money vocabulary, so the subtraction takes half the number away
			// before it can be compared. The sentence still has all of it.
			var byCode = all.FirstOrDefault(r => ArabicText.SaysCode(question, r.BillNo)
				|| ArabicText.SaysCode(question, r.Mrn));
			if (byCode != null)
			{
				if (!eligible(byCode))
					return (null, Why(byCode), none);
				return (byCode, null, none);
			}

			// WHAT IS LEFT, WITHOUT THE MONEY. «حصّل 20 كاش من سالم» left «20 سالم» as the name to
			// look for and found nobody — the amount had already been read off the sentence by
			// AmountIn and had no business being in the patient's name as well. A bare run of
			// digits is never part of anybody's name; a file number has its letters attached and
			// was matched above, before this ran.
			var typed = string.Join(" ", ArabicText.Words(Subject(question))
				.Where(w => !w.All(char.IsDigit)));

			if (typed.Length < 2)
				return open.Count == 0
					? (null, emptyHint, none)
					: (null, AskText.Of("أي فاتورة تقصد؟", "Which bill?"), Offer(open, question));

			var byName = open.Where(r => NameMatches(typed, r)).ToList();
			// Consulted only where subtraction found none or several — PageSubject.Narrow.
			byName = PageSubject.Narrow(byName, (reading ?? PageReading.Nothing).Said(PageSubject.PatientKey),
				s => string.Join(" ", ArabicText.Words(Subject(s)).Where(w => !w.All(char.IsDigit))),
				s => open.Where(r => NameMatches(s, r)).ToList());
			if (byName.Count == 1) return (byName[0], null, none);
			if (byName.Count > 1)
				return (null, AskText.Of(
					$"أكثر من فاتورة تطابق «{typed}». اختر الفاتورة:",
					$"More than one bill matches “{typed}”. Choose which:"), Offer(byName, question));

			var elsewhere = all.Where(r => NameMatches(typed, r)).ToList();
			if (elsewhere.Count > 0) return (null, Why(elsewhere[0]), none);

			return (null, AskText.Of($"لم أجد فاتورة تطابق «{typed}».", $"No bill matches “{typed}”."), none);
		}

		/// Why this bill is not one this act can touch — stated as the fact it is, so the person
		/// knows whether to go to the till, to the ward, or nowhere.
		private static AskText Why(HospitalBillRow b) =>
			b.Status != HospitalBillStatus.Open
				? AskText.Of($"الفاتورة {b.BillNo} ({b.PatientName}) مقفلة.",
					$"Bill {b.BillNo} ({NameEn(b)}) is closed.")
				: BillingPage.Due(b) > 0
					? AskText.Of($"الفاتورة {b.BillNo} ({b.PatientName}) ما زال عليها {BillingPage.Money(BillingPage.Due(b), b.Currency)}.",
						$"Bill {b.BillNo} ({NameEn(b)}) still owes {BillingPage.Money(BillingPage.Due(b), b.Currency)}.")
					: AskText.Of($"الفاتورة {b.BillNo} ({b.PatientName}) مسدَّدة بالكامل.",
						$"Bill {b.BillNo} ({NameEn(b)}) is paid in full.");

		private static bool NameMatches(string typed, HospitalBillRow r)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(r.PatientName) + " " + ArabicText.Fold(r.PatientNameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		/// The rows as things to press, each re-asking the SAME SENTENCE with the bill number — so
		/// an amount and a method already typed survive the press.
		private IReadOnlyList<PageChoice> Offer(IEnumerable<HospitalBillRow> rows, string asked) =>
			rows.OrderByDescending(BillingPage.Due)
				.ThenBy(r => r.OpenedAt)
				.Take(12)
				.Select(r => new PageChoice(
					Label: r.PatientName,
					Detail: r.BillNo + " · " + (IsAr
						? $"المستحق {BillingPage.Money(BillingPage.Due(r), r.Currency)}"
						: $"due {BillingPage.Money(BillingPage.Due(r), r.Currency)}"),
					Photo: r.PatientPhoto ?? string.Empty,
					Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim()) + " " + r.BillNo,
					Initials: HospitalUi.Initials(r.PatientName)))
				.ToList();

		protected PagePlanField PatientField(HospitalBillRow b) => new(
			"patient", FieldPatient, IsAr ? b.PatientName : NameEn(b),
			Photo: b.PatientPhoto ?? string.Empty,
			Detail: b.Mrn,
			Initials: HospitalUi.Initials(b.PatientName));

		protected PagePlanField BillField(HospitalBillRow b) => new(
			"bill", FieldBill,
			b.BillNo + " · " + (IsAr
				? $"الإجمالي {BillingPage.Money(b.Total, b.Currency)}"
				: $"total {BillingPage.Money(b.Total, b.Currency)}"),
			Detail: b.Inpatient ? (IsAr ? "تنويم" : "inpatient") : (IsAr ? "عيادات" : "outpatient"));

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		protected static int? IdOf(PagePlan plan) =>
			int.TryParse(plan.Parameters.GetValueOrDefault("billId"), out var id) ? id : null;

		protected static string Url(int id) => "/Hospital/Bill/" + id.ToString(CultureInfo.InvariantCulture);
	}

	// -------------------------------------------------------------------------------------------------
	// 1. "حصّل ٢٠ كاش من سالم" — money across the counter.
	// -------------------------------------------------------------------------------------------------
	public sealed class BillingCollectAction : BillingActionBase, IPageMoneyAct
	{
		public BillingCollectAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "billing.collect";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المالية والتأمين ← «الفوترة والخزينة».",
				"From the menu: Hospital → Finance & insurance → “Billing & cashier”."),
			AskText.Of("افتح فاتورة المريض بالرقم أو بالاسم.",
				"Open the patient's bill by number or by name."),
			AskText.Of("اكتب المبلغ وطريقة الدفع. لا يزيد المبلغ عن الباقي على الفاتورة.",
				"Enter the amount and the payment method. The amount cannot exceed what is still outstanding."),
			AskText.Of("احفظ. تُرحَّل الدفعة على حساب المريض فورًا — وإن حُصِّلت خطأً صُحِّحت بقيد عكسي لا بالحذف.",
				"Save. The payment posts to the patient's account immediately — and if it was taken in error it is corrected by a reversing entry, never by deletion."),
		};

		/// <summary>Money received. The correction is a reversing entry against the receipt - never a deletion.</summary>
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("تحصيل دفعة", "Take a payment");
		public override AskText Example => AskText.Of("حصّل 20 كاش من سالم", "Collect 20 cash from Salem");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			// «تحصيل» and "paid" ARE NOT HERE. Both are how somebody ASKS about money — «التحصيل
			// كام؟», "paid bills" — and an act that claims them answers the question by planning a
			// payment. The verbs stay; the nouns belong to the question. See
			// PageAiCatalogueTests.No_act_claims_a_word_that_belongs_to_a_question.
			"حصل", "استلم فلوس", "استلمت", "دفع", "سدد", "سداد", "ادفع", "قبض", "قبضت",
			"دفعة", "ايصال", "اصرف ايصال",
			"collect", "take payment", "receive payment", "pay", "receipt", "settle",
		};

		private static bool Eligible(HospitalBillRow b) =>
			b.Status == HospitalBillStatus.Open && BillingPage.Due(b) > 0;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد فاتورة عليها مستحق.", "No bill has anything outstanding."), ct);
			if (problem != null) return Blocked(FieldBill, problem, choices);

			var due = BillingPage.Due(row!);
			var amount = AmountIn(question) ?? due;

			// MORE THAN IS OWED IS A TYPO, AND IT IS CAUGHT BEFORE THE CONFIRMATION RATHER THAN
			// AFTER IT. The service refuses it too — this says so under the field, where the
			// number that is wrong is sitting.
			if (amount > due)
				return Blocked(FieldAmount, AskText.Of(
					$"المبلغ {BillingPage.Money(amount, row!.Currency)} أكبر من المستحق على الفاتورة"
						+ $" ({BillingPage.Money(due, row.Currency)}).",
					$"{BillingPage.Money(amount, row!.Currency)} is more than this bill owes"
						+ $" ({BillingPage.Money(due, row.Currency)})."),
					null, PatientField(row), BillField(row));

			// THE METHOD IS NEVER ASSUMED. See the file header: a default here is a hole in
			// somebody's till that they find when they count it and cannot explain.
			var method = MethodIn(question);
			if (method == null)
				return Blocked(FieldMethod, AskText.Of(
					"بأي طريقة دُفع المبلغ؟ اكتبها في الجملة: كاش، بطاقة، تحويل، أو محفظة.",
					"How was it paid? Say it in the sentence: cash, card, transfer or wallet."),
					null, PatientField(row!), BillField(row!),
					new PagePlanField("amount", FieldAmount, BillingPage.Money(amount, row!.Currency)));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُسجَّل تحصيل {BillingPage.Money(amount, row.Currency)} {MethodText(method).Ar}"
						+ $" من {row.PatientName} على الفاتورة {row.BillNo}"
						+ (amount < due ? $"، ويتبقى {BillingPage.Money(due - amount, row.Currency)}." : "، وتُسدَّد بالكامل."),
					$"{BillingPage.Money(amount, row.Currency)} {MethodText(method).En} will be collected"
						+ $" from {NameEn(row)} against bill {row.BillNo}"
						+ (amount < due ? $", leaving {BillingPage.Money(due - amount, row.Currency)}." : ", settling it in full.")),
				Fields = new List<PagePlanField>
				{
					PatientField(row), BillField(row),
					new("due", AskText.Of("المستحق قبل الدفع", "Outstanding before"), BillingPage.Money(due, row.Currency)),
					new("amount", FieldAmount, BillingPage.Money(amount, row.Currency),
						AmountIn(question) == null
							? AskText.Of("لم تُذكر قيمة، فهذا هو المستحق بالكامل. اكتب المبلغ في الجملة لتحصيل جزء منه.",
								"No amount was said, so this is the whole balance. Say the amount in the sentence to take part of it.")
							: null),
					new("method", FieldMethod, IsAr ? MethodText(method).Ar : MethodText(method).En),
					new("act", FieldAct, IsAr
						? "يُحرَّر إيصال باسمك على ورديتك المفتوحة، ويُرحَّل القيد: مدين النقدية/البنك ودائن ذمم المرضى."
						: "A receipt is issued in your name on your open shift, and the entry posts: cash or bank debited, patient receivables credited."),
				},
				Parameters = new Dictionary<string, string?>
				{
					["billId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["billNo"] = row.BillNo,
					["amount"] = amount.ToString(CultureInfo.InvariantCulture),
					["currencyId"] = row.Currency?.Id?.ToString(CultureInfo.InvariantCulture),
					["method"] = method,
				},
			};
		}

		private static AskText MethodText(string m) => m switch
		{
			HospitalPaymentMethods.Cash => AskText.Of("نقدًا", "in cash"),
			HospitalPaymentMethods.Card => AskText.Of("بالبطاقة", "by card"),
			HospitalPaymentMethods.Transfer => AskText.Of("بتحويل", "by transfer"),
			HospitalPaymentMethods.Wallet => AskText.Of("بالمحفظة", "by wallet"),
			_ => AskText.Of(m, m),
		};

		/// AI-4: the amount collected, in the bill's currency. A collection is not converted by this act, so a bill in a
		/// currency other than the functional one has no rate to compare with the assistant's limit and is refused under
		/// one. No approval workflow exists for a collection: above the limit it is done at the billing desk.
		public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!decimal.TryParse(plan.Parameters.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) || a <= 0)
				return Task.FromResult<MoneyAmount?>(null);
			int? currency = int.TryParse(plan.Parameters.GetValueOrDefault("currencyId"), NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : null;
			return Task.FromResult<MoneyAmount?>(new MoneyAmount(a, currency));
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			if (ctx.EmployeeId is not int me)
				return new PageDone(false, AskText.Of(
					"التحصيل يُسجَّل باسم أمين صندوق، ولا يوجد موظف مرتبط بحسابك.",
					"A payment is recorded against a cashier, and your account has no employee attached."), "no_employee");
			if (!decimal.TryParse(plan.Parameters.GetValueOrDefault("amount"), NumberStyles.Number,
					CultureInfo.InvariantCulture, out var amount) || amount <= 0)
				return new PageDone(false, AskText.Of("مبلغ غير صالح.", "Invalid amount."), "bad_amount");
			var method = plan.Parameters.GetValueOrDefault("method") ?? "";
			var no = plan.Parameters.GetValueOrDefault("billNo") ?? "";

			var r = await BillingPage.Svc(Sp).CollectAsync(ctx, id, amount, method, me, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"حُصِّل {amount.ToString("0.###", CultureInfo.InvariantCulture)} على الفاتورة {no}.",
						$"{amount.ToString("0.###", CultureInfo.InvariantCulture)} collected against bill {no}."),
					null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم يُسجَّل التحصيل: {r.Error}", $"Not collected: {r.Error}"), r.Error);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// 2. "اقفل فاتورة ..." — the bill stops moving and goes to the books.
	// -------------------------------------------------------------------------------------------------
	public sealed class BillingCloseAction : BillingActionBase
	{
		public BillingCloseAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "billing.close";

		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المستشفى ← المالية والتأمين ← «الفوترة والخزينة».",
				"From the menu: Hospital → Finance & insurance → “Billing & cashier”."),
			AskText.Of("افتح الفاتورة وتأكّد من أن كل الخدمات أُضيفت.",
				"Open the bill and check that every service has been added to it."),
			AskText.Of("لا تُقفل الفاتورة وعليها باقٍ غير مسدَّد أو تغطية تأمين ما زالت معلّقة.",
				"A bill does not close while an amount is still outstanding or an insurance approval is still pending."),
			AskText.Of("اضغط «إقفال». بعدها لا يمكن إضافة خدمات — وإن نقص شيء أُعيد فتحها بقيد عكسي.",
				"Press “Close”. After that no further services can be added — if something is missing, it is reopened through the correction path."),
		};

		/// <summary>A closed account is reopened by the correction path, which leaves both facts in the history.</summary>
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("إقفال فاتورة", "Close a bill");
		public override AskText Example => AskText.Of("اقفل فاتورة سالم", "Close Salem's bill");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اقفل الفاتورة", "اقفال الفاتورة", "اقفل", "اغلق الفاتورة", "اغلق", "اقفل الحساب",
			"خلص الفاتورة", "انهي الفاتورة",
			"close bill", "close the bill", "close", "finalise bill", "finalize bill",
		};

		private static bool Eligible(HospitalBillRow b) => b.Status == HospitalBillStatus.Open;

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);

			var (row, problem, choices) = await FindAsync(ctx, question, reading, Eligible, AskText.Of(
				"لا توجد فاتورة مفتوحة.", "No bill is open."), ct);
			if (problem != null) return Blocked(FieldBill, problem, choices);

			var due = BillingPage.Due(row!);
			var fields = new List<PagePlanField>
			{
				PatientField(row!), BillField(row!),
				new("due", AskText.Of("المستحق", "Outstanding"), BillingPage.Money(due, row!.Currency)),
				new("act", FieldAct, IsAr
					? "تُثبَّت بنود الإقامة الجارية، ويُقفل الحساب ويُرحَّل إلى الدفاتر. لا تُضاف بنود بعدها."
					: "Any running accommodation is frozen into lines, the bill is closed and posted to the books. Nothing can be added after."),
			};
			// CLOSING A BILL THAT STILL OWES IS A REAL THING TO DO — an insured bill, or one the
			// patient will pay later — so this WARNS and does not block. The warning says what it
			// becomes, because "closed" and "paid" are not the same word and get confused daily.
			if (due > 0)
				fields.Add(new PagePlanField("owing", AskText.Of("تنبيه", "Warning"), null,
					AskText.Of(
						$"ما زال على هذه الفاتورة {BillingPage.Money(due, row.Currency)}. الإقفال لا يُحصِّل شيئًا —"
							+ " يصبح المبلغ ذمةً على المريض أو جهة التأمين.",
						$"This bill still owes {BillingPage.Money(due, row.Currency)}. Closing collects nothing —"
							+ " the amount becomes a receivable on the patient or the insurer.")));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"ستُقفل فاتورة {row.PatientName} ({row.BillNo}) وتُرحَّل إلى الدفاتر.",
					$"{NameEn(row)}'s bill ({row.BillNo}) will be closed and posted to the books."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["billId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["billNo"] = row.BillNo,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");
			if (IdOf(plan) is not int id) return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var no = plan.Parameters.GetValueOrDefault("billNo") ?? "";
			// "Discharge the patient first", "sign the visit first", "the payer's receivable is not
			// mapped" — the service's own words, because each sends somebody somewhere different.
			var r = await BillingPage.Svc(Sp).CloseAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			return r.Ok
				? new PageDone(true, AskText.Of($"أُقفلت الفاتورة {no}.", $"Bill {no} closed."), null, r.Id, Url(id))
				: new PageDone(false, AskText.Of($"لم تُقفل الفاتورة: {r.Error}", $"Not closed: {r.Error}"), r.Error);
		}
	}
}
