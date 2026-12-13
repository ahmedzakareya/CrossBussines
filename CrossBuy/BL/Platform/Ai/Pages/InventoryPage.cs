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
	// THE STORE — the first screen outside the hospital to get an assistant, and the first one where
	// the questions are not about people at all.
	//
	// WHAT THIS SCREEN IS FOR. The inventory dashboard counts items, categories, warehouses, units and
	// total value. Every one of those is a fact about the CATALOGUE, and a storekeeper standing in a
	// warehouse has none of those questions. They have three:
	//   · WHAT HAS RUN OUT, or dropped under the level somebody set for it.
	//   · WHAT IS ABOUT TO EXPIRE, or already has and is still on a shelf.
	//   · WHAT IS WAITING ON SOMEBODY'S SIGNATURE.
	// Not one of them was answerable without opening the balances list and reading it.
	//
	// "LOW" AND "UNMEASURED" ARE NOT THE SAME THING, and this is the trap the reorder-advice screen
	// already found on this installation: ReorderPoint is null in nearly every settings row. An item
	// with no level set is not below its level — it has no level, and counting it as low would make
	// the headline figure mean "items nobody has configured yet". So a row with no level is counted
	// separately and said out loud, because the honest answer to "what is low" is sometimes "I cannot
	// tell you, because 47 of 49 items have no level set."
	//
	// VALUE IS COST, NOT PRICE. StockBalance.TotalValue is what the goods cost, at the costing method
	// the item carries. An owner asking what the store is worth usually means selling price, so the
	// answer says which one it gave rather than letting them assume the other.
	//
	// NOTHING HERE READS A PRICE LIST, A SUPPLIER OR A PURCHASE ORDER. The questions those answer are
	// real, and they belong to screens that have their own permission.
	// =================================================================================================
	public sealed class InventoryPage : IPageAi
	{
		public const string PageKey = "inventory.stock";

		private readonly IServiceProvider _sp;

		public InventoryPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		/// Reading the store needs the module's own read, which is what every inventory list needs.
		public string Action => InventoryPageActions.Read;
		public AskText Title => AskText.Of("المخزون", "Inventory");

		/// Where somebody opens this screen from, said as the menu says it.
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Inventory", "StockBalances");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.StockExpiry, AskVocabulary.StockLow, AskVocabulary.StockPending, AskVocabulary.StockValue };

		internal static InventoryBoardService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<InventoryBoardService>(sp);

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);

		internal static string ItemLabel(InvStockRow r) => IsAr ? r.Name : r.NameEn;
		internal static string WhLabel(InvStockRow r) => IsAr ? r.Warehouse : r.WarehouseEn;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var now = DateTime.UtcNow;
			var svc = Svc(_sp);
			var board = await svc.BoardAsync(scope.CompanyId, now, ct);
			// COUNTED FROM EVERY ROW, not from the clipped list the board carries. See CountsAsync.
			var (outOfStock, low, unmeasured) = await svc.CountsAsync(scope.CompanyId, ct);

			int expired = board.Expiry.Count(e => e.Expired);
			int nearly = board.Expiry.Count(e => !e.Expired);

			var figures = new List<PageFigure>
			{
				new("out", AskText.Of("أصناف نفدت", "Items out of stock"), N(outOfStock), outOfStock > 0),
				new("low", AskText.Of("تحت حد الطلب", "Below the reorder level"), N(low), low > 0),
				new("expired", AskText.Of("منتهية الصلاحية على الرف", "Expired and still on the shelf"), N(expired), expired > 0),
				new("near", AskText.Of($"تنتهي خلال {PageSay.Ar(board.NearDays, PageSay.Days)}", $"Expiring within {N(board.NearDays)} days"), N(nearly), nearly > 0),
				new("pending", AskText.Of("تنتظر الاعتماد", "Waiting for approval"), N(board.Pending.Count), board.Pending.Count > 0),
				new("value", AskText.Of("قيمة المخزون بالتكلفة", "Stock value at cost"), M(board.TotalValue)),
				new("items", AskText.Of("أصناف فعّالة", "Active items"), N(board.ItemCount)),
			};

			var findings = new List<PageFinding>();

			// EXPIRY LEADS WHEN IT HAS ALREADY HAPPENED — a carton past its date on a shelf is
			// something somebody can still pick, which is a different class of problem from running low.
			if (expired > 0)
			{
				var worst = board.Expiry.Where(e => e.Expired).OrderBy(e => e.DaysLeft).First();
				findings.Add(new PageFinding(AskText.Of(
					$"منتهية الصلاحية وما زالت في المخزن: {PageSay.Ar(expired, Lines)} — أقدمها {worst.Name} (تشغيلة {ArabicText.Isolate(worst.BatchNo)}) منذ {PageSay.Ar(-worst.DaysLeft, Days)}.",
					$"Expired and still in the store: {PageSay.En(expired, "line", "lines")} — the oldest is {worst.NameEn} (batch {worst.BatchNo}), {PageSay.En(-worst.DaysLeft, "day", "days")} ago.")));
			}
			if (outOfStock > 0)
			{
				var names = board.Rows.Where(r => r.Out).Take(3).Select(ItemLabel).ToList();
				findings.Add(new PageFinding(AskText.Of(
					$"نفد من المخزن: {PageSay.Ar(outOfStock, Lines)}" + (names.Count > 0 ? $" — منها {string.Join("، ", names)}." : "."),
					$"Out of stock: {PageSay.En(outOfStock, "line", "lines")}" + (names.Count > 0 ? $" — including {string.Join(", ", names)}." : "."))));
			}
			if (low > 0)
			{
				var worst = board.Rows.Where(r => r.Low).OrderByDescending(r => r.Short ?? 0).FirstOrDefault();
				findings.Add(new PageFinding(AskText.Of(
					$"تحت حد الطلب: {PageSay.Ar(low, Lines)}"
						+ (worst != null ? $" — أشدّها نقصًا {ItemLabel(worst)} في {WhLabel(worst)} بفارق {Q(worst.Short ?? 0)}." : "."),
					$"Below the reorder level: {PageSay.En(low, "line", "lines")}"
						+ (worst != null ? $" — the shortest is {worst.NameEn} in {worst.WarehouseEn}, by {Q(worst.Short ?? 0)}." : "."))));
			}
			// WHAT THE EXPIRY FIGURES DO NOT COVER, said beside them rather than in a footnote.
			// An item that is not tracked for expiry can never appear as expired however old it is,
			// so on a catalogue where most items are untracked the figure above is a FLOOR and not
			// a count. Stated whenever there is anything to state, including when the expiry
			// figures are zero — "nothing expired" is the most misleading version of all when
			// almost nothing is being watched.
			if (board.ItemCount > 0 && board.ExpiryTracked < board.ItemCount)
				findings.Add(new PageFinding(AskText.Of(
					$"تُتابَع الصلاحية على {PageSay.Ar(board.ExpiryTracked, PageSay.Items)} من {N(board.ItemCount)} فقط — ما عداها لا يمكن أن يظهر منتهيًا مهما طال، فأرقام الصلاحية أعلاه حدّ أدنى لا حصر.",
					$"Expiry is tracked on {N(board.ExpiryTracked)} of {N(board.ItemCount)} items — the rest can never show as expired however old they get, so the expiry figures above are a floor, not a count."),
					expired > 0 || board.ExpiryTracked * 2 < board.ItemCount));

			if (nearly > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تنتهي صلاحيتها خلال {PageSay.Ar(board.NearDays, PageSay.Days)}: {PageSay.Ar(nearly, Lines)} — تُصرف أولًا.",
					$"Expiring within {N(board.NearDays)} days: {PageSay.En(nearly, "line", "lines")} — issue these first.")));

			// THE HONEST CAVEAT, and it is a finding rather than a footnote because it changes what
			// the "low" figure above MEANS. On this installation most settings rows have no level.
			if (unmeasured > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"بلا حد طلب محدَّد: {PageSay.Ar(unmeasured, Lines)} — هذه لا تدخل في رقم «تحت حد الطلب» لأن لا حدّ لها يُقارن به.",
					$"With no reorder level set: {PageSay.En(unmeasured, "line", "lines")} — these are not in the figure above, because there is no level to compare them against."),
					unmeasured > low));

			if (board.Pending.Count > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"تنتظر اعتمادًا: {PageSay.Ar(board.Pending.Count, Docs)} بقيمة {M(board.Pending.Sum(p => p.Amount))}.",
					$"Waiting for approval: {PageSay.En(board.Pending.Count, "document", "documents")} worth {M(board.Pending.Sum(p => p.Amount))}.")));

			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"المخزن منضبط: لا صنف نفد، ولا صنف تحت حدّه، ولا صلاحية قاربت.",
					"The store is in order: nothing out, nothing below its level, nothing near expiry."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					outOfStock + low == 0
						? $"لا صنف نفد ولا صنف تحت حدّه. قيمة المخزون بالتكلفة {M(board.TotalValue)}."
						: $"نفد {PageSay.Ar(outOfStock, Lines)} وتحت الحد {PageSay.Ar(low, Lines)}. قيمة المخزون بالتكلفة {M(board.TotalValue)}.",
					outOfStock + low == 0
						? $"Nothing is out and nothing is below its level. Stock value at cost is {M(board.TotalValue)}."
						: $"{PageSay.En(outOfStock, "line", "lines")} out of stock and {PageSay.En(low, "line", "lines")} below level. Stock value at cost is {M(board.TotalValue)}."),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "StockBalances", "ItemWarehouseSettings", "StockMovements", "StockBatches", "InventoryApprovals" },
					Authority = EntityRegistry.ScopeInventory + ":" + InventoryPageActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			if (said.Count == 0) return null;

			bool asksAttention = Hits(said, AskVocabulary.NeedsAttention);
			bool asksLow = Hits(said, AskVocabulary.StockLow);
			bool asksExpiry = Hits(said, AskVocabulary.StockExpiry);
			bool asksValue = Hits(said, AskVocabulary.StockValue);
			bool asksPending = Hits(said, AskVocabulary.StockPending);
			if (!(asksAttention || asksLow || asksExpiry || asksValue || asksPending)) return null;

			var now = DateTime.UtcNow;
			var svc = Svc(_sp);
			var board = await svc.BoardAsync(scope.CompanyId, now, ct);

			if (asksAttention && !(asksLow || asksExpiry || asksValue || asksPending))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء في المخزن يستدعي تدخُّلًا الآن.", "Nothing in the store needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			// ---- WHAT THE STORE IS WORTH -------------------------------------------------------------
			// Broken down by warehouse, because "the store" is rarely one building and a single
			// total answers a question nobody can act on.
			if (asksValue && !asksLow && !asksExpiry)
			{
				var byWh = board.Rows.GroupBy(r => r.WarehouseId)
					.Select(g => new { Id = g.Key, Name = IsAr ? g.First().Warehouse : g.First().WarehouseEn, Value = g.Sum(x => x.Value) })
					.OrderByDescending(x => x.Value).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"قيمة المخزون بالتكلفة {M(board.TotalValue)}.",
						$"Stock value at cost is {M(board.TotalValue)}."),
					Notes = AskText.Of(
						"بالتكلفة لا بسعر البيع — هذه ما دفعته البضاعة، بطريقة التكلفة المسجَّلة لكل صنف.",
						"At cost, not at selling price — this is what the goods cost, at each item's recorded costing method."),
					Facts = byWh.Take(12).Select(x => IsAr ? $"{x.Name}: {M(x.Value)}" : $"{x.Name}: {M(x.Value)}").ToList(),
					People = byWh.Take(25).Select(x => new PagePerson(
						Name: x.Name, Detail: M(x.Value), Photo: null, Initials: null,
						Url: "/Inventory/StockBalances?warehouseId=" + x.Id.ToString(CultureInfo.InvariantCulture))).ToList(),
				};
			}

			// ---- WAITING ON A DECISION ---------------------------------------------------------------
			if (asksPending && !asksLow && !asksExpiry)
			{
				var rows = board.Pending.Take(25).Select(p => new PagePerson(
					Name: DocTypeText(p.DocType),
					Detail: M(p.Amount) + (p.RequestedAt is DateTime t ? " · " + t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : ""),
					Photo: null, Initials: null,
					Url: "/Inventory/Approvals")).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = board.Pending.Count == 0
						? AskText.Of("لا مستند ينتظر اعتمادًا.", "No document is waiting for approval.")
						: AskText.Of($"ينتظر الاعتماد: {PageSay.Ar(board.Pending.Count, Docs)} بقيمة {M(board.Pending.Sum(p => p.Amount))}.",
							$"Waiting for approval: {PageSay.En(board.Pending.Count, "document", "documents")} worth {M(board.Pending.Sum(p => p.Amount))}."),
					Notes = board.ApprovalThreshold > 0
						? AskText.Of($"حدّ الاعتماد الحالي {M(board.ApprovalThreshold)} — ما تجاوزه يذهب للاعتماد بدل أن يُرحَّل.",
							$"The approval limit is {M(board.ApprovalThreshold)} — anything above it goes for approval instead of posting.")
						: AskText.Of("لا حدّ اعتماد مضبوط لهذه الشركة، فلا شيء يُحوَّل للاعتماد تلقائيًا.",
							"No approval limit is set for this company, so nothing is routed for approval automatically."),
					People = rows,
				};
			}

			// ---- WHAT IS ABOUT TO EXPIRE --------------------------------------------------------------
			if (asksExpiry && !asksLow)
			{
				var rows = board.Expiry.Take(25).Select(e => new PagePerson(
					Name: IsAr ? e.Name : e.NameEn,
					Detail: string.Join(" · ", new[]
					{
						e.Code,
						IsAr ? $"تشغيلة {ArabicText.Isolate(e.BatchNo)}" : $"batch {e.BatchNo}",
						IsAr ? e.Warehouse : e.WarehouseEn,
						Q(e.Qty),
						e.Expired
							? (IsAr ? $"منتهية منذ {PageSay.Ar(-e.DaysLeft, Days)}" : $"expired {PageSay.En(-e.DaysLeft, "day", "days")} ago")
							: (IsAr ? $"تبقّى {PageSay.Ar(e.DaysLeft, Days)}" : $"{PageSay.En(e.DaysLeft, "day", "days")} left"),
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: null, Initials: null,
					Url: "/Inventory/StockMovements?itemId=" + e.ItemId.ToString(CultureInfo.InvariantCulture))).ToList();

				int expired = board.Expiry.Count(e => e.Expired);
				var facts = new List<string>();
				if (expired > 0) facts.Add(IsAr
					? $"منتهية بالفعل: {PageSay.Ar(expired, Lines)} — تُسحب من الرف."
					: $"Already expired: {PageSay.En(expired, "line", "lines")} — pull them off the shelf.");
				if (board.Expiry.Count - expired > 0) facts.Add(IsAr
					? $"تنتهي خلال {PageSay.Ar(board.NearDays, PageSay.Days)}: {PageSay.Ar(board.Expiry.Count - expired, Lines)}."
					: $"Expiring within {N(board.NearDays)} days: {PageSay.En(board.Expiry.Count - expired, "line", "lines")}.");

				return new PageAnswer
				{
					Answered = true,
					Facts = facts,
					Spoken = board.Expiry.Count == 0
						? AskText.Of($"لا تشغيلة تنتهي صلاحيتها خلال {PageSay.Ar(board.NearDays, PageSay.Days)}، ولا منتهية في المخزن.",
							$"No batch expires within {N(board.NearDays)} days, and nothing expired is in the store.")
						: AskText.Of($"صلاحيات تحتاج نظرة: {PageSay.Ar(board.Expiry.Count, Lines)}.",
							$"{PageSay.En(board.Expiry.Count, "line needs", "lines need")} a look on expiry."),
					Notes = AskText.Of(
						$"تُحسب على ما تبقّى فعلًا من كل تشغيلة، لا على ما ورد منها — وتغطي {PageSay.Ar(board.NearDays, PageSay.Days)} قادمة. والصلاحية مُتابَعة على {PageSay.Ar(board.ExpiryTracked, PageSay.Items)} من {N(board.ItemCount)} فقط، فما عداها لا يظهر هنا أبدًا.",
						$"Counted on what is actually LEFT of each batch, not on what arrived — and covering the next {N(board.NearDays)} days. Expiry is tracked on only {N(board.ExpiryTracked)} of {N(board.ItemCount)} items, so the rest never appear here at all."),
					People = rows,
				};
			}

			// ---- WHAT HAS RUN LOW OR RUN OUT ----------------------------------------------------------
			var (outOfStock, low, unmeasured) = await svc.CountsAsync(scope.CompanyId, ct);
			var short_ = board.Rows.Where(r => r.Out || r.Low).Take(25).Select(r => new PagePerson(
				Name: ItemLabel(r),
				Detail: string.Join(" · ", new[]
				{
					r.Code,
					WhLabel(r),
					r.Out ? (IsAr ? "نفد" : "out of stock") : (IsAr ? $"المتاح {Q(r.OnHand)}" : $"{Q(r.OnHand)} on hand"),
					r.Reorder is decimal lvl ? (IsAr ? $"الحد {Q(lvl)}" : $"level {Q(lvl)}") : null,
					r.Short is decimal sh ? (IsAr ? $"ينقص {Q(sh)}" : $"short by {Q(sh)}") : null,
				}.Where(x => !string.IsNullOrWhiteSpace(x))),
				Photo: null, Initials: null,
				Url: "/Inventory/StockBalances?warehouseId=" + r.WarehouseId.ToString(CultureInfo.InvariantCulture))).ToList();

			var lowFacts = new List<string>();
			if (outOfStock > 0) lowFacts.Add(IsAr ? $"نفد تمامًا: {PageSay.Ar(outOfStock, Lines)}." : $"Completely out: {PageSay.En(outOfStock, "line", "lines")}.");
			if (low > 0) lowFacts.Add(IsAr ? $"تحت حد الطلب: {PageSay.Ar(low, Lines)}." : $"Below the reorder level: {PageSay.En(low, "line", "lines")}.");
			// THE CAVEAT TRAVELS WITH THE NUMBER. See the file header.
			if (unmeasured > 0) lowFacts.Add(IsAr
				? $"بلا حد طلب محدَّد: {PageSay.Ar(unmeasured, Lines)} — خارج الرقم أعلاه."
				: $"No reorder level set: {PageSay.En(unmeasured, "line", "lines")} — outside the figure above.");

			return new PageAnswer
			{
				Answered = true,
				Facts = lowFacts,
				Spoken = outOfStock + low == 0
					? AskText.Of("لا صنف نفد ولا صنف تحت حدّه.", "Nothing is out and nothing is below its level.")
					: AskText.Of($"نفد {PageSay.Ar(outOfStock, Lines)} وتحت الحد {PageSay.Ar(low, Lines)}.",
						$"{PageSay.En(outOfStock, "line", "lines")} out of stock, {PageSay.En(low, "line", "lines")} below level."),
				Notes = AskText.Of(
					"الصنف الذي لا حدّ طلب له ليس «تحت الحد» — لا حدّ له يُقارن به، وعدّه معها يجعل الرقم بلا معنى.",
					"An item with no reorder level is not \"below level\" — there is no level to compare it against, and counting it would make the figure meaningless."),
				People = short_,
			};
		}

		private static bool Hits(HashSet<string> said, string concept) =>
			AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);

		internal static string DocTypeText(string t) => (IsAr, t) switch
		{
			(true, "StockTransfer") => "تحويل مخزني",
			(false, "StockTransfer") => "Stock transfer",
			(true, "StockCount") => "جرد",
			(false, "StockCount") => "Stock count",
			(true, "WriteOff") => "إهلاك",
			(false, "WriteOff") => "Write-off",
			_ => t,
		};

		internal static readonly PageSay.ArNoun Lines = new("لا أصناف", "صنف واحد", "صنفان", "أصناف", "صنفًا");
		internal static readonly PageSay.ArNoun Days = new("لا أيام", "يوم واحد", "يومان", "أيام", "يومًا");
		internal static readonly PageSay.ArNoun Docs = new("لا مستندات", "مستند واحد", "مستندان", "مستندات", "مستندًا");
	}

	/// <summary>The inventory module's action names, as InvPermAttribute spells them.</summary>
	/// <remarks>
	/// Written down once here rather than as loose strings in each act. The module's own attribute
	/// documents them as "read | doc | purchase | manage" and InventoryAccessService checks exactly
	/// those four; a typo in one of them would not fail to compile, it would quietly fail the gate.
	/// </remarks>
	public static class InventoryPageActions
	{
		public const string Read = "read";
		public const string Doc = "doc";
		public const string Purchase = "purchase";
		public const string Manage = "manage";
	}
}
