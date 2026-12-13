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
	// SELLING — the other half of the same sentence.
	//
	// The purchasing assistant found goods received with no supplier invoice: a liability sitting
	// outside the books. This screen asks the mirror question, and the mirror is worse for the
	// company that owns it:
	//
	//     WHAT LEFT THE WAREHOUSE AND WAS NEVER BILLED.
	//
	// An unpaid invoice is at least a debt — it has a number, it ages, somebody chases it. An
	// UNBILLED DELIVERY is none of those things. The customer has the goods, the company has no
	// money and no receivable, and nothing in the system will ever raise its hand about it. It does
	// not age into a debt; it ages into nothing.
	//
	// THE THREE QUESTIONS, and the orders list answers none of them:
	//   · WHAT IS STILL TO SHIP, and what that is worth.
	//   · WHO HAS BEEN KEPT WAITING past a date we promised them.
	//   · WHAT WENT OUT WITHOUT A BILL.
	//
	// HALF-SHIPPED IS NOT A STATUS, same trap as the buying side: SalesOrder.Status only reaches
	// "Closed" on conversion, so an order with nine of ten cartons gone looks exactly like one
	// where nothing has shipped. The lines' DeliveredQty separates them.
	//
	// NOT HERE: WHO OWES US MONEY. That is the receivables ledger — a different permission, a
	// different screen, and a question about invoices rather than about orders. This page stops at
	// the invoice being raised.
	// =================================================================================================
	public sealed class SellingPage : IPageAi
	{
		public const string PageKey = "inventory.selling";

		private readonly IServiceProvider _sp;
		public SellingPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		public string Action => InventoryPageActions.Read;
		public AskText Title => AskText.Of("المبيعات", "Selling");

		/// Where somebody opens this screen from, said as the menu says it.
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Inventory", "SalesOrders");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects =>
			new[] { AskVocabulary.SellOpen, AskVocabulary.SellLate, AskVocabulary.SellUnbilled };

		internal static SellingBoardService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<SellingBoardService>(sp);

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);
		private static string Doc(string s) => IsAr ? ArabicText.Isolate(s) : s;

		internal static string CustomerLabel(SellOrderRow r) => IsAr ? r.Customer : r.CustomerEn;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var today = DateTime.Today;
			var board = await Svc(_sp).BoardAsync(scope.CompanyId, today, ct);
			var c = board.Counts;
			var open = board.Orders.Where(o => o.Open).ToList();
			var late = open.Where(o => o.Late(today)).ToList();

			var figures = new List<PageFigure>
			{
				new("unbilled", AskText.Of("تسليمات بلا فاتورة بيع", "Deliveries with no sales invoice"), N(c.Uninvoiced), c.Uninvoiced > 0),
				new("unbilledValue", AskText.Of("قيمتها", "Their value"), M(board.UninvoicedValue), board.UninvoicedValue > 0),
				new("late", AskText.Of("أوامر تأخّر شحنها", "Orders past their promised date"), N(c.Late), c.Late > 0),
				new("open", AskText.Of("أوامر لم تُشحن بالكامل", "Orders not fully shipped"), N(c.Open), c.Open > 0),
				new("openValue", AskText.Of("قيمة ما لم يُشحن بعد", "Value still to ship"), M(board.OpenValue)),
				new("partial", AskText.Of("شُحن بعضها فقط", "Partly shipped"), N(c.PartlyDelivered), c.PartlyDelivered > 0),
				new("customers", AskText.Of("عملاء مسجّلون", "Customers on file"), N(board.CustomerCount)),
			};

			var findings = new List<PageFinding>();

			// THE UNBILLED DELIVERIES LEAD, and the wording says why they are not merely untidy.
			if (c.Uninvoiced > 0 && board.Uninvoiced.Count > 0)
			{
				var oldest = board.Uninvoiced.OrderBy(u => u.DeliveryDate).First();
				int days = Math.Max(0, (int)(today - oldest.DeliveryDate.Date).TotalDays);
				findings.Add(new PageFinding(AskText.Of(
					$"بضاعة خرجت للعميل بلا فاتورة بيع: {PageSay.Ar(c.Uninvoiced, Deliveries)} بقيمة {M(board.UninvoicedValue)} — أقدمها {Doc(oldest.DeliveryNo)} منذ {PageSay.Ar(days, Days)}. لا يوجد مدين يُطالَب بها.",
					$"Goods delivered to a customer with no sales invoice: {PageSay.En(c.Uninvoiced, "delivery", "deliveries")} worth {M(board.UninvoicedValue)} — the oldest is {oldest.DeliveryNo}, {PageSay.En(days, "day", "days")} ago. There is no receivable to chase.")));
			}

			if (c.Late > 0 && late.Count > 0)
			{
				var worst = late.OrderByDescending(o => o.DaysLate(today)).First();
				findings.Add(new PageFinding(AskText.Of(
					$"تجاوز موعد الشحن الموعود: {PageSay.Ar(c.Late, Orders)} — أطولها {Doc(worst.OrderNo)} لـ{worst.Customer} منذ {PageSay.Ar(worst.DaysLate(today), Days)}.",
					$"Past the promised shipping date: {PageSay.En(c.Late, "order", "orders")} — the worst is {worst.OrderNo} for {worst.CustomerEn}, {PageSay.En(worst.DaysLate(today), "day", "days")} late.")));
			}

			if (c.PartlyDelivered > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"شُحن بعضها ولم يكتمل: {PageSay.Ar(c.PartlyDelivered, Orders)} — لا تظهر مكتملة ولا فارغة في القائمة، لأن الحالة لا تتغيّر قبل الفوترة.",
					$"Partly shipped: {PageSay.En(c.PartlyDelivered, "order", "orders")} — neither complete nor empty on the list, because the status does not move until invoicing.")));

			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"المبيعات منضبطة: لا أمر تأخّر شحنه، ولا تسليم بلا فاتورة.",
					"Selling is in order: nothing shipped late and nothing delivered without a bill."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					string.Join("، ", new[]
					{
						c.Uninvoiced > 0 ? $"خرج بلا فاتورة {PageSay.Ar(c.Uninvoiced, Deliveries)} بقيمة {M(board.UninvoicedValue)}" : null,
						c.Late > 0 ? $"وتأخّر شحن {PageSay.Ar(c.Late, Orders)}" : null,
						c.Uninvoiced + c.Late == 0
							? $"المبيعات منضبطة. مفتوح {PageSay.Ar(c.Open, Orders)} بقيمة {M(board.OpenValue)} لم تُشحن بعد"
							: null,
					}.Where(x => x != null)) + ".",
					string.Join(", ", new[]
					{
						c.Uninvoiced > 0 ? $"{PageSay.En(c.Uninvoiced, "delivery", "deliveries")} went out unbilled, worth {M(board.UninvoicedValue)}" : null,
						c.Late > 0 ? $"{PageSay.En(c.Late, "order is", "orders are")} past the promised date" : null,
						c.Uninvoiced + c.Late == 0
							? $"Selling is in order. {PageSay.En(c.Open, "order is", "orders are")} open, worth {M(board.OpenValue)} still to ship"
							: null,
					}.Where(x => x != null)) + "."),
				Figures = figures,
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "SalesOrders", "SalesOrderLines", "DeliveryNotes", "Customers" },
					Authority = EntityRegistry.ScopeInventory + ":" + InventoryPageActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			bool asksAttention = Hits(said, AskVocabulary.NeedsAttention);
			bool asksOpen = Hits(said, AskVocabulary.SellOpen);
			bool asksLate = Hits(said, AskVocabulary.SellLate);
			bool asksUnbilled = Hits(said, AskVocabulary.SellUnbilled);
			if (!(asksAttention || asksOpen || asksLate || asksUnbilled)) return null;

			var today = DateTime.Today;
			var board = await Svc(_sp).BoardAsync(scope.CompanyId, today, ct);
			var c = board.Counts;

			if (asksAttention && !(asksOpen || asksLate || asksUnbilled))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء في المبيعات يستدعي تدخُّلًا الآن.", "Nothing in selling needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// ---- OUT OF THE DOOR, NEVER BILLED ---------------------------------------------------------
			if (asksUnbilled && !asksLate)
			{
				var rows = board.Uninvoiced.Take(25).Select(u => new PagePerson(
					Name: IsAr ? u.Customer : u.CustomerEn,
					Detail: string.Join(" · ", new[]
					{
						Doc(u.DeliveryNo),
						u.DeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
						M(u.TotalCost),
						u.SalesOrderId is int so ? (IsAr ? $"عن أمر #{so}" : $"against SO #{so}") : null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null, Initials: null,
					Url: "/Inventory/Deliveries")).ToList();

				var facts = new List<string>();
				foreach (var g in board.Uninvoiced.GroupBy(u => u.CustomerId).OrderByDescending(g => g.Sum(x => x.TotalCost)).Take(5))
					facts.Add(IsAr
						? $"{g.First().Customer}: {PageSay.Ar(g.Count(), Deliveries)} بقيمة {M(g.Sum(x => x.TotalCost))}."
						: $"{g.First().CustomerEn}: {PageSay.En(g.Count(), "delivery", "deliveries")} worth {M(g.Sum(x => x.TotalCost))}.");

				return new PageAnswer
				{
					Answered = true,
					Facts = facts,
					Spoken = c.Uninvoiced == 0
						? AskText.Of("كل ما خرج للعملاء عليه فاتورة بيع.", "Everything delivered carries a sales invoice.")
						: AskText.Of($"خرج بلا فاتورة بيع: {PageSay.Ar(c.Uninvoiced, Deliveries)} بقيمة {M(board.UninvoicedValue)}.",
							$"Delivered with no sales invoice: {PageSay.En(c.Uninvoiced, "delivery", "deliveries")} worth {M(board.UninvoicedValue)}."),
					Notes = AskText.Of(
						"هذه بضاعة عند العميل بالفعل بلا فاتورة — لا مدين عليها ولا شيء في النظام سيطالب بها.",
						"These are goods already with the customer and unbilled — no receivable exists, and nothing in the system will ever ask for the money."),
					People = rows,
				};
			}

			// ---- LATE, OR STILL TO SHIP ------------------------------------------------------------------
			var open = board.Orders.Where(o => o.Open).ToList();
			var chosen = asksLate ? open.Where(o => o.Late(today)).ToList() : open;

			var people = chosen
				.OrderByDescending(o => o.DaysLate(today)).ThenByDescending(o => o.Id)
				.Take(25).Select(o => new PagePerson(
					Name: CustomerLabel(o),
					Detail: string.Join(" · ", new[]
					{
						Doc(o.OrderNo),
						M(o.GrandTotal),
						o.AnyDelivery
							? (IsAr ? $"خرج {Q(o.DeliveredQty)} من {Q(o.OrderedQty)}" : $"{Q(o.DeliveredQty)} of {Q(o.OrderedQty)} shipped")
							: (IsAr ? "لم يخرج منه شيء" : "nothing shipped"),
						o.ExpectedDate is DateTime d
							? (o.Late(today)
								? (IsAr ? $"تأخّر {PageSay.Ar(o.DaysLate(today), Days)}" : $"{PageSay.En(o.DaysLate(today), "day", "days")} late")
								: (IsAr ? $"الموعد {d:yyyy-MM-dd}" : $"due {d:yyyy-MM-dd}"))
							: (IsAr ? "بلا موعد شحن" : "no promised date"),
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null, Initials: null,
					Url: "/Inventory/SalesOrderDetails/" + o.Id.ToString(CultureInfo.InvariantCulture))).ToList();

			var f2 = new List<string>();
			int noDate = open.Count(o => o.ExpectedDate == null);
			if (asksLate && chosen.Count == 0 && open.Count > 0)
				f2.Add(IsAr ? $"لا شيء متأخّر، ومفتوح {PageSay.Ar(open.Count, Orders)}."
							: $"Nothing is late, and {PageSay.En(open.Count, "order is", "orders are")} open.");
			if (noDate > 0)
				f2.Add(IsAr
					? $"بلا موعد شحن محدَّد: {PageSay.Ar(noDate, Orders)} — لا يمكن أن تُحسب متأخّرة لأن لا موعد وُعد به."
					: $"With no promised date: {PageSay.En(noDate, "order", "orders")} — they can never count as late, because no date was promised.");
			if (open.Count > 0)
				f2.Add(IsAr ? $"قيمة ما لم يُشحن بعد: {M(board.OpenValue)}."
							: $"Value still to ship: {M(board.OpenValue)}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = f2,
				Spoken = chosen.Count == 0
					? (asksLate
						? AskText.Of("لا أمر بيع تأخّر عن موعده.", "No sales order is past its promised date.")
						: AskText.Of("لا أمر بيع مفتوح.", "No sales order is open."))
					: (asksLate
						? AskText.Of($"متأخّر عن الموعد الموعود: {PageSay.Ar(chosen.Count, Orders)}.",
							$"{PageSay.En(chosen.Count, "order is", "orders are")} past the promised date.")
						: AskText.Of($"مفتوح ولم يُشحن بالكامل: {PageSay.Ar(chosen.Count, Orders)} بقيمة {M(board.OpenValue)}.",
							$"{PageSay.En(chosen.Count, "order is", "orders are")} open, worth {M(board.OpenValue)} still to ship.")),
				Notes = AskText.Of(
					"«لم يُشحن بالكامل» تُحسب من بنود الأمر لا من حالته: الحالة لا تتغيّر قبل الفوترة، فالأمر المشحون نصفه يبدو كالذي لم يخرج منه شيء.",
					"\"Not fully shipped\" is counted from the order's LINES, not its status: the status does not move until invoicing, so a half-shipped order looks like one where nothing went out."),
				People = people,
			};
		}

		private static bool Hits(HashSet<string> said, string concept) =>
			AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);

		internal static readonly PageSay.ArNoun Orders = new("لا أوامر", "أمر واحد", "أمران", "أوامر", "أمرًا");
		internal static readonly PageSay.ArNoun Deliveries = new("لا تسليمات", "تسليم واحد", "تسليمان", "تسليمات", "تسليمًا");
		internal static readonly PageSay.ArNoun Days = new("لا أيام", "يوم واحد", "يومان", "أيام", "يومًا");
	}
}
