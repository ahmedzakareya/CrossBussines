using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// BUYING — the screen the store's own figures point at.
	//
	// The inventory assistant reports 21 lines out of stock and 113 item/warehouse pairs with no
	// reorder level. Every one of those sentences ends at a purchase order, and until now the buying
	// screens could only be read as tables of documents: which orders exist, and what status column
	// each one carries.
	//
	// THE THREE QUESTIONS A BUYER ACTUALLY HAS, none of which that table answers:
	//   · WHAT IS STILL COMING, and how much money is tied up in it.
	//   · WHO IS LATE. The only figure in this module that names a supplier who has let somebody
	//     down, and the only one that can be acted on by picking up a telephone.
	//   · WHAT ARRIVED WITHOUT A BILL. Goods posted into stock with no supplier invoice against
	//     them — a real liability that is nowhere in the accounts, and a number an accountant needs
	//     at every month end. THE PRODUCT HAS NEVER SHOWN IT ANYWHERE.
	//
	// HALF-DELIVERED IS NOT A STATUS. PurchaseOrder.Status reaches "Received" only when every line
	// is complete, so an order with nine of ten cartons in looks exactly like one where nothing has
	// arrived. The lines' own ReceivedQty is what separates them, and the report says which it is.
	//
	// WHAT IS DELIBERATELY NOT HERE: ADVISING WHAT TO BUY. A second engineer's SuggestedPurchasing
	// screen already derives that from par levels and supplier history, and a second opinion on the
	// same question, phrased differently, is worse than none — the buyer would have to decide which
	// of the two to believe. This page reports what has ALREADY been ordered.
	// =================================================================================================
	public sealed class PurchasingPage : IPageAi
	{
		public const string PageKey = "inventory.purchasing";

		private readonly IServiceProvider _sp;
		public PurchasingPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		/// Reading what has been ordered needs the module's read, as every buying list does.
		public string Action => InventoryPageActions.Read;
		public AskText Title => AskText.Of("المشتريات", "Purchasing");

		/// Where somebody opens this screen from, said as the menu says it.
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Inventory", "PurchaseOrders");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects =>
			new[] { AskVocabulary.PurchOpen, AskVocabulary.PurchLate, AskVocabulary.PurchUninvoiced };

		internal static PurchasingBoardService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<PurchasingBoardService>(sp);

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);

		internal static string VendorLabel(PurchOrderRow r) => IsAr ? r.Vendor : r.VendorEn;

		/// A document number inside Arabic prose, fenced so the bidi algorithm cannot reorder it.
		private static string Doc(string s) => IsAr ? ArabicText.Isolate(s) : s;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var today = DateTime.Today;
			var board = await Svc(_sp).BoardAsync(scope.CompanyId, today, ct);

			// THE ROWS ARE THE WORST FEW HUNDRED; THE COUNTS ARE ALL OF THEM. Taking a count off a
			// clipped list under-reports exactly when there is most to report, which is the one
			// direction a figure like this must never be wrong in. Rows below are for NAMING the
			// worst case; every number comes from board.Counts.
			var open = board.Orders.Where(o => o.Open).ToList();
			var late = open.Where(o => o.Late(today)).ToList();
			var c = board.Counts;

			var figures = new List<PageFigure>
			{
				new("late", AskText.Of("أوامر تأخّر توريدها", "Orders past their delivery date"), N(c.Late), c.Late > 0),
				new("uninvoiced", AskText.Of("استلامات بلا فاتورة مورّد", "Receipts with no supplier invoice"), N(c.Uninvoiced), c.Uninvoiced > 0),
				new("uninvoicedValue", AskText.Of("قيمتها", "Their value"), M(board.UninvoicedValue), board.UninvoicedValue > 0),
				new("open", AskText.Of("أوامر لم تكتمل", "Orders not fully received"), N(c.Open), c.Open > 0),
				new("onorder", AskText.Of("قيمة ما لم يصل بعد", "Value still to arrive"), M(board.OnOrderValue)),
				new("partial", AskText.Of("وصل بعضها فقط", "Partly delivered"), N(c.PartlyDelivered), c.PartlyDelivered > 0),
				new("vendors", AskText.Of("موردون مسجّلون", "Suppliers on file"), N(board.VendorCount)),
			};

			var findings = new List<PageFinding>();

			// THE UNRECORDED LIABILITY LEADS. Everything else here is about waiting; this one is
			// about money that is already owed and is not in the books.
			if (c.Uninvoiced > 0 && board.Uninvoiced.Count > 0)
			{
				var oldest = board.Uninvoiced.OrderBy(u => u.ReceiptDate).First();
				int days = Math.Max(0, (int)(today - oldest.ReceiptDate.Date).TotalDays);
				findings.Add(new PageFinding(AskText.Of(
					$"بضاعة دخلت المخزن بلا فاتورة مورّد: {PageSay.Ar(c.Uninvoiced, Receipts)} بقيمة {M(board.UninvoicedValue)} — أقدمها {Doc(oldest.ReceiptNo)} منذ {PageSay.Ar(days, Days)}. الالتزام قائم وغير مسجَّل.",
					$"Goods in stock with no supplier invoice: {PageSay.En(c.Uninvoiced, "receipt", "receipts")} worth {M(board.UninvoicedValue)} — the oldest is {oldest.ReceiptNo}, {PageSay.En(days, "day", "days")} ago. The liability is real and unrecorded.")));
			}

			if (c.Late > 0 && late.Count > 0)
			{
				var worst = late.OrderByDescending(o => o.DaysLate(today)).First();
				var byVendor = late.GroupBy(o => o.VendorId)
					.OrderByDescending(g => g.Count()).First();
				findings.Add(new PageFinding(AskText.Of(
					$"تأخّر عن موعد التسليم: {PageSay.Ar(c.Late, Orders)} — أطولها {Doc(worst.OrderNo)} من {worst.Vendor} منذ {PageSay.Ar(worst.DaysLate(today), Days)}.",
					$"Past the delivery date: {PageSay.En(c.Late, "order", "orders")} — the worst is {worst.OrderNo} from {worst.VendorEn}, {PageSay.En(worst.DaysLate(today), "day", "days")} late.")));
				if (byVendor.Count() > 1)
					findings.Add(new PageFinding(AskText.Of(
						$"أكثر مورّد متأخّر: {VendorLabel(byVendor.First())} — {PageSay.Ar(byVendor.Count(), Orders)}.",
						$"The supplier furthest behind: {byVendor.First().VendorEn} — {PageSay.En(byVendor.Count(), "order", "orders")}.")));
			}

			if (c.PartlyDelivered > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"وصل بعضها ولم يكتمل: {PageSay.Ar(c.PartlyDelivered, Orders)} — هذه لا تظهر مكتملة ولا فارغة في قائمة الأوامر، لأن الحالة لا تتغيّر قبل اكتمال كل البنود.",
					$"Partly delivered: {PageSay.En(c.PartlyDelivered, "order", "orders")} — these look neither complete nor empty on the orders list, because the status does not move until every line is in.")));

			if (c.ReadyToInvoice > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"استُلمت ويمكن تحويلها لفاتورة مورّد: {PageSay.Ar(c.ReadyToInvoice, Orders)}.",
					$"Received and ready to become a supplier invoice: {PageSay.En(c.ReadyToInvoice, "order", "orders")}."), false));

			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"لا أمر شراء متأخّر، ولا بضاعة مستلمة بلا فاتورة.",
					"No order is past its date, and nothing received is missing its invoice."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					// A SENTENCE THAT OPENS WITH A ZERO READS AS A FAULT, NOT AS GOOD NEWS. The first
					// run said "0 orders are late, and 21 receipts have no supplier invoice" — the
					// reader's eye lands on the zero and has to work out that it means "none". Each
					// half is said only when it has something to say, and the half that is clear
					// says so in words.
					string.Join("، ", new[]
					{
						c.Late > 0 ? $"متأخّر عن موعده {PageSay.Ar(c.Late, Orders)}" : null,
						c.Uninvoiced > 0 ? $"بلا فاتورة مورّد {PageSay.Ar(c.Uninvoiced, Receipts)} بقيمة {M(board.UninvoicedValue)}" : null,
						c.Late + c.Uninvoiced == 0
							? $"المشتريات منضبطة: لا أمر متأخّر ولا استلام بلا فاتورة. مفتوح {PageSay.Ar(c.Open, Orders)} بقيمة {M(board.OnOrderValue)} لم تصل بعد"
							: null,
					}.Where(x => x != null)) + ".",
					string.Join(", ", new[]
					{
						c.Late > 0 ? $"{PageSay.En(c.Late, "order is", "orders are")} past the delivery date" : null,
						c.Uninvoiced > 0 ? $"{PageSay.En(c.Uninvoiced, "receipt has", "receipts have")} no supplier invoice, worth {M(board.UninvoicedValue)}" : null,
						c.Late + c.Uninvoiced == 0
							? $"Purchasing is in order: nothing late and nothing received without an invoice. {PageSay.En(c.Open, "order is", "orders are")} open, worth {M(board.OnOrderValue)} still to arrive"
							: null,
					}.Where(x => x != null)) + "."),
				Figures = figures,
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "PurchaseOrders", "PurchaseOrderLines", "GoodsReceipts", "Vendors" },
					Authority = EntityRegistry.ScopeInventory + ":" + InventoryPageActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			bool asksAttention = Hits(said, AskVocabulary.NeedsAttention);
			bool asksOpen = Hits(said, AskVocabulary.PurchOpen);
			bool asksLate = Hits(said, AskVocabulary.PurchLate);
			bool asksUninvoiced = Hits(said, AskVocabulary.PurchUninvoiced);
			if (!(asksAttention || asksOpen || asksLate || asksUninvoiced)) return null;

			var today = DateTime.Today;
			var board = await Svc(_sp).BoardAsync(scope.CompanyId, today, ct);

			if (asksAttention && !(asksOpen || asksLate || asksUninvoiced))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء في المشتريات يستدعي تدخُّلًا الآن.", "Nothing in purchasing needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// ---- RECEIVED WITHOUT A BILL ---------------------------------------------------------------
			if (asksUninvoiced && !asksLate)
			{
				var rows = board.Uninvoiced.Take(25).Select(u => new PagePerson(
					Name: IsAr ? u.Vendor : u.VendorEn,
					Detail: string.Join(" · ", new[]
					{
						Doc(u.ReceiptNo),
						u.ReceiptDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
						M(u.TotalCost),
						u.PurchaseOrderId is int po ? (IsAr ? $"عن أمر #{po}" : $"against PO #{po}") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null, Initials: null,
					Url: "/Inventory/ReceiptDetails/" + u.Id.ToString(CultureInfo.InvariantCulture))).ToList();

				var facts = new List<string>();
				foreach (var g in board.Uninvoiced.GroupBy(u => u.VendorId).OrderByDescending(g => g.Sum(x => x.TotalCost)).Take(5))
					facts.Add(IsAr
						? $"{g.First().Vendor}: {PageSay.Ar(g.Count(), Receipts)} بقيمة {M(g.Sum(x => x.TotalCost))}."
						: $"{g.First().VendorEn}: {PageSay.En(g.Count(), "receipt", "receipts")} worth {M(g.Sum(x => x.TotalCost))}.");

				return new PageAnswer
				{
					Answered = true,
					Facts = facts,
					Spoken = board.Uninvoiced.Count == 0
						? AskText.Of("كل ما استُلم عليه فاتورة مورّد.", "Everything received carries a supplier invoice.")
						: AskText.Of($"مستلَم بلا فاتورة مورّد: {PageSay.Ar(board.Uninvoiced.Count, Receipts)} بقيمة {M(board.UninvoicedValue)}.",
							$"Received with no supplier invoice: {PageSay.En(board.Uninvoiced.Count, "receipt", "receipts")} worth {M(board.UninvoicedValue)}."),
					Notes = AskText.Of(
						"هذه بضاعة دخلت المخزن فعلًا ولم تُسجَّل عليها فاتورة مورّد — الالتزام قائم وغير مقيَّد في الدفاتر.",
						"These are goods actually in stock with no supplier invoice recorded — the liability exists and is not in the books."),
					People = rows,
				};
			}

			// ---- LATE, OR STILL COMING ------------------------------------------------------------------
			var open = board.Orders.Where(o => o.Open).ToList();
			var chosen = asksLate ? open.Where(o => o.Late(today)).ToList() : open;

			var people = chosen
				.OrderByDescending(o => o.DaysLate(today)).ThenByDescending(o => o.Id)
				.Take(25).Select(o => new PagePerson(
					Name: VendorLabel(o),
					Detail: string.Join(" · ", new[]
					{
						Doc(o.OrderNo),
						M(o.GrandTotal),
						o.AnyReceipt
							? (IsAr ? $"وصل {Q(o.ReceivedQty)} من {Q(o.OrderedQty)}" : $"{Q(o.ReceivedQty)} of {Q(o.OrderedQty)} in")
							: (IsAr ? "لم يصل منه شيء" : "nothing received"),
						o.ExpectedDate is DateTime d
							? (o.Late(today)
								? (IsAr ? $"تأخّر {PageSay.Ar(o.DaysLate(today), Days)}" : $"{PageSay.En(o.DaysLate(today), "day", "days")} late")
								: (IsAr ? $"الموعد {d:yyyy-MM-dd}" : $"due {d:yyyy-MM-dd}"))
							: (IsAr ? "بلا موعد تسليم" : "no delivery date"),
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null, Initials: null,
					Url: "/Inventory/PurchaseOrderDetails/" + o.Id.ToString(CultureInfo.InvariantCulture))).ToList();

			var f2 = new List<string>();
			int noDate = open.Count(o => o.ExpectedDate == null);
			if (asksLate && chosen.Count == 0 && open.Count > 0)
				f2.Add(IsAr ? $"لا شيء متأخّر، ومفتوح {PageSay.Ar(open.Count, Orders)}."
							: $"Nothing is late, and {PageSay.En(open.Count, "order is", "orders are")} open.");
			if (noDate > 0)
				f2.Add(IsAr
					? $"بلا موعد تسليم محدَّد: {PageSay.Ar(noDate, Orders)} — هذه لا يمكن أن تُحسب متأخّرة لأن لا موعد لها."
					: $"With no delivery date set: {PageSay.En(noDate, "order", "orders")} — these can never count as late, because there is no date to pass.");
			if (open.Count > 0)
				f2.Add(IsAr ? $"قيمة ما لم يصل بعد: {M(board.OnOrderValue)}."
							: $"Value still to arrive: {M(board.OnOrderValue)}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = f2,
				Spoken = chosen.Count == 0
					? (asksLate
						? AskText.Of("لا أمر شراء تأخّر عن موعده.", "No purchase order is past its delivery date.")
						: AskText.Of("لا أمر شراء مفتوح.", "No purchase order is open."))
					: (asksLate
						? AskText.Of($"متأخّر عن موعد التسليم: {PageSay.Ar(chosen.Count, Orders)}.",
							$"{PageSay.En(chosen.Count, "order is", "orders are")} past the delivery date.")
						: AskText.Of($"مفتوح ولم يكتمل: {PageSay.Ar(chosen.Count, Orders)} بقيمة {M(board.OnOrderValue)} لم تصل بعد.",
							$"{PageSay.En(chosen.Count, "order is", "orders are")} open, worth {M(board.OnOrderValue)} still to arrive.")),
				Notes = AskText.Of(
					"«لم يكتمل» تُحسب من بنود الأمر لا من حالته: الحالة لا تصير «مستلَم» إلا باكتمال كل بند، فالأمر الواصل نصفه يبدو كالذي لم يصل منه شيء.",
					"\"Not complete\" is counted from the order's LINES, not its status: the status only reaches \"Received\" when every line is in, so a half-delivered order looks like one where nothing arrived."),
				People = people,
			};
		}

		private static bool Hits(HashSet<string> said, string concept) =>
			AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);

		internal static readonly PageSay.ArNoun Orders = new("لا أوامر", "أمر واحد", "أمران", "أوامر", "أمرًا");
		internal static readonly PageSay.ArNoun Receipts = new("لا استلامات", "استلام واحد", "استلامان", "استلامات", "استلامًا");
		internal static readonly PageSay.ArNoun Days = new("لا أيام", "يوم واحد", "يومان", "أيام", "يومًا");
	}
}
