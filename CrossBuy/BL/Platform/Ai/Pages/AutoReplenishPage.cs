using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE AUTO-REPLENISHMENT ASSISTANT — the scheduled buyer, read aloud.
	//
	// The screen answers two questions a buyer actually has: is the night job ON, and what would it
	// draft if it ran right now. The honest lead is the SUPPLIER baskets ready to draft — and, kept
	// separate, the items that have NO supplier history and therefore will NEVER be auto-ordered: a
	// job that silently ignores a third of the shortage is worse than one that says so. "Off" is the
	// loudest state of all, because a buyer who thinks it is running will stop watching the shelves.
	//
	// It reads the same computation the screen and the worker use (AutoReplenishService), so the three
	// never disagree, and it reads nothing else — no price list, no stock ledger of its own.
	// =================================================================================================
	public sealed class AutoReplenishPage : IPageAi
	{
		public const string PageKey = "inventory.autoreplenish";

		private readonly IAutoReplenishService _repl;
		public AutoReplenishPage(IAutoReplenishService repl) => _repl = repl;

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		public string Action => InventoryPageActions.Read;
		public AskText Title => AskText.Of("التعبئة التلقائية", "Auto-replenishment");
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Inventory", "AutoReplenish");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		// Its OWN subject — "is the night buyer on, what would it draft". Not StockLow (the inventory
		// board's "what is low") nor StockPending (approvals), both of which it would have stolen.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.AutoReplenish };

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.##", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var cfg = await _repl.GetConfigAsync(scope.CompanyId, ct);
			var baskets = await _repl.PreviewAsync(scope.CompanyId, cfg.WarehouseId, ct);

			int readyBaskets = baskets.Count(b => b.Assigned);
			int readyLines = baskets.Where(b => b.Assigned).Sum(b => b.Lines.Count);
			int noVendorLines = baskets.Where(b => !b.Assigned).Sum(b => b.Lines.Count);
			decimal readyValue = baskets.Where(b => b.Assigned).Sum(b => b.Total);

			var figures = new List<PageFigure>
			{
				new("state", AskText.Of("الحالة", "State"),
					IsAr ? (cfg.Enabled ? "مُفعَّلة" : "متوقفة") : (cfg.Enabled ? "On" : "Off"), !cfg.Enabled),
				new("suppliers", AskText.Of("موردون جاهزون للطلب", "Suppliers ready to draft"), N(readyBaskets)),
				new("lines", AskText.Of("أصناف ستُطلب", "Items to be ordered"), N(readyLines)),
				new("value", AskText.Of("قيمة تقديرية", "Estimated value"), M(readyValue)),
				new("novendor", AskText.Of("أصناف بلا مورد (لن تُطلب)", "Items without a supplier (won't be ordered)"), N(noVendorLines), noVendorLines > 0),
			};

			var findings = new List<PageFinding>();
			if (!cfg.Enabled)
				findings.Add(new PageFinding(AskText.Of(
					"التعبئة التلقائية متوقفة — لن تُنشأ أوامر شراء دون ضغطة.",
					"Auto-replenishment is off — no purchase orders are drafted unless someone clicks.")));
			if (noVendorLines > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"{PageSay.Ar(noVendorLines, PageSay.Items)} تحت الحد بلا سجل مورد — لن يُطلب تلقائيًا حتى تختار له موردًا من الشراء المقترح.",
					$"{N(noVendorLines)} below-reorder item(s) have no supplier history — they won't be auto-ordered until you pick a supplier on suggested purchasing.")));
			if (cfg.Enabled && cfg.LastRunAt != null)
				findings.Add(new PageFinding(AskText.Of(
					$"آخر تشغيل: {cfg.LastRunAt.Value.ToLocalTime():yyyy-MM-dd HH:mm} — أُنشئ {PageSay.Ar(cfg.LastCreated, PageSay.PurchaseOrders)}",
					$"Last run: {cfg.LastRunAt.Value.ToLocalTime():yyyy-MM-dd HH:mm} — {N(cfg.LastCreated)} order(s) drafted"), false));

			AskText spoken;
			if (!cfg.Enabled)
				spoken = readyBaskets > 0
					? AskText.Of($"التعبئة التلقائية متوقفة، ولو فُعِّلت الآن لصاغت مبدئيًا {PageSay.Ar(readyBaskets, PageSay.PurchaseOrders)}.",
								 $"Auto-replenishment is off; if turned on now it would draft {N(readyBaskets)} purchase order(s).")
					: AskText.Of("التعبئة التلقائية متوقفة، ولا يوجد ما هو تحت الحد ليُطلب الآن.",
								 "Auto-replenishment is off, and nothing is below its level to order right now.");
			else
				spoken = readyBaskets > 0
					? AskText.Of($"مُفعَّلة: جاهزة لصياغة {PageSay.Ar(readyBaskets, PageSay.PurchaseOrders)} لـ{PageSay.Ar(readyLines, PageSay.Items)} بقيمة {M(readyValue)} تقريبًا.",
								 $"On: ready to draft {N(readyBaskets)} order(s) for {N(readyLines)} item(s), about {M(readyValue)}.")
					: AskText.Of("مُفعَّلة، ولا يوجد تحت الحد ما يستدعي أمر شراء الآن.",
								 "On, and nothing is below its level to need an order right now.");

			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
