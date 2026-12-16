using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// BILL WHAT HAS ALREADY GONE OUT.
	//
	// The act the selling report points straight at. Its leading figure is goods delivered with no
	// sales invoice against them — stock that left the building for which the company has no money
	// and no receivable — and this is the one instruction that clears it.
	//
	// WHY THIS ONE. Raising a sales order is a customer, a price list and a grid of lines; a
	// delivery is a physical pick against a note. Invoicing needs nothing that is not already
	// recorded: the order, its prices, and the deliveries posted against it. A decision, not a
	// measurement, and the whole decision fits in a sentence.
	//
	// AUTHORITY "doc", the same InvPerm that ConvertSoToInvoice carries on the screen. Unlike the
	// purchase side, selling is NOT gated by "purchase" — I checked the controller rather than
	// assuming the two mirrored each other, and they do not.
	//
	// THE WRITER STAYS THE AUTHORITY. SellingService.ConvertToInvoiceAsync re-checks everything,
	// posts the journal entry and links the deliveries. The plan mirrors its refusals so they are
	// read BEFORE the confirmation, never instead of it.
	// =================================================================================================
	public sealed class SellingInvoiceAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;
		public SellingInvoiceAction(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => SellingPage.PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		public string Action => InventoryPageActions.Doc;
		public string Key => "selling.invoice";

		/// <summary>Whose order this is. As in purchasing, a typed order number settles it first.</summary>
		public IReadOnlyList<PageField> Reads => PageSubject.CustomerOnly;

		/// <summary>A sales invoice posts to the GL and to stock. Same correction path as the purchase side.</summary>
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("تحويل أمر بيع إلى فاتورة", "Turn a sales order into an invoice");
		public AskText Example => AskText.Of(
			"حوّل أمر البيع SO-2026-00014 إلى فاتورة",
			"Invoice sales order SO-2026-00014");

		/// The same job done by hand. Read by the procedure layer, which supplies the screen
		/// and the permission from the declarations rather than repeating them here.
		/// <remarks>The opening step's path is read from the menu — see PurchasingActions.</remarks>
		private static readonly Screen Orders = Screen.At("Inventory", "SalesOrders");

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of($"افتح {Orders.Where.Ar}، واختر الأمر.", $"Open {Orders.Where.En} and pick the order."),
			AskText.Of("تأكد أن حالته ليست «ملغى» ولا «مقفول».", "Check it is neither cancelled nor closed."),
			AskText.Of("إن كان عليه تسليمات فلا بد أن يكون أحدها غير مفوتر؛ وإلا اشحن المتبقّي أولًا.", "If it has deliveries, at least one must be unbilled; otherwise ship the rest first."),
			AskText.Of("اضغط «تحويل إلى فاتورة». تُنشأ فاتورة بيع بقيد متوازن ويُقفل الأمر.", "Press “Convert to invoice”. A sales invoice is posted with a balanced entry and the order closes."),
		};

		/// <remarks>
		/// THE DESTINATION IS ITS OWN KEYWORD, for the reason the purchase act had to learn: the
		/// preposition travels separately. «حوّل أمر البيع SO-… إلى فاتورة» never contains the
		/// glued «حوّل لفاتورة», so the sentence weighed as a question about sales and was answered
		/// with a list instead of being planned.
		/// </remarks>
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"حول لفاتورة", "حوّل لفاتورة", "الى فاتورة", "إلى فاتورة", "اعمله فاتورة",
			"اعمل فاتورة", "افتح فاتورة", "اصدر فاتورة", "فوتر", "فوترة", "افوتر",
			"فاتورة بيع", "فاتورة العميل", "اصدر فاتورة للعميل",
			"invoice", "convert to invoice", "to invoice", "raise invoice", "bill it",
			"bill the customer", "sales invoice",
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);
		private static string Doc(string s) => IsAr ? ArabicText.Isolate(s) : s;

		/// <summary>Without a reading — exactly what this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var today = DateTime.Today;
			var svc = SellingPage.Svc(_sp);
			var board = await svc.BoardAsync(scope.CompanyId, today, ct);
			var candidates = board.Orders.Where(o => o.CouldInvoice).ToList();

			SellOrderRow? row = null;
			var pressed = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (pressed.Success && int.TryParse(pressed.Groups[1].Value, out var id))
				row = await svc.OrderAsync(scope.CompanyId, id, ct);
			else
			{
				var byCode = board.Orders.Where(o => ArabicText.SaysCode(question, o.OrderNo)).ToList();
				if (byCode.Count == 1) row = byCode[0];
				else if (byCode.Count > 1)
					return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
						"أكثر من أمر يطابق هذا الرقم. اختر الأمر:", "More than one order matches that number. Choose which:"),
						Offer(byCode));
				else
				{
					reading ??= PageReading.Nothing;
					var typed = Subject(question);
					if (typed.Length < 2)
						return candidates.Count == 0
							? Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
								"لا أمر بيع قابل للفوترة الآن.", "No sales order can be invoiced right now."))
							: Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
								"أيّ أمر بيع؟ اذكر رقمه أو اسم العميل.", "Which sales order? Give its number, or the customer's name."),
								Offer(candidates));

					var byCustomer = candidates.Where(o => CustomerMatches(typed, o)).ToList();
					// Consulted only where the words alone found none or several — PageSubject.Narrow.
					byCustomer = PageSubject.Narrow(byCustomer, reading.Said(PageSubject.CustomerKey),
						s => Subject(s), s => candidates.Where(o => CustomerMatches(s, o)).ToList());
					if (byCustomer.Count == 0)
					{
						var elsewhere = board.Orders.Where(o => CustomerMatches(typed, o)).ToList();
						if (elsewhere.Count > 0)
							return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
								$"لا أمر قابل للفوترة لدى «{typed}» — أوامره {StateText(elsewhere[0]).Ar}.",
								$"No invoiceable order for “{typed}” — its orders are {StateText(elsewhere[0]).En}."));
						return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
							$"لا أمر بيع يطابق «{typed}».", $"No sales order matches “{typed}”."), Offer(candidates));
					}
					if (byCustomer.Count > 1)
						return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
							$"لدى «{typed}» أكثر من أمر قابل للفوترة. اختر الأمر:",
							$"“{typed}” has more than one invoiceable order. Choose which:"), Offer(byCustomer));
					row = byCustomer[0];
				}
			}

			if (row == null)
				return Blocked(AskText.Of("أمر البيع", "Sales order"),
					AskText.Of("لا أمر بيع بهذا الرقم.", "There is no sales order with that number."), Offer(candidates));

			if (row.Invoiced)
				return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} محوَّل إلى فاتورة بالفعل.",
					$"Order {row.OrderNo} has already been turned into an invoice."), null, OrderField(row));
			if (row.Cancelled)
				return Blocked(AskText.Of("أمر البيع", "Sales order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} ملغى.", $"Order {row.OrderNo} is cancelled."), null, OrderField(row));

			// THE REFUSAL THE WRITER MAKES THAT THE REPORT CANNOT SEE: an order that HAS deliveries,
			// all of them already invoiced. Asked here so the person is told before they commit.
			var (anyDelivery, anyUninvoiced) = await svc.DeliveryStateAsync(scope.CompanyId, row.Id, ct);
			if (anyDelivery && !anyUninvoiced)
				return Blocked(AskText.Of("التسليمات", "Deliveries"), AskText.Of(
					$"كل تسليمات الأمر {Doc(row.OrderNo)} مفوترة بالفعل. اشحن الكمية المتبقّية أولًا ثم افوترها.",
					$"Every delivery on order {row.OrderNo} has already been invoiced. Deliver the remaining quantity first, then invoice it."),
					null, OrderField(row));

			var fields = new List<PagePlanField>
			{
				OrderField(row),
				new("customer", AskText.Of("العميل", "Customer"), SellingPage.CustomerLabel(row)),
				new("total", AskText.Of("قيمة الأمر", "Order value"), M(row.GrandTotal)),
				new("delivered", AskText.Of("المسلَّم", "Delivered"),
					row.OrderedQty > 0 ? $"{Q(row.DeliveredQty)} / {Q(row.OrderedQty)}" : Q(row.DeliveredQty)),
				new("act", AskText.Of("ما سيحدث", "What will happen"), IsAr
					? "تُنشأ فاتورة بيع بقيد يومية متوازن، ويُقفل أمر البيع، وتُربط تسليماته بالفاتورة."
					: "A sales invoice is created with a balanced journal entry, the sales order is closed, and its deliveries are linked to it."),
			};

			// NOTHING HAS SHIPPED — A WARNING, NOT A VETO. The writer permits it, and sometimes it
			// is right: a deposit, or a service with nothing to deliver. It is also how a customer
			// gets billed for goods they never received, so it must be READ.
			if (!row.AnyDelivery)
				fields.Add(new PagePlanField("nothing", AskText.Of("لم يخرج شيء", "Nothing delivered"), null,
					Warning: AskText.Of(
						"لم يُسجَّل أي تسليم على هذا الأمر. الفوترة ستُطالب العميل ببضاعة لم تخرج — إن كانت دفعة مقدَّمة أو خدمة فهذا صحيح، وإلا فراجعها أولًا.",
						"No delivery has been recorded against this order. Invoicing will bill the customer for goods that have not gone out — right for a deposit or a service, otherwise check it first.")));
			else if (row.DeliveredQty < row.OrderedQty)
				fields.Add(new PagePlanField("partial", AskText.Of("تسليم جزئي", "Partly delivered"), null,
					Warning: AskText.Of(
						$"خرج {Q(row.DeliveredQty)} من {Q(row.OrderedQty)} فقط. التحويل يُقفل الأمر، فما لم يخرج لن يبقى عليه أمر مفتوح.",
						$"Only {Q(row.DeliveredQty)} of {Q(row.OrderedQty)} has gone out. Converting closes the order, so what has not shipped will no longer have an open order against it.")));

			return new PagePlan
			{
				Page = Page,
				ActionKey = Key,
				ActionTitle = Title,
				Summary = AskText.Of(
					$"سيُحوَّل أمر البيع {Doc(row.OrderNo)} لـ{row.Customer} بقيمة {M(row.GrandTotal)} إلى فاتورة بيع.",
					$"Sales order {row.OrderNo} for {row.CustomerEn}, worth {M(row.GrandTotal)}, will become a sales invoice."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["soId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["orderNo"] = row.OrderNo,
					["customer"] = IsAr ? row.Customer : row.CustomerEn,
				},
			};
		}

		/// AI-4: the order's grand total, re-read now. A foreign-currency order is converted at the rate the order
		/// carries — the rate the invoice conversion itself passes on — and without one it cannot be compared. No approval
		/// workflow exists for invoicing an order, so above the assistant's limit it is refused and done on its screen.
		public async Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("soId"), out var id)) return null;
			var company = scope.CompanyId;
			var o = await _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().SalesOrders.AsNoTracking()
				.Where(x => x.ID == id && x.CompanyID == company)
				.Select(x => new { x.GrandTotal, x.CurrencyId, x.ExchangeRate }).FirstOrDefaultAsync(ct);
			if (o == null) return null;
			return new MoneyAmount(o.GrandTotal, o.CurrencyId, o.ExchangeRate is decimal r && r > 0 ? o.GrandTotal * r : null);
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("soId"), out var soId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var orderNo = plan.Parameters.GetValueOrDefault("orderNo") ?? "";
			var customer = plan.Parameters.GetValueOrDefault("customer") ?? "";

			var (ok, err, invoiceId) = await _sp.GetRequiredService<ISellingService>()
				.ConvertToInvoiceAsync(scope.CompanyId, soId, null);

			return ok
				? new PageDone(true, AskText.Of(
					$"أُنشئت فاتورة البيع لـ{customer} عن الأمر {Doc(orderNo)} (#{invoiceId}).",
					$"Sales invoice created for {customer} against order {orderNo} (#{invoiceId})."),
					null, invoiceId, "/Inventory/SalesOrders")
				: new PageDone(false, AskText.Of($"لم تُنشأ الفاتورة: {err}", $"Not invoiced: {err}"), err);
		}

		private static AskText StateText(SellOrderRow o) => o.Invoiced
			? AskText.Of("مفوترة بالفعل", "already invoiced")
			: o.Cancelled ? AskText.Of("ملغاة", "cancelled")
			: AskText.Of($"بحالة «{o.Status}»", $"in status “{o.Status}”");

		private string Subject(string question)
		{
			var drop = AskVocabulary.NotANameStems(
				AskVocabulary.SellOpen, AskVocabulary.SellLate, AskVocabulary.SellUnbilled);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var s in ArabicLexicon.NameSafeStems("امر اوامر بيع فاتورة فواتير العميل عميل order so invoice customer"))
				drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(question ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				if (raw.All(c => char.IsDigit(c) || c == '-' || c == '.')) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		private static bool CustomerMatches(string typed, SellOrderRow o)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(o.Customer) + " " + ArabicText.Fold(o.CustomerEn))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		private static PagePlanField OrderField(SellOrderRow o) => new(
			"order", AskText.Of("أمر البيع", "Sales order"), o.OrderNo,
			Detail: o.OrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
					+ " · " + SellingPage.CustomerLabel(o));

		private IReadOnlyList<PageChoice> Offer(IEnumerable<SellOrderRow> rows) =>
			rows.OrderByDescending(o => o.Id).Take(12).Select(o => new PageChoice(
				Label: o.OrderNo,
				Detail: SellingPage.CustomerLabel(o) + " · " + M(o.GrandTotal)
						+ (o.AnyDelivery ? (IsAr ? " · خرج" : " · shipped") : (IsAr ? " · لم يخرج" : " · nothing out")),
				Photo: null,
				Question: (IsAr ? "حوّل لفاتورة #" : "invoice #") + o.Id.ToString(CultureInfo.InvariantCulture),
				Initials: null)).ToList();

		/// The problem joins the field it is about, rather than adding a second row with the same
		/// label — two rows both headed «أمر البيع» read as a rendering fault.
		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
		{
			var fields = new List<PagePlanField>();
			bool attached = false;
			foreach (var f in before)
			{
				if (!attached && f.Label.Ar == label.Ar) { fields.Add(f with { Problem = problem }); attached = true; }
				else fields.Add(f);
			}
			if (!attached) fields.Add(new PagePlanField("blocked", label, null, problem));

			return new PagePlan
			{
				Page = Page,
				ActionKey = Key,
				ActionTitle = Title,
				Fields = fields,
				Choices = choices ?? Array.Empty<PageChoice>(),
			};
		}
	}
}
