using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE BULK PRICE SCREEN (/hyper/pricing/bulk), read aloud — and ONE item's price, said instead of typed.
	//
	//   · «عدّل سعر البن لـ 4 دينار»  → the item's sale price becomes 4.
	//   · "set the price of Arabic coffee to 4.5"
	//
	// Found by the agent evaluation set (gap.staff-09): asked for, and the assistant could only refuse.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM (HyperController.BulkPrice / ApplyBulkPrice).
	//   · Authority: POS `manage`, the [PosPerm("manage")] on ApplyBulkPrice — and the POS door's run gate.
	//   · Company: the screen prices the POS CATALOGUE company (PosCompanyOptions.CatalogCompanyId), not
	//     whichever company the person is signed in to. If the two differ the act refuses rather than
	//     re-pricing a catalogue the screen would not have shown.
	//   · Writer: IPosSetupService — PreviewBulkPriceChangeAsync for the plan, ApplyBulkPriceChangeAsync in
	//     "Set" mode, restricted to the one item, with the price the PLAN showed as the baseline. So the
	//     writer's own rules hold: an unpriced item is not given a price, a price under the margin floor
	//     is refused when the company's setting is Block, and a price that moved after the plan is left
	//     alone (stale) rather than overwritten.
	//
	// NARROWER THAN THE SCREEN, ON PURPOSE. One item, one new price. A percentage, a fixed increase or a
	// whole category stays on the screen, where every row of the preview is read before applying.
	//
	// NOTHING IS GUESSED. No price, no plan. An item is taken only when exactly one active item fits the
	// words; otherwise the person picks from the ones that do.
	// =================================================================================================
	public sealed class PosBulkPricePage : IPageAi
	{
		public const string PageKey = "pos.bulkprice";
		private readonly IServiceProvider _sp;
		public PosBulkPricePage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopePos;
		/// The POS door's read gate, [PosPerm("view")].
		public string Action => "view";
		public AskText Title => AskText.Of("تغيير سعر جماعي", "Bulk price change");
		public AskText Where => AskText.Of("الهايبر ← الأسعار ← تغيير سعر جماعي", "Hyper → Pricing → Bulk price change");
		public string Url => "/hyper/pricing/bulk";

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var co = _sp.GetRequiredService<IOptions<PosCompanyOptions>>().Value.CatalogCompanyId;
			var counts = await db.Items.AsNoTracking().Where(i => i.CompanyID == co && i.IsActive)
				.GroupBy(i => i.SalesPrice != null).Select(g => new { Priced = g.Key, N = g.Count() }).ToListAsync(ct);
			int priced = counts.Where(c => c.Priced).Sum(c => c.N), unpriced = counts.Where(c => !c.Priced).Sum(c => c.N);
			var mode = await db.InventorySettings.AsNoTracking().Where(s => s.CompanyID == co)
				.Select(s => s.MinMarginMode).FirstOrDefaultAsync(ct);
			mode = string.IsNullOrWhiteSpace(mode) ? "Off" : mode;
			var (modeAr, modeEn) = mode switch
			{
				"Block" => ("يمنع أي سعر تحت حدّ الهامش", "refuses any price under the margin floor"),
				"Warn" => ("ينبّه على السعر تحت حدّ الهامش ولا يمنعه", "warns on a price under the margin floor but allows it"),
				_ => ("لا يفحص الهامش", "does not check the margin"),
			};
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"أصناف نشطة لها سعر بيع: {N(priced)}، وبلا سعر: {N(unpriced)} (لا يُعطى صنف بلا سعر سعرًا من هنا). إعداد الشركة {modeAr}.",
					$"{N(priced)} active item(s) have a sale price and {N(unpriced)} have none (an unpriced item is not given a price here). The company setting {modeEn}."),
				Figures = new List<PageFigure>
				{
					new("priced", AskText.Of("أصناف لها سعر", "Priced items"), N(priced)),
					new("unpriced", AskText.Of("أصناف بلا سعر", "Unpriced items"), N(unpriced)),
					new("margin", AskText.Of("فحص الهامش", "Margin check"), mode),
				},
				Findings = new List<PageFinding>(),
			};
		}
	}

	// «عدّل سعر البن لـ 4 دينار»
	public sealed class PosItemPriceAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public PosItemPriceAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PosBulkPricePage.PageKey;
		/// Menu engineering is where a price is judged; it shares the POS door and its `manage` run gate.
		public IReadOnlyCollection<string> AlsoOn => new[] { MenuEngineeringPage.PageKey };
		public string Module => EntityRegistry.ScopePos;
		/// The [PosPerm("manage")] on ApplyBulkPrice.
		public string Action => "manage";
		public string Key => "pos.item.price";
		/// The old price is shown in the plan and in the result; the same act or screen sets it back.
		public PageUndo Undo => PageUndo.Reversible;
		public AskText Title => AskText.Of("تعديل سعر بيع صنف", "Change an item's sale price");
		public AskText Example => AskText.Of("عدّل سعر البن لـ 4 دينار", "Set the price of coffee to 4");

		/// <summary>EVERY PHRASE CARRIES THE WORD «سعر» / "price" WITH A VERB OF SETTING IT.</summary>
		/// <remarks>«كم سعر البن؟» is a question (refused by the instruction test); «زوّد سعر» is an increase,
		/// which is the screen's Amount mode and stays there — so no increase verb is a keyword.</remarks>
		public IReadOnlyList<PageField> Reads => PageSubject.ItemOnly;

		public IReadOnlyCollection<string> Keywords => new[]
		{
			"عدل سعر", "غير سعر", "خلي سعر", "اجعل سعر", "ثبت سعر", "سعر جديد", "حدث سعر",
			"set the price", "change the price", "update the price", "new price", "reprice",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("ابحث عن الصنف بالاسم أو الكود أو الباركود.", "Search the item by name, code or barcode."),
			AskText.Of("اختر «تثبيت على سعر» واكتب السعر الجديد، ثم «معاينة».", "Choose “Set to a price”, type the new price, then “Preview”."),
			AskText.Of("راجع المعاينة ثم اضغط «تنفيذ».", "Read the preview, then press “Apply”."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		private static readonly AskText FItem = AskText.Of("الصنف", "Item");
		private static readonly AskText FOld = AskText.Of("السعر الحالي", "Current price");
		private static readonly AskText FNew = AskText.Of("السعر الجديد", "New price");
		private static readonly AskText FMargin = AskText.Of("الهامش", "Margin");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		/// A pressed choice carries `_12` — the item id; the money acts' convention.
		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"(?<!_)_(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}
		private static readonly Regex TokenRx = new(@"_+\d+\b", RegexOptions.CultureInvariant);

		/// <summary>True when the sentence asks for a percentage — the screen's Percent mode, not a price.</summary>
		public static bool IsPercent(string? q)
		{
			var f = ArabicText.Fold(q ?? "").ToLowerInvariant();
			return f.Contains('%') || f.Contains('٪') || f.Contains("بالمئه") || f.Contains("بالميه") || f.Contains("في الميه")
				|| f.Contains("نسبه") || f.Contains("percent");
		}

		private static readonly HashSet<string> Filler = new(new[]
		{
			"سعر", "السعر", "price", "the", "of", "to", "a", "for", "item", "صنف", "الصنف", "جديد", "new", "يصبح", "ليصبح", "ليكون",
			"الى", "إلى", "لـ", "ل", "على", "ب", "بـ", "دينار", "جنيه", "ريال", "درهم", "kd", "kwd", "egp", "sar", "aed",
			"عدل", "غير", "خلي", "اجعل", "ثبت", "حدث", "set", "change", "update", "make", "reprice", "please", "لو", "سمحت", "من", "فضلك",
		}.SelectMany(w => ArabicLexicon.NameSafeStems(ArabicText.Fold(w).ToLowerInvariant())), StringComparer.Ordinal);

		/// <summary>The words that name the item. Exposed for the tests.</summary>
		/// <remarks>A CODE is read from the words as typed: folding turns «ZZ-001» into «zz 001», and the digits
		/// would then be dropped as money. A token that mixes digits with letters, or a Latin token with a dash
		/// («ZZ-CB-CFG» — no digit at all, seen live), is a code; a token of digits alone is the price.</remarks>
		public static List<string> ItemWords(string? question)
		{
			var words = new List<string>();
			foreach (var raw in TokenRx.Replace(question ?? "", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var t = raw.Trim('،', ',', '.', '؟', '?', '!', ':', '«', '»', '"', '(', ')');
				bool latinDash = t.Contains('-') && t.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9');
				if (latinDash || (t.Any(char.IsDigit) && t.Any(char.IsLetter) && !t.StartsWith("ل", StringComparison.Ordinal)))
				{ words.Add(t.ToLowerInvariant()); continue; }
				words.AddRange(ArabicText.Fold(t).ToLowerInvariant()
					.Split(new[] { ' ', '،', ',', '.', '؟', '?', '!', ':', '«', '»', '"' }, StringSplitOptions.RemoveEmptyEntries)
					.Select(w => w.Replace("ـ", ""))
					.Where(w => w.Length > 1 && !w.Any(char.IsDigit) && !Filler.Contains(ArabicLexicon.NameSafeStem(w))));
			}
			return words;
		}

		internal sealed record ItemRow(int Id, string Code, string Barcode, string Name, string? NameEn, decimal? Price)
		{
			public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn!;
		}

		/// <summary>Every word in the item's name — or its exact code or barcode.</summary>
		internal static List<ItemRow> Matching(IReadOnlyList<string> words, IReadOnlyList<ItemRow> items)
		{
			if (words.Count == 0) return new List<ItemRow>();
			var exact = items.Where(i => words.Any(w => string.Equals(w, i.Code, StringComparison.OrdinalIgnoreCase) || w == i.Barcode)).ToList();
			if (exact.Count > 0) return exact;
			var want = words.Select(ArabicLexicon.NameSafeStem).Where(s => s.Length > 0).ToList();
			return items.Where(i =>
			{
				var have = ArabicLexicon.NameSafeStems(ArabicText.Fold(i.Name + " " + i.NameEn).ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
				return want.All(have.Contains);
			}).ToList();
		}

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		private int CatalogCompany => _sp.GetRequiredService<IOptions<PosCompanyOptions>>().Value.CatalogCompanyId;

		private AskText? WrongCompany(AskScope scope) => scope.CompanyId == CatalogCompany ? null : AskText.Of(
			"شاشة الأسعار تسعّر كتالوج نقطة البيع لشركة غير الشركة التي دخلتَ بها؛ لن يُغيَّر سعر من هنا.",
			"The pricing screen prices the point-of-sale catalogue of a different company from the one you are signed in to; no price is changed from here.");

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			if (WrongCompany(scope) is AskText wrong) return Blocked(FItem, wrong);
			var q = question ?? "";

			if (IsPercent(q))
				return Blocked(FNew, AskText.Of("التغيير بنسبة مئوية يُعمل من شاشة التغيير الجماعي، حيث تُراجع المعاينة قبل التنفيذ. هنا يُثبَّت سعر صنف واحد فقط.",
					"A percentage change is made on the bulk price screen, where the preview is read before applying. Here one item is set to one price."));

			// ---- WHICH ITEM ----
			var db = _sp.GetRequiredService<CrossDbContext>();
			var items = await db.Items.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId && i.IsActive)
				.Select(i => new ItemRow(i.ID, i.ItemCode, i.Barcode, i.Name, i.NameEn, i.SalesPrice)).ToListAsync(ct);
			ItemRow? item = Pressed(q) is int pid ? items.FirstOrDefault(i => i.Id == pid) : null;
			if (item == null)
			{
				var words = ItemWords(q);
				var said = string.Join(' ', words);
				// The reading may only turn none or several into one — PageSubject.Narrow's rule.
				var hits = PageSubject.Narrow(Matching(words, items), (reading ?? PageReading.Nothing).Said(PageSubject.ItemKey),
					f => f, f => Matching(ItemWords(f), items));
				if (hits.Count == 0)
					return Blocked(FItem, words.Count == 0
						? AskText.Of("أي صنف؟ اذكر اسمه أو كوده في الجملة.", "Which item? Name it, or give its code, in the sentence.")
						: AskText.Of($"لا يوجد صنف نشط يطابق «{said}».", $"No active item matches “{said}”."));
				if (hits.Count > 1)
					return Blocked(FItem, AskText.Of($"أكثر من صنف يطابق «{said}». اختر:", $"More than one item matches “{said}”. Choose:"),
						hits.Take(12).Select(i => new PageChoice(i.Shown(IsAr), i.Code + (i.Price is decimal p ? " · " + Money(p) : ""), null,
							q.Trim() + " _" + i.Id.ToString(CultureInfo.InvariantCulture))).ToList());
				item = hits[0];
			}
			var keep = new List<PagePlanField> { new("item", FItem, item.Shown(IsAr) + " (" + item.Code + ")") };

			// The writer's own rule, said before anything is offered: an unpriced item is not given a price here.
			if (item.Price is not decimal old)
				return Blocked(FOld, AskText.Of("هذا الصنف بلا سعر بيع، وشاشة الأسعار لا تُعطي صنفًا بلا سعر سعرًا — يُسعَّر من بطاقة الصنف.",
					"This item has no sale price, and the pricing screen does not give an unpriced item a price — price it on the item card."), null, keep.ToArray());
			keep.Add(new PagePlanField("old", FOld, Money(old)));

			// ---- THE NEW PRICE ----
			if (BillingActionBase.AmountIn(TokenRx.Replace(q, " ")) is not decimal value)
				return Blocked(FNew, AskText.Of("كم السعر الجديد؟ اذكره في الجملة.", "What is the new price? Say it in the sentence."), null, keep.ToArray());
			if (CrossBuy.BL.PosSetupService.ValidateBulkChange("Set", value) is string bad)
				return Blocked(FNew, AskText.Of("سعر غير صالح.", bad), null, keep.ToArray());

			// THE WRITER'S PREVIEW — the same rounding and the same margin judgement the screen shows.
			var pos = _sp.GetRequiredService<IPosSetupService>();
			var row = (await pos.PreviewBulkPriceChangeAsync(scope.CompanyId, null, item.Code, "Set", value, null)).FirstOrDefault(r => r.ItemId == item.Id);
			if (row == null)
				return Blocked(FItem, AskText.Of("لم تعرض شاشة الأسعار هذا الصنف للتغيير.", "The pricing screen did not offer this item for a change."), null, keep.ToArray());
			keep.Add(new PagePlanField("new", FNew, Money(row.NewPrice)));
			if (row.OldPrice == row.NewPrice)
				return Blocked(FNew, AskText.Of($"سعر الصنف {Money(row.NewPrice)} بالفعل.", $"The item is already priced {Money(row.NewPrice)}."), null, keep.ToArray());
			if (row.Blocked)
				return Blocked(FMargin, AskText.Of($"السعر الجديد تحت حدّ الهامش ({Money(row.FloorFunctional)})، وإعداد الشركة يمنعه.",
					$"The new price is under the margin floor ({Money(row.FloorFunctional)}), and the company setting refuses it."), null, keep.ToArray());
			if (row.BelowFloor)
				keep.Add(new PagePlanField("margin", FMargin, IsAr ? $"تحت حدّ الهامش ({Money(row.FloorFunctional)}) — يُسمح به لأن الإعداد تنبيه فقط" : $"Under the margin floor ({Money(row.FloorFunctional)}) — allowed, the setting only warns"));
			else if (row.CostUnknown)
				keep.Add(new PagePlanField("margin", FMargin, IsAr ? "تكلفة الصنف غير معروفة؛ لم يُفحص الهامش" : "The item's cost is unknown; the margin was not checked"));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of($"سيُصبح سعر بيع «{item.Name}» {Money(row.NewPrice)} بدل {Money(old)}.",
					$"The sale price of “{DisplayName.Or(item.NameEn, item.Name)}” will become {Money(row.NewPrice)} instead of {Money(old)}."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["item"] = item.Id.ToString(CultureInfo.InvariantCulture),
					["code"] = item.Code,
					["name"] = item.Shown(IsAr),
					["old"] = old.ToString(CultureInfo.InvariantCulture),
					["value"] = value.ToString(CultureInfo.InvariantCulture),
					["new"] = row.NewPrice.ToString(CultureInfo.InvariantCulture),
				},
			};
		}

		/// AI-4: the price being set, in the company's currency (the company-level price list). No approval workflow
		/// exists for a price, so above the assistant's limit it is refused and done on the pricing screen.
		public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default) =>
			Task.FromResult(decimal.TryParse(plan.Parameters.GetValueOrDefault("value"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) && a >= 0
				? new MoneyAmount(a) : null);

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("item"), out var id) || string.IsNullOrWhiteSpace(p.GetValueOrDefault("code"))
				|| !decimal.TryParse(p.GetValueOrDefault("old"), NumberStyles.Number, CultureInfo.InvariantCulture, out var old)
				|| !decimal.TryParse(p.GetValueOrDefault("value"), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			if (WrongCompany(scope) is AskText wrong) return new PageDone(false, wrong, "wrong_company");

			// The price the PLAN showed is the baseline: if anyone moved it since, the writer leaves it (stale).
			var (changed, blocked, unchanged, stale, err) = await _sp.GetRequiredService<IPosSetupService>()
				.ApplyBulkPriceChangeAsync(scope.CompanyId, null, p["code"], "Set", value, null, new Dictionary<int, decimal> { [id] = old });
			var name = p.GetValueOrDefault("name") ?? "";
			var shown = decimal.TryParse(p.GetValueOrDefault("new"), NumberStyles.Number, CultureInfo.InvariantCulture, out var nw) ? Money(nw) : Money(value);
			if (err != null) return new PageDone(false, AskText.Of($"لم يُغيَّر السعر: {err}", $"The price was not changed: {err}"), "refused");
			if (changed == 1)
				return new PageDone(true, AskText.Of($"صار سعر «{name}» {shown} (كان {Money(old)}).", $"“{name}” is now priced {shown} (it was {Money(old)})."),
					null, null, "/hyper/pricing/bulk?q=" + Uri.EscapeDataString(p["code"]!));
			if (stale > 0)
				return new PageDone(false, AskText.Of("تغيّر سعر الصنف بعد عرض الخطة، فلم يُمسّ. اطلب من جديد لترى سعره الحالي.",
					"The item's price changed after the plan was shown, so it was left alone. Ask again to see its current price."), "stale");
			if (blocked > 0)
				return new PageDone(false, AskText.Of("رُفض السعر لأنه تحت حدّ الهامش وإعداد الشركة يمنعه.", "The price was refused: it is under the margin floor and the company setting refuses it."), "below_floor");
			if (unchanged > 0)
				return new PageDone(false, AskText.Of("الصنف بهذا السعر بالفعل؛ لم يتغيّر شيء.", "The item already has this price; nothing changed."), "unchanged");
			return new PageDone(false, AskText.Of("لم يُغيَّر أي سعر.", "No price was changed."), "nothing");
		}
	}
}
