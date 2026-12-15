using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// A NEW ITEM, SAID INSTEAD OF TYPED.
	//
	//   · «أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير»
	//   · "add a new item called Arabic Coffee priced 3 in Beverages"
	//
	// Found by the agent evaluation set (gap.staff-04): asked for, and the assistant could only refuse.
	//
	// THE SCREEN'S RULES, NOT A SOFTER COPY OF THEM (InventoryController.CreateItem).
	//   · Authority: Inventory `manage`, the [InvPerm("manage")] on CreateItem. The panel's door is the
	//     inventory one ("doc"); the assistant re-derives `manage` for this act on both phases, so running
	//     it needs both — never less than the screen.
	//   · Writer: IItemService.CreateItemAsync, the screen's own call — its validation, its duplicate-code
	//     and barcode-conflict checks, its primary-barcode row. No second path into Items.
	//
	// WHAT THE SCREEN ASKS A PERSON TO TYPE, AND WHERE IT COMES FROM HERE.
	//   · Name — the words after «اسمه / باسم / called / named», up to the price or the category.
	//   · Price — only a number introduced by «بسعر / سعره / price / priced». Read anywhere else, the
	//     «330» of «مياه 330 مل» would become a price. No price said: the item is created unpriced.
	//   · Category — NOT GUESSED. Taken when the sentence names one («في فئة مشروبات», "in Beverages");
	//     otherwise the person picks, the categories of items with a similar name offered first.
	//   · Unit — the one the sentence names (كيلو / كرتونة / درزن / قطعة), else the piece (PCS), and the
	//     plan says which.
	//   · Code — the next number of the company's ITM- series (the series most of its items carry), the
	//     same width; the writer still refuses a code that was taken in between.
	//   · Barcode — the screen's «Generate» button makes «200» + random digits; here the same in-store
	//     prefix with an EAN-13 check digit, so a scanner that verifies it accepts it.
	//
	// An active item already carrying the name is refused: two «قهوة عربية» split one item's stock.
	// =================================================================================================
	public sealed class InventoryItemCreateAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public InventoryItemCreateAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		/// The items list renders the inventory panel (Views/Inventory/Items.cshtml, PageAiKey).
		public string Page => InventoryPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeInventory;
		/// The [InvPerm("manage")] on CreateItem.
		public string Action => "manage";
		public string Key => "inventory.item.create";
		/// An item is edited or deactivated on its card; creating it moves no stock and posts nothing.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("إضافة صنف جديد", "Add a new item");
		public AskText Example => AskText.Of("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3", "Add a new item called Arabic Coffee priced 3");

		/// <summary>EVERY PHRASE CARRIES THE NOUN AND A NAME MARKER — «صنف … اسمه», "item called".</summary>
		/// <remarks>The customer/supplier acts learned it on the evaluation set: «صنف جديد» alone is met by
		/// a purchase order or a transfer that mentions an item. A new item is always given a name.</remarks>
		/// The new item's name, for a sentence with no «اسمه» / "called" before it. Used only when NameIn found none.
		public IReadOnlyList<PageField> Reads => PageSubject.ItemOnly;

		public IReadOnlyCollection<string> Keywords
		{
			get
			{
				var list = new List<string>();
				foreach (var n in Nouns)
					foreach (var m in Markers)
					{
						foreach (var v in Verbs) list.Add($"{v} {n} {m}");
						list.Add($"{n} جديد {m}");
						list.Add($"new {n} {m}");
					}
				return list;
			}
		}
		private static readonly string[] Nouns = { "صنف", "منتج", "item", "product" };
		private static readonly string[] Verbs = { "اضف", "أضف", "ضيف", "انشئ", "أنشئ", "سجل", "عرف", "اعمل", "add", "create", "register" };
		private static readonly string[] Markers = { "باسم", "اسمه", "اسمها", "called", "named" };

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("المخزون ← الأصناف ← «إضافة صنف».", "Inventory → Items → “Add item”."),
			AskText.Of("اكتب الكود والاسم، واختر الفئة والوحدة، وولّد الباركود.", "Type the code and the name, choose the category and the unit, generate the barcode."),
			AskText.Of("اكتب سعر البيع إن وُجد، ثم «حفظ».", "Type the sale price if there is one, then “Save”."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		private static readonly AskText FName = AskText.Of("الاسم", "Name");
		private static readonly AskText FCode = AskText.Of("الكود", "Code");
		private static readonly AskText FCategory = AskText.Of("الفئة", "Category");
		private static readonly AskText FUnit = AskText.Of("الوحدة", "Unit");
		private static readonly AskText FPrice = AskText.Of("سعر البيع", "Sale price");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		// ---- reading the sentence (public static: the tests read them) ---------------------------------

		private static readonly Regex TokenRx = new(@"(?<!\S)_+\d+\b", RegexOptions.CultureInvariant);
		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"(?<!\S)_(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		private static readonly Regex NameMarker = new(
			@"(?:\bباسم|\bبإسم|\bاسمه|\bاسمها|\bإسمه|\bتحت اسم|\bcalled|\bnamed)\s+(?<n>.+)$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// Where the name ends: the price, the category or the unit begins.
		private static readonly Regex NameStop = new(
			@"\s+(?:بسعر|وسعره|سعره|وسعرها|سعرها|بسعر|ب\s?سعر|priced|price|at a price|for a price|selling at|في فئة|في فئه|في قسم|في تصنيف|في مجموعة|في مجموعه|ضمن|تحت فئة|تحت فئه|in the|in category|under|category|بالكيلو|بالكرتونة|بالكرتونه|بالحبة|بالحبه|بالقطعة|بالقطعه|بالدرزن|وحدته|وحدتها|unit|per)\b.*$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>The new item's name, or null.</summary>
		public static string? NameIn(string? question)
		{
			var q = TokenRx.Replace(question ?? "", " ").Trim().TrimEnd('.', '؟', '?', '!', '،', ',');
			var m = NameMarker.Match(q);
			if (!m.Success) return null;
			var raw = NameStop.Replace(" " + m.Groups["n"].Value, "").Trim();
			// «… في المشروبات» after the name: «في» + a word is the category, not the name.
			raw = Regex.Replace(raw, @"\s+(?:في|in)\s+\S.*$", "", RegexOptions.IgnoreCase).Trim();
			raw = raw.Trim('«', '»', '"', '“', '”', '\'', '،', ',').Trim();
			return raw.Length >= 2 ? raw : null;
		}

		private static readonly Regex PriceMarker = new(
			@"(?:بسعر|سعره|سعرها|ب\s?سعر|priced(?:\s+at)?|price(?:\s+of)?|selling at|at a price of)\s*(?:[:=]\s*)?(?<p>.*)$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>The sale price — only a number introduced by a price word.</summary>
		public static decimal? PriceIn(string? question)
		{
			var q = TokenRx.Replace(question ?? "", " ");
			var m = PriceMarker.Match(q);
			return m.Success ? BillingActionBase.AmountIn(m.Groups["p"].Value) : null;
		}

		private static readonly Regex CategoryMarker = new(
			@"(?:\bفي\s+(?:فئة|فئه|قسم|تصنيف|مجموعة|مجموعه)|\bضمن(?:\s+(?:فئة|فئه|قسم))?|\bتحت\s+(?:فئة|فئه|قسم)|\bin\s+(?:the\s+)?category|\bcategory|\bunder(?:\s+the)?|\bin(?:\s+the)?|\bفي)\s+(?<c>[^\d_]+?)(?:\s+(?:بسعر|سعره|سعرها|priced|price|unit|per|بال\S+)\b.*)?$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>The words that name the category, read after the name, or null.</summary>
		public static string? CategoryWordsIn(string? question)
		{
			var q = TokenRx.Replace(question ?? "", " ").Trim().TrimEnd('.', '؟', '?', '!', '،', ',');
			var m = NameMarker.Match(q);
			if (!m.Success) return null;
			var after = " " + m.Groups["n"].Value;
			var c = CategoryMarker.Match(after);
			if (!c.Success) return null;
			var words = Regex.Replace(c.Groups["c"].Value, @"\b(?:category|the)\b|\b(?:فئة|فئه|قسم|تصنيف)\b", " ", RegexOptions.IgnoreCase).Trim();
			return words.Length >= 2 ? words : null;
		}

		/// <summary>The unit code the sentence names — KG, CTN, DZN, PCS — or null.</summary>
		public static string? UnitIn(string? question)
		{
			var f = " " + ArabicText.Fold(TokenRx.Replace(question ?? "", " ")).ToLowerInvariant() + " ";
			if (Regex.IsMatch(f, @"(?:كيلو|كيلوجرام|كجم|بالوزن|\bkg\b|kilo)")) return "KG";
			if (Regex.IsMatch(f, @"(?:كرتون|\bcarton|\bctn\b|\bbox\b)")) return "CTN";
			if (Regex.IsMatch(f, @"(?:درزن|دسته|\bdozen|\bdzn\b)")) return "DZN";
			if (Regex.IsMatch(f, @"(?:بالحبه|بالقطعه|\bpiece|\bpcs\b|\beach\b)")) return "PCS";
			return null;
		}

		private static IEnumerable<string> Stems(string? s) => ArabicLexicon.NameSafeStems(ArabicText.Fold(s ?? "").ToLowerInvariant())
			.Where(w => w.Length >= 2);

		internal sealed record CatRow(int Id, string Name, string? NameEn)
		{
			public string Shown(bool ar) => ar || string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn!;
		}

		/// <summary>The categories every said word belongs to (Arabic or English name).</summary>
		internal static List<CatRow> CategoriesMatching(string said, IReadOnlyList<CatRow> cats)
		{
			var want = Stems(said).ToList();
			if (want.Count == 0) return new List<CatRow>();
			var exact = cats.Where(c => Fold(c.Name) == Fold(said) || Fold(c.NameEn) == Fold(said)).ToList();
			if (exact.Count > 0) return exact;
			return cats.Where(c => { var have = Stems(c.Name + " " + c.NameEn).ToHashSet(StringComparer.Ordinal); return want.All(have.Contains); }).ToList();
		}

		private static string Fold(string? s) => string.Join(' ', ArabicText.Fold(s ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
		private static bool Latin(string s) => s.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && !s.Any(c => c is >= '؀' and <= 'ۿ');

		/// <summary>The next code of the ITM- series, at the series' own width («ITM-1040» → «ITM-1041»).</summary>
		public static string NextCode(IEnumerable<string> codes)
		{
			int best = 0, width = 4;
			foreach (var c in codes)
			{
				if (c == null || !c.StartsWith("ITM-", StringComparison.OrdinalIgnoreCase)) continue;
				var d = c.Substring(4);
				if (d.Length == 0 || !d.All(char.IsDigit) || !int.TryParse(d, out var n)) continue;
				if (n > best) { best = n; width = Math.Max(4, d.Length); }
			}
			return "ITM-" + (best + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
		}

		/// GS1's in-store ranges, in order of preference: 200–299 is the usual one, 020–029 and 040–049 the others.
		private static readonly string[] InStore = { "200", "020", "040" };

		/// <summary>An in-store EAN-13 outside every scale prefix: a prefix + random digits + the check digit.</summary>
		/// <remarks>Seen live: a branch with scale prefix «2» makes the writer refuse every «200…» barcode
		/// (GS1 reserves the range for weighed goods once a scale uses it) — the screen's own «Generate»
		/// button meets the same refusal. So the range is the first one no configured scale prefix covers.</remarks>
		public static string? NewBarcode(IReadOnlyCollection<string>? scalePrefixes = null)
		{
			var taken = (scalePrefixes ?? Array.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
			foreach (var head in InStore)
				for (int tries = 0; tries < 10; tries++)
				{
					var d = head + string.Concat(Enumerable.Range(0, 12 - head.Length).Select(_ => RandomNumberGenerator.GetInt32(10).ToString(CultureInfo.InvariantCulture)));
					var code = d + Ean13Check(d);
					if (!taken.Any(p => code.StartsWith(p, StringComparison.Ordinal))) return code;
				}
			return null;
		}

		/// <summary>A barcode this company's writer will ACCEPT: outside every branch scale range, on no item.</summary>
		/// <remarks>
		/// ONE PLACE FOR BOTH CALLERS. The Items screen's «توليد» button used to make «200…» in the browser,
		/// and on a company whose branch scale prefix is «2» ItemService refused every one of them. The
		/// button now asks Inventory/NewBarcode, which calls this — the same rule the assistant's act uses.
		/// The scale prefixes are read the way the writer reads them (ItemService.BarcodeConflictAsync).
		/// Null when every in-store range is reserved for scales.
		/// </remarks>
		public static async Task<string?> FreeBarcodeAsync(CrossDbContext db, int co, CancellationToken ct = default)
		{
			var scale = await db.BranchPosSettings.AsNoTracking()
				.Where(s => s.ScaleBarcodePrefix != null && s.ScaleBarcodePrefix != "" && db.Branches.Any(br => br.ID == s.BranchId && br.CompanyID == co))
				.Select(s => s.ScaleBarcodePrefix!).Distinct().ToListAsync(ct);
			var barcode = NewBarcode(scale);
			for (int tries = 0; tries < 5 && barcode != null && (await db.Items.AsNoTracking().AnyAsync(i => i.CompanyID == co && i.Barcode == barcode, ct)
				|| await db.ItemBarcodes.AsNoTracking().AnyAsync(b => b.Barcode == barcode, ct)); tries++)
				barcode = NewBarcode(scale);
			return barcode;
		}

		/// <summary>The EAN-13 check digit of twelve digits.</summary>
		public static char Ean13Check(string twelve)
		{
			int sum = 0;
			for (int i = 0; i < 12; i++) sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
			return (char)('0' + (10 - sum % 10) % 10);
		}

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			var co = scope.CompanyId;

			// ---- THE NAME ----
			var name = NameIn(q) ?? PageSubject.Words((reading ?? PageReading.Nothing).Said(PageSubject.ItemKey));
			if (name == null)
				return Blocked(FName, AskText.Of("ما اسم الصنف الجديد؟ اذكره في الجملة، مثل: «اسمه …».",
					"What is the new item called? Say it in the sentence, e.g. “called …”."));

			var db = _sp.GetRequiredService<CrossDbContext>();
			var items = await db.Items.AsNoTracking().Where(i => i.CompanyID == co)
				.Select(i => new { i.ID, i.ItemCode, i.Name, i.NameEn, i.ItemCategoryId, i.IsActive }).ToListAsync(ct);
			var same = items.FirstOrDefault(i => i.IsActive && (Fold(i.Name) == Fold(name) || Fold(i.NameEn) == Fold(name)));
			if (same != null)
				return Blocked(FName, AskText.Of($"يوجد صنف نشط بهذا الاسم بالفعل: «{same.Name}» ({same.ItemCode}). لن يُنشأ ثانٍ.",
					$"An active item already has this name: “{DisplayName.Or(same.NameEn, same.Name)}” ({same.ItemCode}). A second one is not created."));
			var keep = new List<PagePlanField> { new("name", FName, name) };

			var code = NextCode(items.Select(i => i.ItemCode));
			keep.Add(new PagePlanField("code", FCode, code));

			// ---- THE UNIT ----
			var units = await db.UnitsOfMeasure.AsNoTracking().Where(u => u.CompanyID == co)
				.Select(u => new { u.ID, u.Code, u.Name, u.NameEn }).ToListAsync(ct);
			var unitSaid = UnitIn(q);
			var unit = units.FirstOrDefault(u => string.Equals(u.Code, unitSaid ?? "PCS", StringComparison.OrdinalIgnoreCase));
			if (unit == null)
				return Blocked(FUnit, AskText.Of("لم أجد وحدة القياس في وحدات الشركة؛ أضف الصنف من الشاشة واختر وحدته.",
					"That unit of measure is not among the company's units; add the item on the screen and choose its unit."), null, keep.ToArray());
			keep.Add(new PagePlanField("unit", FUnit, DisplayName.Or(IsAr ? unit.Name : unit.NameEn, unit.Name)
				+ (unitSaid == null ? (IsAr ? " (لم تُذكر وحدة)" : " (no unit was said)") : "")));

			// ---- THE PRICE ----
			var price = PriceIn(q);
			keep.Add(new PagePlanField("price", FPrice, price is decimal p ? Money(p) : (IsAr ? "بلا سعر — يُسعَّر لاحقًا" : "None — priced later")));

			// ---- THE CATEGORY (never guessed) ----
			var cats = await db.ItemCategories.AsNoTracking().Where(c => c.CompanyID == co)
				.Select(c => new CatRow(c.ID, c.Name, c.NameEn)).ToListAsync(ct);
			CatRow? cat = Pressed(q) is int pid ? cats.FirstOrDefault(c => c.Id == pid) : null;
			if (cat == null)
			{
				var said = CategoryWordsIn(q);
				var hits = said == null ? new List<CatRow>() : CategoriesMatching(said, cats);
				if (hits.Count == 1) cat = hits[0];
				else
				{
					// The categories of items with a word of this name come first, then the busiest ones.
					var nameStems = Stems(name).Where(s => s.Length >= 3).ToHashSet(StringComparer.Ordinal);
					var byLikeness = items.Where(i => i.IsActive && Stems(i.Name + " " + i.NameEn).Any(nameStems.Contains))
						.GroupBy(i => i.ItemCategoryId).OrderByDescending(g => g.Count()).Select(g => g.Key);
					var byUse = items.Where(i => i.IsActive).GroupBy(i => i.ItemCategoryId).OrderByDescending(g => g.Count()).Select(g => g.Key);
					var pool = hits.Count > 1 ? hits.Select(h => h.Id) : byLikeness.Concat(byUse);
					var offer = pool.Distinct().Select(id => cats.FirstOrDefault(c => c.Id == id)).Where(c => c != null).Take(8).ToList();
					var problem = said != null && hits.Count == 0
						? AskText.Of($"لا توجد فئة باسم «{said}». اختر الفئة:", $"No category is called “{said}”. Choose the category:")
						: hits.Count > 1
							? AskText.Of($"أكثر من فئة تطابق «{said}». اختر:", $"More than one category matches “{said}”. Choose:")
							: AskText.Of("في أي فئة يوضع الصنف؟ اختر:", "Which category does the item go in? Choose:");
					return Blocked(FCategory, problem,
						offer.Select(c => new PageChoice(c!.Shown(IsAr), null, null,
							TokenRx.Replace(q, " ").Trim() + " _" + c.Id.ToString(CultureInfo.InvariantCulture),
							c.Shown(IsAr).Trim().Substring(0, 1).ToUpperInvariant())).ToList(),
						keep.ToArray());
				}
			}
			keep.Add(new PagePlanField("category", FCategory, cat.Shown(IsAr)));

			var priceAr = price is decimal pa ? $" بسعر {Money(pa)}" : " بلا سعر";
			var priceEn = price is decimal pe ? $" priced {Money(pe)}" : " with no price";
			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of($"سيُضاف الصنف «{name}» بالكود {code} في فئة «{cat.Name}»{priceAr}، ويُولَّد له باركود.",
					$"The item “{name}” will be added as {code} in “{cat.Shown(false)}”{priceEn}, with a generated barcode."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["name"] = name,
					["category"] = cat.Id.ToString(CultureInfo.InvariantCulture),
					["unit"] = unit.ID.ToString(CultureInfo.InvariantCulture),
					["price"] = price?.ToString(CultureInfo.InvariantCulture),
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			var name = p.GetValueOrDefault("name");
			if (string.IsNullOrWhiteSpace(name) || !int.TryParse(p.GetValueOrDefault("category"), out var cat)
				|| !int.TryParse(p.GetValueOrDefault("unit"), out var unit))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			decimal? price = decimal.TryParse(p.GetValueOrDefault("price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var pv) ? pv : null;

			var co = scope.CompanyId;
			var db = _sp.GetRequiredService<CrossDbContext>();
			// The code and the barcode are taken NOW, not at plan time: another item may have been added since.
			var codes = await db.Items.AsNoTracking().Where(i => i.CompanyID == co && i.ItemCode.StartsWith("ITM-")).Select(i => i.ItemCode).ToListAsync(ct);
			var code = NextCode(codes);
			var barcode = await FreeBarcodeAsync(db, co, ct);
			if (barcode == null)
				return new PageDone(false, AskText.Of("كل نطاقات الباركود الداخلية محجوزة لموازين الفروع؛ أضف الصنف من الشاشة بباركوده.",
					"Every in-store barcode range is reserved for the branches' scales; add the item on the screen with its barcode."), "no_barcode");

			var latin = Latin(name);
			var (ok, err, item) = await _sp.GetRequiredService<IItemService>().CreateItemAsync(co, new ItemInput
			{
				ItemCode = code,
				Barcode = barcode,
				Name = name,
				NameEn = latin ? name : null,
				ItemCategoryId = cat,
				ItemType = CrossBuy.Models.Context.Inventory.ItemTypes.Stockable,
				BaseUoMId = unit,
				SalesPrice = price,
				IsActive = true,
			}, null);
			if (!ok || item == null)
				return new PageDone(false, AskText.Of($"لم يُضف الصنف: {err}", $"The item was not added: {err}"), "refused");
			return new PageDone(true,
				AskText.Of($"أُضيف الصنف «{item.Name}» بالكود {item.ItemCode} والباركود {item.Barcode}.",
					$"“{DisplayName.Or(item.NameEn, item.Name)}” was added as {item.ItemCode}, barcode {item.Barcode}."),
				null, null, "/Inventory/EditItem/" + item.ID.ToString(CultureInfo.InvariantCulture));
		}
	}
}
