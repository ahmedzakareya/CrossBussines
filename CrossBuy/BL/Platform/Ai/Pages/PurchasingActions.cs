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
	// TURN A RECEIVED PURCHASE ORDER INTO A SUPPLIER INVOICE.
	//
	// WHY THIS ONE AND NOT THE OTHERS.
	//   · CREATING a purchase order is a vendor, a warehouse, a date and a grid of priced lines. It
	//     is a form, and a second engineer's SuggestedPurchasing already drafts them from par levels
	//     and supplier history — a second way to raise the same document would make the buyer choose
	//     which of two assistants to believe.
	//   · RECEIVING goods is a physical count against a delivery note, with a batch number and an
	//     expiry date per line read off the cartons. None of that can be made true by a sentence,
	//     and the transfer act already learned what happens when a plan promises what the writer
	//     will refuse.
	//   · INVOICING is different in kind. Everything it needs is already recorded: the order, its
	//     lines, its prices, and the receipts against it. Nothing is measured and nothing is
	//     entered — a decision is taken, and the whole decision fits in one sentence.
	//
	// IT IS ALSO THE ONE THE REPORT POINTS AT. That screen's leading figure is goods received with
	// no supplier invoice — a real liability sitting outside the books — and this is the act that
	// clears it.
	//
	// THE WRITER REMAINS THE AUTHORITY. ProcurementService.ConvertToInvoiceAsync re-checks every
	// precondition, builds the invoice through the document writer, posts the journal entry and
	// verifies its own line provenance before it will commit. The plan below mirrors its refusals so
	// the person is told BEFORE confirming, not after — but it never substitutes for them.
	//
	// AUTHORITY "purchase", the same InvPerm that ConvertPoToInvoice carries on the screen.
	// =================================================================================================
	public sealed class PurchasingInvoiceAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;
		public PurchasingInvoiceAction(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PurchasingPage.PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		public string Action => InventoryPageActions.Purchase;
		public string Key => "purchasing.invoice";

		/// <summary>Whose order this is. The order number, where one is typed, is matched before
		/// this ever runs — a code settles it and nothing needs reading.</summary>
		public IReadOnlyList<PageField> Reads => PageSubject.VendorOnly;

		/// <summary>A purchase invoice posts to the GL and to stock. JournalEntryService.ReverseAsync is the ONE correction primitive and it reverses - it does not delete.</summary>
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("تحويل أمر شراء إلى فاتورة مورّد", "Turn a purchase order into a supplier invoice");
		public AskText Example => AskText.Of(
			"حوّل أمر الشراء PO-2026-00012 إلى فاتورة",
			"Invoice purchase order PO-2026-00012");

		/// The same job done by hand. Read by the procedure layer, which supplies the screen
		/// and the permission from the declarations rather than repeating them here.
		/// <remarks>
		/// AND THE FIRST STEP NO LONGER REPEATS IT EITHER. It used to open with a typed
		/// «المخزون ← المشتريات ← أوامر الشراء» while the heading above it carried the path read
		/// from the menu — and the menu had since renamed that group to «المشتريات والمبيعات». One
		/// answer, two paths, one of them pointing at a group the sidebar no longer shows.
		/// </remarks>
		private static readonly Screen Orders = Screen.At("Inventory", "PurchaseOrders");

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of($"افتح {Orders.Where.Ar}، واختر الأمر.", $"Open {Orders.Where.En} and pick the order."),
			AskText.Of("تأكد أن حالته «معتمد» أو «مستلَم» — الملغى والمقفول لا يُفوتران.", "Check its status is Approved or Received — cancelled and closed ones cannot be invoiced."),
			AskText.Of("تأكد أن للأمر مخزن استلام إن كان فيه صنف مخزني، وإلا رُفضت الفوترة.", "Make sure the order has a receiving warehouse if any line is a stock item, or invoicing is refused."),
			AskText.Of("اضغط «تحويل إلى فاتورة». يُنشأ قيد يومية متوازن ويُقفل الأمر.", "Press “Convert to invoice”. A balanced journal entry is posted and the order is closed."),
		};
		/// <remarks>
		/// THE PREPOSITION TRAVELS SEPARATELY, so the phrase has to be listed apart from the verb.
		/// «حوّل أمر الشراء PO-2026-02031 إلى فاتورة» is how anybody actually writes this, and the
		/// listed «حوّل لفاتورة» never appears in it — the words are three apart. The sentence then
		/// weighed as a QUESTION, because «أمر الشراء» is two words of the buying vocabulary while
		/// the act matched only the single «حوّل», and the assistant answered with a list of open
		/// orders instead of planning the one it had been handed by number.
		///
		/// So the destination is a keyword in its own right. It ties with «أمر الشراء» at two words,
		/// and a tie goes to the act — somebody who typed a verb and a document number meant the verb.
		/// </remarks>
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"حول لفاتورة", "حوّل لفاتورة", "الى فاتورة", "إلى فاتورة", "لفاتورة المورد",
			"اعمل فاتورة", "افتح فاتورة", "سجل فاتورة المورد", "اعمله فاتورة",
			"فوتر", "فوترة", "اصدر فاتورة", "قيد فاتورة المورد", "فاتورة مورد", "فاتورة المورد",
			"invoice", "convert to invoice", "to invoice", "raise invoice", "bill it",
			"book the invoice", "supplier invoice",
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);
		private static string Doc(string s) => IsAr ? ArabicText.Isolate(s) : s;

		// ---- the plan ------------------------------------------------------------------------------

		/// <summary>Without a reading — exactly what this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var today = DateTime.Today;
			var svc = PurchasingPage.Svc(_sp);
			var board = await svc.BoardAsync(scope.CompanyId, today, ct);

			// Only orders this act could actually act on are ever offered or searched. An order
			// already invoiced or cancelled is not "the one they meant" — and saying so is more
			// use than "no such order".
			var candidates = board.Orders.Where(o => o.CouldInvoice).ToList();

			PurchOrderRow? row = null;
			var pressed = System.Text.RegularExpressions.Regex.Match(question ?? "", @"#(\d{1,9})");
			if (pressed.Success && int.TryParse(pressed.Groups[1].Value, out var id))
				row = await svc.OrderAsync(scope.CompanyId, id, ct);
			else
			{
				// BY ITS PRINTED NUMBER FIRST. "PO-2026-00012", "po 2026 00012" and "PO202600012"
				// are one thing to the person who typed them; ArabicText.SaysCode is what makes them
				// one thing here. The pharmacy learned this when the folder split RX-000001 in two
				// and the screen offered a prescription it then denied.
				var byCode = board.Orders.Where(o => ArabicText.SaysCode(question, o.OrderNo)).ToList();
				if (byCode.Count == 1) row = byCode[0];
				else if (byCode.Count > 1)
					return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
						"أكثر من أمر يطابق هذا الرقم. اختر الأمر:", "More than one order matches that number. Choose which:"),
						Offer(byCode));
				else
				{
					reading ??= PageReading.Nothing;
					var typed = Subject(question, board);
					if (typed.Length < 2)
						return candidates.Count == 0
							? Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
								"لا أمر شراء قابل للتحويل إلى فاتورة الآن.", "No purchase order can be invoiced right now."))
							: Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
								"أيّ أمر شراء؟ اذكر رقمه أو اسم المورّد.", "Which purchase order? Give its number, or the supplier's name."),
								Offer(candidates));

					var byVendor = candidates.Where(o => VendorMatches(typed, o)).ToList();
					// Consulted only where the words alone found none or several — PageSubject.Narrow.
					byVendor = PageSubject.Narrow(byVendor, reading.Said(PageSubject.VendorKey),
						s => Subject(s, board), s => candidates.Where(o => VendorMatches(s, o)).ToList());
					if (byVendor.Count == 0)
					{
						var elsewhere = board.Orders.Where(o => VendorMatches(typed, o)).ToList();
						if (elsewhere.Count > 0)
							return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
								$"لا أمر قابل للفوترة لدى «{typed}» — أوامره الحالية {StateText(elsewhere[0]).Ar}.",
								$"No invoiceable order for “{typed}” — its current orders are {StateText(elsewhere[0]).En}."));
						return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
							$"لا أمر شراء يطابق «{typed}».", $"No purchase order matches “{typed}”."), Offer(candidates));
					}
					if (byVendor.Count > 1)
						return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
							$"لدى «{typed}» أكثر من أمر قابل للفوترة. اختر الأمر:",
							$"“{typed}” has more than one invoiceable order. Choose which:"), Offer(byVendor));
					row = byVendor[0];
				}
			}

			if (row == null)
				return Blocked(AskText.Of("أمر الشراء", "Purchase order"),
					AskText.Of("لا أمر شراء بهذا الرقم.", "There is no purchase order with that number."), Offer(candidates));

			// ---- the writer's own refusals, asked BEFORE the confirmation -----------------------------
			if (row.Invoiced)
				return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} محوَّل إلى فاتورة بالفعل.",
					$"Order {row.OrderNo} has already been turned into an invoice."), null, OrderField(row));
			if (row.Cancelled)
				return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} ملغى.", $"Order {row.OrderNo} is cancelled."), null, OrderField(row));
			if (!row.CouldInvoice)
				return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} حالته «{row.Status}» — لا بد أن يكون معتمدًا قبل الفوترة.",
					$"Order {row.OrderNo} is “{row.Status}” — it must be approved before it can be invoiced."), null, OrderField(row));

			// The receipt history the report cannot see, and the one the writer refuses on.
			if (await svc.ReceiptsAlreadyInvoicedAsync(scope.CompanyId, row.Id, ct))
				return Blocked(AskText.Of("الاستلامات", "Receipts"), AskText.Of(
					$"استلامات الأمر {Doc(row.OrderNo)} عليها تاريخ فوترة بالفعل — تُراجَع علاقتها بالمصدر قبل أي تحويل.",
					$"The receipts against order {row.OrderNo} already carry invoice history — their source relations need review before any conversion."),
					null, OrderField(row));

			// A STOCK LINE WITH NOWHERE TO BE RECEIVED. PayableService refuses this outright, and the
			// first real invoice this act planned said "ready" and then came back with
			// "ITM-0004 is a stock item, so its line needs a warehouse". Knowable beforehand; the
			// transfer act learned the same lesson about batches.
			var noWarehouse = await svc.StockLineWithoutWarehouseAsync(scope.CompanyId, row.Id, ct);
			if (noWarehouse != null)
				return Blocked(AskText.Of("أمر الشراء", "Purchase order"), AskText.Of(
					$"الأمر {Doc(row.OrderNo)} بلا مخزن استلام، وفيه صنف مخزني ({noWarehouse}) — الفوترة بهذا الشكل تقيّد المخزون بقيمة لا تدخل أي رف. حدِّد مخزن الاستلام على الأمر أولًا.",
					$"Order {row.OrderNo} has no receiving warehouse and carries a stock item ({noWarehouse}) — invoicing it would debit inventory for goods that never reach a shelf. Set the receiving warehouse on the order first."),
					null, OrderField(row));

			var fields = new List<PagePlanField>
			{
				OrderField(row),
				new("vendor", AskText.Of("المورّد", "Supplier"), PurchasingPage.VendorLabel(row)),
				new("total", AskText.Of("قيمة الأمر", "Order value"), M(row.GrandTotal)),
				new("received", AskText.Of("المستلَم", "Received"),
					row.OrderedQty > 0 ? $"{Q(row.ReceivedQty)} / {Q(row.OrderedQty)}" : Q(row.ReceivedQty)),
				new("act", AskText.Of("ما سيحدث", "What will happen"), IsAr
					? "تُنشأ فاتورة مورّد بقيد يومية متوازن، ويُقفل أمر الشراء، وتُربط استلاماته بالفاتورة."
					: "A supplier invoice is created with a balanced journal entry, the purchase order is closed, and its receipts are linked to the invoice."),
			};

			// NOTHING HAS ARRIVED YET — A WARNING, NOT A VETO.
			//
			// The writer permits invoicing an approved order with no receipt against it, and that is
			// sometimes right: a prepayment, or a service with nothing to receive. It is also the
			// shape of an expensive mistake — booking a liability for goods that never came. The
			// person must READ it; they must not be stopped by it.
			if (!row.AnyReceipt)
				fields.Add(new PagePlanField("nothing", AskText.Of("لم يصل شيء", "Nothing received"), null,
					Warning: AskText.Of(
						"لم يُسجَّل أي استلام على هذا الأمر. الفوترة ستُثبت التزامًا لبضاعة لم تدخل المخزن — إن كانت دفعة مقدَّمة أو خدمة فهذا صحيح، وإلا فراجعها أولًا.",
						"No receipt has been recorded against this order. Invoicing will book a liability for goods that have not come in — right for a prepayment or a service, otherwise check it first.")));
			else if (row.ReceivedQty < row.OrderedQty)
				fields.Add(new PagePlanField("partial", AskText.Of("استلام جزئي", "Partly received"), null,
					Warning: AskText.Of(
						$"وصل {Q(row.ReceivedQty)} من {Q(row.OrderedQty)} فقط. التحويل يُقفل الأمر بالكامل، فما لم يصل لن يبقى عليه أمر مفتوح.",
						$"Only {Q(row.ReceivedQty)} of {Q(row.OrderedQty)} has arrived. Converting closes the order completely, so what has not come will no longer have an open order against it.")));

			return new PagePlan
			{
				Page = Page,
				ActionKey = Key,
				ActionTitle = Title,
				Summary = AskText.Of(
					$"سيُحوَّل أمر الشراء {Doc(row.OrderNo)} من {row.Vendor} بقيمة {M(row.GrandTotal)} إلى فاتورة مورّد.",
					$"Purchase order {row.OrderNo} from {row.VendorEn}, worth {M(row.GrandTotal)}, will become a supplier invoice."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["poId"] = row.Id.ToString(CultureInfo.InvariantCulture),
					["orderNo"] = row.OrderNo,
					["vendor"] = IsAr ? row.Vendor : row.VendorEn,
				},
			};
		}

		// ---- the run -------------------------------------------------------------------------------

		/// AI-4: the order's grand total, re-read now. A foreign-currency order is converted at the rate the order
		/// carries — the rate the invoice conversion itself passes on — and without one it cannot be compared. No approval
		/// workflow exists for invoicing an order, so above the assistant's limit it is refused and done on its screen.
		public async Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("poId"), out var id)) return null;
			var company = scope.CompanyId;
			var o = await _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().PurchaseOrders.AsNoTracking()
				.Where(x => x.ID == id && x.CompanyID == company)
				.Select(x => new { x.GrandTotal, x.CurrencyId, x.ExchangeRate }).FirstOrDefaultAsync(ct);
			if (o == null) return null;
			return new MoneyAmount(o.GrandTotal, o.CurrencyId, o.ExchangeRate is decimal r && r > 0 ? o.GrandTotal * r : null);
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("poId"), out var poId))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var orderNo = plan.Parameters.GetValueOrDefault("orderNo") ?? "";
			var vendor = plan.Parameters.GetValueOrDefault("vendor") ?? "";

			var (ok, err, invoiceId) = await _sp.GetRequiredService<IProcurementService>()
				.ConvertToInvoiceAsync(scope.CompanyId, poId, null);

			return ok
				? new PageDone(true, AskText.Of(
					$"أُنشئت فاتورة المورّد {vendor} عن الأمر {Doc(orderNo)} (#{invoiceId}).",
					$"Supplier invoice created for {vendor} against order {orderNo} (#{invoiceId})."),
					null, invoiceId, "/Inventory/PurchaseOrders")
				: new PageDone(false, AskText.Of($"لم تُنشأ الفاتورة: {err}", $"Not invoiced: {err}"), err);
		}

		// ---- reading the sentence --------------------------------------------------------------------

		private static AskText StateText(PurchOrderRow o) => o.Invoiced
			? AskText.Of("محوَّلة إلى فواتير بالفعل", "already invoiced")
			: o.Cancelled ? AskText.Of("ملغاة", "cancelled")
			: AskText.Of($"بحالة «{o.Status}»", $"in status “{o.Status}”");

		/// What is left of the sentence once the verb, the numbers and the joining words are gone —
		/// which is what the person called the supplier.
		private string Subject(string question, PurchBoard board)
		{
			var drop = AskVocabulary.NotANameStems(
				AskVocabulary.PurchOpen, AskVocabulary.PurchLate, AskVocabulary.PurchUninvoiced);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var s in ArabicLexicon.NameSafeStems("امر اوامر شراء فاتورة فواتير المورد مورد order po invoice supplier vendor"))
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

		/// Matched by WORDS, all of them, so «الشرق» does not select «الشرق الأوسط» and «شرق الدلتا»
		/// at once while «الشرق الاوسط» selects exactly one.
		private static bool VendorMatches(string typed, PurchOrderRow o)
		{
			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return false;
			var have = (ArabicText.Fold(o.Vendor) + " " + ArabicText.Fold(o.VendorEn))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return want.All(have.Contains);
		}

		private static PagePlanField OrderField(PurchOrderRow o) => new(
			"order", AskText.Of("أمر الشراء", "Purchase order"), o.OrderNo,
			Detail: o.OrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
					+ " · " + PurchasingPage.VendorLabel(o));

		private IReadOnlyList<PageChoice> Offer(IEnumerable<PurchOrderRow> rows) =>
			rows.OrderByDescending(o => o.Id).Take(12).Select(o => new PageChoice(
				Label: o.OrderNo,
				Detail: PurchasingPage.VendorLabel(o) + " · " + M(o.GrandTotal)
						+ (o.AnyReceipt ? (IsAr ? " · مستلَم" : " · received") : (IsAr ? " · لم يصل" : " · nothing in")),
				Photo: null,
				Question: (IsAr ? "حوّل لفاتورة #" : "invoice #") + o.Id.ToString(CultureInfo.InvariantCulture),
				Initials: null)).ToList();

		/// <summary>A plan that cannot run, with the reason UNDER the field it belongs to.</summary>
		/// <remarks>
		/// Attaches the problem to a field already on the plan when the labels match, rather than
		/// adding a second row with the same label — two rows both headed «أمر الشراء», one with the
		/// number and one with a dash, read as a rendering fault. Same rule as the transfer act.
		/// </remarks>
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
