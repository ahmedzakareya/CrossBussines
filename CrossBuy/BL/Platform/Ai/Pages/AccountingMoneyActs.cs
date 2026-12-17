using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// MONEY IN AND MONEY OUT — the receipt and payment vouchers, said instead of typed.
	//
	//   · «استلمنا 500 كاش من شركة النور»  → a receipt voucher from that customer, posted.
	//   · «ادفع 1200 تحويل لمورد الطاقة»     → a payment voucher to that supplier, posted.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM.
	//   · Authority: `pay`, the [AccPerm("pay")] on CreateReceipt and CreatePayment.
	//   · Materiality: at or above the company's approval threshold only a ChiefAccountant may record it
	//     — asked through AccountingApproval, the same rule the controller now asks. Asked in the plan
	//     (so nobody is shown a Save they cannot press) and again in the run.
	//   · Currency: none is chosen here, so the service uses the functional currency — the screen's own
	//     default. A foreign-currency voucher stays on the screen, where the rate is visible.
	//
	// NOTHING ABOUT MONEY IS GUESSED. An amount that was not said is asked for. A method that was not
	// said is asked for — "cash" is a drawer somebody counts. A cash or bank account is chosen only when
	// exactly one fits the method; otherwise the person picks it.
	// =================================================================================================

	internal sealed record Party(int Id, string Name, string? NameEn)
	{
		public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn!;
	}

	public abstract class AccountingMoneyActBase : IPageAction, IPageMoneyAct
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected AccountingMoneyActBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public abstract string Page { get; }
		public virtual IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeAccounting;
		/// The [AccPerm("pay")] on CreateReceipt / CreatePayment.
		public string Action => "pay";
		public abstract string Key { get; }
		/// A posted voucher is corrected by reversing its journal entry; history stays whole.
		public PageUndo Undo => PageUndo.Correctable;
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }
		public virtual IReadOnlyList<AskText> Steps => Array.Empty<AskText>();
		public abstract IReadOnlyList<PageField> Reads { get; }

		/// Who the money is from or to — customers for a receipt, suppliers for a payment.
		private protected abstract Task<List<Party>> PartiesAsync(CrossDbContext db, int companyId, CancellationToken ct);
		private protected abstract string PartyKey { get; }      // the PageSubject field key
		private protected abstract AskText PartyLabel { get; }
		private protected abstract Task<(bool ok, string? error)> WriteAsync(int companyId, int partyId, DateTime date,
			decimal amount, string method, int accountId, string? notes);
		private protected abstract AskText Summary(string party, string amount, string method);
		private protected abstract AskText Done(string party, string amount);
		private protected abstract string ScreenUrl { get; }

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		protected static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);

		private static readonly AskText FAmount = AskText.Of("المبلغ", "Amount");
		private static readonly AskText FMethod = AskText.Of("طريقة الدفع", "Method");
		private static readonly AskText FAccount = AskText.Of("الصندوق / البنك", "Cash / bank account");
		private static readonly AskText FDate = AskText.Of("التاريخ", "Date");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		/// Cash and Bank are the two methods the voucher screens offer. The words are the billing acts'
		/// own (BillingActionBase.MethodIn), mapped onto them: a card or a wallet is not a voucher method.
		private static string? Method(string q) => BillingActionBase.MethodIn(q) switch
		{
			HospitalPaymentMethods.Cash => "Cash",
			HospitalPaymentMethods.Transfer => "Bank",
			_ => q.Contains("شيك") || q.Contains("بنك") || q.Contains("cheque", StringComparison.OrdinalIgnoreCase) ? "Bank" : null,
		};

		private static string MethodShown(string m) => m == "Cash" ? (IsAr ? "نقدًا" : "Cash") : (IsAr ? "بنك" : "Bank");

		/// A pressed choice carries `_12` (the customer or supplier) or `__7` (the account). UNDERSCORES,
		/// NOT LETTERS, for two measured reasons: the amount reader skips any number glued to `_` exactly
		/// as it skips one glued to a letter, so an id is never taken for money; and ReplyLanguage counts
		/// LETTERS — the first version's `acct4` added four Latin ones and turned an Arabic plan English.
		private static int? Pressed(string q, bool account)
		{
			var m = Regex.Match(q, account ? @"(?<!_)__(\d{1,9})\b" : @"(?<!_)_(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		private static readonly Regex TokenRx = new(@"_+\d+\b", RegexOptions.CultureInvariant);

		private string Subject(string q)
		{
			var drop = new HashSet<string>(StringComparer.Ordinal);
			foreach (var k in Keywords) foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var w in new[] { "كاش", "نقدا", "نقدي", "نقد", "تحويل", "حوالة", "بنكي", "بنك", "شيك", "cash", "bank", "transfer", "cheque",
				"من", "الى", "إلى", "ل", "لـ", "مبلغ", "دينار", "جنيه", "ريال", "درهم", "from", "to", "the" })
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);
			var kept = TokenRx.Replace(q, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Where(w => !w.Any(char.IsDigit))
				.Where(w => { var s = ArabicLexicon.NameSafeStem(w); return s.Length > 1 && !drop.Contains(s); });
			return string.Join(" ", kept).Trim();
		}

		private static bool AllIn(string typed, Party p)
		{
			var want = ArabicText.Fold(typed).Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(p.Name) + " " + ArabicText.Fold(p.NameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// AI-4: A PLAN STILL ASKING CARRIES THE AMOUNT ALREADY SAID, so the assistant's limit is checked before the
		/// next question (PageAssistant checks every asking plan). A voucher above the limit is refused, and walking the
		/// person through the method and the account first would only lead them to that refusal. The plan is never
		/// kept or run while it is asking; the amount is the only parameter it carries.
		private static PagePlan Said(PagePlan asking, decimal amount) => asking with
		{
			Parameters = new Dictionary<string, string?> { ["amount"] = amount.ToString(CultureInfo.InvariantCulture) },
		};

		/// <summary>The materiality rule, the controller's own words. Null when this caller may record it.</summary>
		private async Task<AskText?> MaterialityAsync(int companyId, decimal amount, CancellationToken ct)
		{
			var th = await AccountingApproval.ThresholdAsync(Sp.GetRequiredService<CrossDbContext>(), companyId, ct);
			if (!AccountingApproval.NeedsChief(th, amount)) return null;
			if (await AccountingApproval.IsChiefAsync(Sp.GetRequiredService<IAccountingAccessService>())) return null;
			return AskText.Of(
				$"المبلغ ({Money(amount)}) يتجاوز حد الاعتماد — يلزم رئيس الحسابات.",
				$"The amount ({Money(amount)}) exceeds the approval threshold — the chief accountant is required.");
		}

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			reading ??= PageReading.Nothing;
			var q = question ?? "";
			var db = Sp.GetRequiredService<CrossDbContext>();
			var keep = new List<PagePlanField>();

			// ---- WHO ----
			var parties = await PartiesAsync(db, scope.CompanyId, ct);
			Party? party = Pressed(q, account: false) is int pid ? parties.FirstOrDefault(p => p.Id == pid) : null;
			if (party == null)
			{
				var typed = Subject(q);
				var hits = typed.Length < 2 ? new List<Party>() : parties.Where(p => AllIn(typed, p)).ToList();
				hits = PageSubject.Narrow(hits, reading.Said(PartyKey), s => s, s => parties.Where(p => AllIn(s, p)).ToList());
				if (hits.Count == 0)
					return Blocked(PartyLabel, typed.Length < 2
						? AskText.Of($"من {PartyLabel.Ar}؟ اذكر اسمه في الجملة.", $"Which {PartyLabel.En.ToLowerInvariant()}? Name them in the sentence.")
						: AskText.Of($"لا يوجد {PartyLabel.Ar} نشط باسم «{typed}».", $"No active {PartyLabel.En.ToLowerInvariant()} is called “{typed}”."));
				if (hits.Count > 1)
					return Blocked(PartyLabel, AskText.Of($"أكثر من {PartyLabel.Ar} يطابق «{typed}». اختر:", $"More than one matches “{typed}”. Choose:"),
						hits.Take(12).Select(p => new PageChoice(p.Shown(IsAr), null, null, q.Trim() + " _" + p.Id.ToString(CultureInfo.InvariantCulture))).ToList());
				party = hits[0];
			}
			keep.Add(new PagePlanField("party", PartyLabel, party.Shown(IsAr)));

			// ---- HOW MUCH ----
			var amount = BillingActionBase.AmountIn(TokenRx.Replace(q, " "));
			if (amount is not decimal amt)
				return Blocked(FAmount, AskText.Of("كم المبلغ؟ اذكره في الجملة.", "How much? Say the amount in the sentence."), null, keep.ToArray());
			keep.Add(new PagePlanField("amount", FAmount, Money(amt)));

			var material = await MaterialityAsync(scope.CompanyId, amt, ct);
			if (material != null) return Said(Blocked(FAmount, material, null, keep.ToArray()), amt);

			// ---- HOW ----
			var method = Method(q);
			if (method == null)
				return Said(Blocked(FMethod, AskText.Of("نقدًا أم عن طريق البنك؟", "Cash or bank?"), new[]
				{
					new PageChoice(IsAr ? "نقدًا" : "Cash", null, null, q.Trim() + (IsAr ? " كاش" : " cash")),
					new PageChoice(IsAr ? "بنك" : "Bank", null, null, q.Trim() + (IsAr ? " تحويل" : " transfer")),
				}, keep.ToArray()), amt);
			keep.Add(new PagePlanField("method", FMethod, MethodShown(method)));

			// ---- INTO / OUT OF WHICH ACCOUNT — the screen's own list: postable accounts under 1101 ----
			var accounts = (await Sp.GetRequiredService<IChartOfAccountsService>().GetFlatAsync(scope.CompanyId, postableOnly: true))
				.Where(a => a.Code.StartsWith("1101", StringComparison.Ordinal)).ToList();
			AccountNode? acct = Pressed(q, account: true) is int aid ? accounts.FirstOrDefault(a => a.Id == aid) : null;
			if (acct == null)
			{
				bool IsBank(AccountNode a) => (a.Name + " " + a.NameEn).Contains("بنك") || (a.NameEn ?? "").Contains("Bank", StringComparison.OrdinalIgnoreCase);
				var fit = accounts.Where(a => method == "Bank" ? IsBank(a) : !IsBank(a)).ToList();
				if (fit.Count == 0) fit = accounts;
				if (fit.Count == 1) acct = fit[0];
				else if (fit.Count == 0)
					return Said(Blocked(FAccount, AskText.Of("لا يوجد حساب صندوق أو بنك قابل للترحيل (1101…).", "There is no postable cash or bank account (1101…)."), null, keep.ToArray()), amt);
				else
					return Said(Blocked(FAccount, AskText.Of("من أي حساب؟", "Which account?"),
						fit.Take(12).Select(a => new PageChoice(a.Code + " — " + (IsAr ? a.Name : DisplayName.Or(a.NameEn, a.Name)), null, null,
							q.Trim() + " __" + a.Id.ToString(CultureInfo.InvariantCulture))).ToList(), keep.ToArray()), amt);
			}
			keep.Add(new PagePlanField("account", FAccount, acct.Code + " — " + (IsAr ? acct.Name : DisplayName.Or(acct.NameEn, acct.Name))));
			var today = DateTime.Today;
			keep.Add(new PagePlanField("date", FDate, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

			return new PagePlan
			{
				Page = Page,
				Summary = Summary(party.Shown(IsAr), Money(amt), MethodShown(method)),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["party"] = party.Id.ToString(CultureInfo.InvariantCulture),
					["partyName"] = party.Shown(IsAr),
					["amount"] = amt.ToString(CultureInfo.InvariantCulture),
					["method"] = method,
					["account"] = acct.Id.ToString(CultureInfo.InvariantCulture),
					["date"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				},
			};
		}

		/// AI-4: the voucher's amount, in the functional currency (the act chooses none, so the service uses it). No
		/// approval workflow exists for a voucher, so above the assistant's limit it is refused and done on its screen.
		public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default) =>
			Task.FromResult(decimal.TryParse(plan.Parameters.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) && a > 0 ? new MoneyAmount(a) : null);

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("party"), out var party)
				|| !decimal.TryParse(p.GetValueOrDefault("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
				|| !int.TryParse(p.GetValueOrDefault("account"), out var account)
				|| p.GetValueOrDefault("method") is not ("Cash" or "Bank")
				|| !DateTime.TryParseExact(p.GetValueOrDefault("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			// ASKED AGAIN, NOT REMEMBERED: a role can be withdrawn and a threshold lowered between plan and run.
			var material = await MaterialityAsync(scope.CompanyId, amount, ct);
			if (material != null) return new PageDone(false, material, "needs_chief");

			var (ok, err) = await WriteAsync(scope.CompanyId, party, date, amount, p["method"]!, account, null);
			var name = p.GetValueOrDefault("partyName") ?? "";
			return ok
				? new PageDone(true, Done(name, Money(amount)), null, null, ScreenUrl)
				: new PageDone(false, AskText.Of($"لم يُسجَّل: {err}", $"Not recorded: {err}"), err);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// «استلمنا 500 كاش من شركة النور»
	// -------------------------------------------------------------------------------------------------
	public sealed class AccReceiptAction : AccountingMoneyActBase
	{
		public AccReceiptAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		public override string Page => AccReceiptsPage.PageKey;
		public override string Key => "acc.receipt";
		public override AskText Title => AskText.Of("سند قبض من عميل", "Receipt from a customer");
		public override AskText Example => AskText.Of("استلمنا 500 كاش من شركة النور", "Received 500 cash from Al Noor");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"استلمنا", "استلمت", "قبضنا", "قبضت", "سند قبض", "حصلنا من", "دفع لنا", "سدد العميل",
			"received", "receipt from", "customer paid",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «سند قبض جديد».", "Press “New receipt”."),
			AskText.Of("اختر العميل واكتب المبلغ والطريقة وحساب الصندوق أو البنك.", "Choose the customer, then the amount, the method and the cash or bank account."),
			AskText.Of("اضغط «حفظ وترحيل» — يُرحَّل القيد ويُخصم المبلغ من أقدم فواتير العميل.", "Press “Save & post” — the entry posts and the amount settles the customer's oldest invoices first."),
		};
		public override IReadOnlyList<PageField> Reads => PageSubject.CustomerOnly;
		private protected override string PartyKey => PageSubject.CustomerKey;
		private protected override AskText PartyLabel => AskText.Of("العميل", "Customer");
		private protected override string ScreenUrl => "/Accounting/Receipts";

		private protected override async Task<List<Party>> PartiesAsync(CrossDbContext db, int companyId, CancellationToken ct)
			=> await db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId && c.IsActive)
				.Select(c => new Party(c.ID, c.Name, c.NameEn)).ToListAsync(ct);

		private protected override Task<(bool ok, string? error)> WriteAsync(int companyId, int partyId, DateTime date, decimal amount, string method, int accountId, string? notes)
			=> Sp.GetRequiredService<IReceivableService>().CreateReceiptAsync(companyId, partyId, date, amount, method, accountId, notes, null);

		private protected override AskText Summary(string party, string amount, string method) => AskText.Of(
			$"سيُسجَّل سند قبض من {party} بمبلغ {amount} ({method}) ويُرحَّل.",
			$"A receipt of {amount} ({method}) from {party} will be recorded and posted.");
		private protected override AskText Done(string party, string amount) => AskText.Of(
			$"سُجِّل سند القبض من {party} بمبلغ {amount} ورُحِّل.", $"The receipt of {amount} from {party} is recorded and posted.");
	}

	// -------------------------------------------------------------------------------------------------
	// «ادفع 1200 تحويل لمورد الطاقة»
	// -------------------------------------------------------------------------------------------------
	public sealed class AccPaymentAction : AccountingMoneyActBase
	{
		public AccPaymentAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }
		public override string Page => AccPaymentsPage.PageKey;
		public override string Key => "acc.payment";
		public override AskText Title => AskText.Of("سند دفع لمورد", "Payment to a supplier");
		public override AskText Example => AskText.Of("ادفع 1200 تحويل لمورد الطاقة", "Pay 1200 by transfer to the energy supplier");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"ادفع", "دفعنا", "دفعت", "سدد للمورد", "سند دفع", "حول للمورد",
			"pay", "paid", "payment to",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «سند دفع جديد».", "Press “New payment”."),
			AskText.Of("اختر المورد واكتب المبلغ والطريقة وحساب الصندوق أو البنك.", "Choose the supplier, then the amount, the method and the cash or bank account."),
			AskText.Of("اضغط «حفظ وترحيل».", "Press “Save & post”."),
		};
		public override IReadOnlyList<PageField> Reads => PageSubject.VendorOnly;
		private protected override string PartyKey => PageSubject.VendorKey;
		private protected override AskText PartyLabel => AskText.Of("المورد", "Supplier");
		private protected override string ScreenUrl => "/Accounting/Payments";

		private protected override async Task<List<Party>> PartiesAsync(CrossDbContext db, int companyId, CancellationToken ct)
			=> await db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId && v.IsActive)
				.Select(v => new Party(v.ID, v.Name, v.NameEn)).ToListAsync(ct);

		private protected override Task<(bool ok, string? error)> WriteAsync(int companyId, int partyId, DateTime date, decimal amount, string method, int accountId, string? notes)
			=> Sp.GetRequiredService<IPayableService>().CreatePaymentAsync(companyId, partyId, date, amount, method, accountId, notes, null);

		private protected override AskText Summary(string party, string amount, string method) => AskText.Of(
			$"سيُسجَّل سند دفع إلى {party} بمبلغ {amount} ({method}) ويُرحَّل.",
			$"A payment of {amount} ({method}) to {party} will be recorded and posted.");
		private protected override AskText Done(string party, string amount) => AskText.Of(
			$"سُجِّل سند الدفع إلى {party} بمبلغ {amount} ورُحِّل.", $"The payment of {amount} to {party} is recorded and posted.");
	}
}
