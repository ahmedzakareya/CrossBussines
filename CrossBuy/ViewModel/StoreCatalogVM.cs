namespace CrossBuy.ViewModel
{
	// E-commerce storefront: catalog page model. Data now comes from the real inventory Items + ItemCategories
	// (display only — no stock/GL/transaction). These are lightweight view DTOs so the view stays decoupled.
	// Who is selling and in what money: the public catalogue company's display name and its functional
	// currency. Every storefront price is formatted through Money() so no page prints a hardcoded "$".
	public class StoreMetaVM
	{
		public string Name { get; set; } = "";
		public string? CurrencyLabel { get; set; }   // Arabic UI: the symbol when one is set, else the ISO code
		public int Decimals { get; set; } = 2;
		public string Money(decimal v)
		{
			var n = v.ToString("N" + Decimals, System.Globalization.CultureInfo.InvariantCulture);
			return string.IsNullOrEmpty(CurrencyLabel) ? n : n + " " + CurrencyLabel;
		}
	}

	public class StoreCategoryVM
	{
		public int Id { get; set; }
		public string Token { get; set; } = "";   // GAPS §22 0.4: the stable public slug (lower-case code); the raw Id is never rendered
		public string Name { get; set; } = "";
		public string? Icon { get; set; }
		public int ItemsCount { get; set; }
	}

	public class StoreProductVM
	{
		public int Id { get; set; }
		public string Token { get; set; } = "";   // GAPS §22 0.4: the stable public slug (lower-case code); the raw Id is never rendered
		public string Name { get; set; } = "";
		public string? Category { get; set; }
		public decimal Price { get; set; }
		public decimal? OldPrice { get; set; }
		public string? DefaultImage { get; set; }
		public string? HoverImage { get; set; }
		public string? Badge { get; set; }
		public decimal Rating { get; set; }
		public string? Vendor { get; set; }
		// GAPS §22 PHASE 1: stock on hand across the company's warehouses (StockBalances); null = not a stock item
		// (service / non-stockable), which is always available. The page shows a badge, never the raw number above the low mark.
		public decimal? StockQty { get; set; }
		public string? StockState => StoreStock.State(StockQty);
	}

	// GAPS §22 PHASE 1: the stock badge. "low" shows "only N left" at or below LowAt.
	public static class StoreStock
	{
		public const decimal LowAt = 5m;
		public static string? State(decimal? qty) => qty == null ? null : qty <= 0 ? "out" : qty <= LowAt ? "low" : "in";
	}

	// The model of the shared stock badge partial. A wrapper, because a null model would make the partial inherit the page's.
	public sealed record StoreStockBadge(decimal? Qty)
	{
		public string? State => StoreStock.State(Qty);
	}

	// GAPS §22 PHASE 1: what the shopper asked the catalogue for. Every field is optional; unknown values fall back.
	public class StoreQuery
	{
		public string? Q { get; set; }        // search: name (AR/EN) or code
		public string? Cat { get; set; }      // category slug
		public string? Sort { get; set; }     // featured | price-asc | price-desc | name | newest
		public bool InStock { get; set; }     // hide what cannot be bought now
		public int Page { get; set; } = 1;
		public static readonly string[] Sorts = { "featured", "price-asc", "price-desc", "name", "newest" };
		public string SortOrDefault => Sort != null && Array.IndexOf(Sorts, Sort) >= 0 ? Sort : "featured";
		public string? QOrNull => string.IsNullOrWhiteSpace(Q) ? null : Q.Trim().Length > 60 ? Q.Trim()[..60] : Q.Trim();
		public bool Filtered => QOrNull != null || !string.IsNullOrWhiteSpace(Cat) || InStock || SortOrDefault != "featured";
	}

	public class StoreCatalogVM
	{
		public StoreQuery Query { get; set; } = new();
		public List<StoreCategoryVM> Categories { get; set; } = new();
		public List<StoreProductVM> Products { get; set; } = new();
		// GAPS §22 0.6: one page of products
		public int Page { get; set; } = 1;
		public int Total { get; set; }
		public int PageSize { get; set; } = CrossBuy.BL.StoreCatalogService.PageSize;
	}

	// Single product-detail page (route /Store/Product/{id}). DISPLAY ONLY — read from the real Item (STORE-*) master row.
	// No cart/stock/GL/transaction; the theme's decorative fields (badge/rating/vendor/old price) come straight from the Item.
	public class StoreProductDetailVM
	{
		public int Id { get; set; }
		public string Name { get; set; } = "";
		public string Sku { get; set; } = "";        // = ItemCode
		public string? Category { get; set; }
		public decimal Price { get; set; }
		public decimal? OldPrice { get; set; }
		public int SavePct { get; set; }             // computed discount % (0 if no old price)
		public string? DefaultImage { get; set; }
		public string? HoverImage { get; set; }
		public string? Badge { get; set; }
		public decimal Rating { get; set; }          // 0..5
		public string? Vendor { get; set; }
		// GAPS §22 PHASE 1: stock on hand across the company's warehouses (StockBalances); null = not a stock item
		// (service / non-stockable), which is always available. The page shows a badge, never the raw number above the low mark.
		public decimal? StockQty { get; set; }
		public string? StockState => StoreStock.State(StockQty);
		public string? Description { get; set; }      // GAPS §22 PHASE 1 (SQL-118): long description, page language first
		public string? SeoTitle { get; set; }
		public string? SeoDescription { get; set; }
		public List<string> Images { get; set; } = new();   // gallery: primary + extra ItemImages (fallback to default/hover)
		public List<StoreProductVM> Related { get; set; } = new();
		public List<StoreCategoryVM> Categories { get; set; } = new();   // sidebar widget
	}

	// Category products-listing page (route /Store/Category/{id}) — theme design shop-grid-right.html. DISPLAY ONLY.
	// Shows the storefront Items (STORE-*) that belong to one featured ItemCategory; each product links to its detail page.
	public class StoreCategoryPageVM
	{
		public int Id { get; set; }
		public string Token { get; set; } = "";   // GAPS §22 0.4: the stable public slug (lower-case code); the raw Id is never rendered
		public string Name { get; set; } = "";
		public string? Icon { get; set; }
		public List<StoreProductVM> Products { get; set; } = new();
		public List<StoreCategoryVM> Categories { get; set; } = new();   // sidebar widget (all featured categories)
	}
}
