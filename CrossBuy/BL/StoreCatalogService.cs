using CrossBuy.Models.Context;
using CrossBuy.ViewModel;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// E-commerce storefront (DISPLAY ONLY): reads the catalog from the real inventory Items + ItemCategories for the public
	// page. Read-only — no stock, no GL, no transaction. Storefront products = Items whose code starts with "STORE-";
	// featured categories = ItemCategories that carry a StoreIcon. Maps to view DTOs.
	public interface IStoreCatalogService
	{
		Task<List<StoreCategoryVM>> GetCategoriesAsync(int companyId);
		Task<List<StoreProductVM>> GetProductsAsync(int companyId);
		Task<(List<StoreProductVM> Rows, int Total)> GetProductsPageAsync(int companyId, int page, int pageSize = StoreCatalogService.PageSize);
		Task<StoreProductDetailVM?> GetProductAsync(int companyId, int id);
		Task<StoreCategoryPageVM?> GetCategoryAsync(int companyId, int categoryId);
		Task<StoreMetaVM> GetStoreMetaAsync(int companyId);
		/// GAPS §22 0.4: a stable public link. A product's slug is its item code (unique per company by UX_Items_Company_Code);
		/// a category's is its code. Both are shown on the page anyway, so the link reveals nothing the page does not.
		Task<int?> ProductIdBySlugAsync(int companyId, string? slug);
		Task<int?> CategoryIdBySlugAsync(int companyId, string? slug);
		Task<string?> ProductSlugAsync(int companyId, int id);
		Task<string?> CategorySlugAsync(int companyId, int id);
	}

	public class StoreCatalogService : IStoreCatalogService
	{
		private readonly CrossDbContext _db;
		private readonly IIdProtector _ids;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;
		public StoreCatalogService(CrossDbContext db, IIdProtector ids, ICurrencyService currency, ICurrencyRounding rounding)
		{ _db = db; _ids = ids; _currency = currency; _rounding = rounding; }

		// featured-categories carousel = the ItemCategories flagged for the storefront (have an icon)
		public async Task<List<StoreCategoryVM>> GetCategoriesAsync(int companyId)
		{
			var arabic = DisplayName.IsArabic;   // captured per call: the culture must not be frozen into a cached query
			var list = await _db.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == companyId && c.IsActive && c.StoreIcon != null)
				.OrderBy(c => c.ID)
				.Select(c => new StoreCategoryVM { Id = c.ID, Token = c.Code, Name = arabic ? c.Name : ((c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name), Icon = c.StoreIcon,
					// counted live: the stored StoreItemsCount was a seeded number that never followed the catalogue
					ItemsCount = _db.Items.Count(i => i.CompanyID == companyId && i.IsActive && i.ItemCategoryId == c.ID && i.ItemCode.StartsWith("STORE-") && i.SalesPrice > 0) })
				.ToListAsync();
			foreach (var c in list) c.Token = Slug(c.Token) ?? "";   // GAPS §22 0.4: the stable code, not a per-view encrypted id
			return list;
		}

		// products = storefront Items (ItemCode STORE-*), with the category name + the display extras
		/// GAPS §22 0.6: the store home shows one page of products, not the whole catalogue on every anonymous hit.
		public const int PageSize = 20;

		public async Task<(List<StoreProductVM> Rows, int Total)> GetProductsPageAsync(int companyId, int page, int pageSize = PageSize)
		{
			page = Math.Max(1, page); pageSize = pageSize is < 1 or > 60 ? PageSize : pageSize;
			var q = ProductsQuery(companyId, DisplayName.IsArabic);
			var total = await q.CountAsync();
			var list = await q.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			foreach (var p in list) p.Token = Slug(p.Token) ?? "";
			return (list, total);
		}

		public async Task<List<StoreProductVM>> GetProductsAsync(int companyId)
		{
			var list = await ProductsQuery(companyId, DisplayName.IsArabic).ToListAsync();
			foreach (var p in list) p.Token = Slug(p.Token) ?? "";
			return list;
		}

		// the culture is captured per call by the caller: it must not be frozen into a cached query
		private IQueryable<StoreProductVM> ProductsQuery(int companyId, bool arabic) =>
			(from p in _db.Items.AsNoTracking()
				 where p.CompanyID == companyId && p.IsActive && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0
				 join c in _db.ItemCategories.AsNoTracking() on p.ItemCategoryId equals c.ID into cj
				 from c in cj.DefaultIfEmpty()
				 orderby p.ItemCode
				 select new StoreProductVM
				 {
					 Id = p.ID,
					 Token = p.ItemCode,
					 Name = arabic ? p.Name : ((p.NameEn != null && p.NameEn != "") ? p.NameEn : p.Name),
					 Category = c == null ? null : (arabic ? c.Name : ((c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name)),
					 Price = p.SalesPrice ?? 0,
					 OldPrice = p.StoreOldPrice,
					 DefaultImage = p.ImagePath,
					 HoverImage = p.StoreHoverImage,
					 Badge = p.StoreBadge,
					 Rating = p.StoreRating ?? 0,
					 Vendor = p.StoreVendor
				 });

		// single product detail (display only): the Item + its category name + a few related storefront items + sidebar categories
		public async Task<StoreProductDetailVM?> GetProductAsync(int companyId, int id)
		{
			var arabic = DisplayName.IsArabic;   // GAPS §22 0.3: English pages read the English names (Arabic when there is none)
			int? categoryId = null;
			var d = await (from p in _db.Items.AsNoTracking()
						   where p.CompanyID == companyId && p.IsActive && p.ID == id && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0
						   join c in _db.ItemCategories.AsNoTracking() on p.ItemCategoryId equals c.ID into cj
						   from c in cj.DefaultIfEmpty()
						   select new StoreProductDetailVM
						   {
							   Id = p.ID,
							   Name = arabic ? p.Name : ((p.NameEn != null && p.NameEn != "") ? p.NameEn : p.Name),
							   Sku = p.ItemCode,
							   Category = c == null ? null : (arabic ? c.Name : ((c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name)),
							   Price = p.SalesPrice ?? 0,
							   OldPrice = p.StoreOldPrice,
							   DefaultImage = p.ImagePath,
							   HoverImage = p.StoreHoverImage,
							   Badge = p.StoreBadge,
							   Rating = p.StoreRating ?? 0,
							   Vendor = p.StoreVendor
						   }).FirstOrDefaultAsync();
			if (d == null) return null;
			categoryId = await _db.Items.AsNoTracking().Where(p => p.CompanyID == companyId && p.ID == id).Select(p => p.ItemCategoryId).FirstOrDefaultAsync();

			// discount % from old vs current price
			if (d.OldPrice.HasValue && d.OldPrice.Value > 0 && d.OldPrice.Value > d.Price)
				d.SavePct = (int)Math.Round((d.OldPrice.Value - d.Price) / d.OldPrice.Value * 100m);

			// gallery = primary image + extra ItemImages; fall back to default/hover so it's never empty
			var extra = await _db.ItemImages.AsNoTracking()
				.Where(x => x.CompanyID == companyId && x.ItemId == id)
				.OrderBy(x => x.SortOrder).ThenBy(x => x.ID)
				.Select(x => x.Path).ToListAsync();
			var imgs = new List<string>();
			if (!string.IsNullOrWhiteSpace(d.DefaultImage)) imgs.Add(d.DefaultImage!);
			imgs.AddRange(extra.Where(p => !string.IsNullOrWhiteSpace(p)));
			if (imgs.Count == 0 && !string.IsNullOrWhiteSpace(d.HoverImage)) imgs.Add(d.HoverImage!);
			d.Images = imgs.Distinct().ToList();

			// related = other storefront items (prefer same category), max 4
			d.Related = await (from p in _db.Items.AsNoTracking()
							   where p.CompanyID == companyId && p.IsActive && p.ID != id && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0
							   join c in _db.ItemCategories.AsNoTracking() on p.ItemCategoryId equals c.ID into cj
							   from c in cj.DefaultIfEmpty()
							   orderby (categoryId != null && p.ItemCategoryId == categoryId) ? 0 : 1, p.ItemCode
							   select new StoreProductVM
							   {
								   Id = p.ID,
								   Token = p.ItemCode,
								   Name = arabic ? p.Name : ((p.NameEn != null && p.NameEn != "") ? p.NameEn : p.Name),
								   Category = c == null ? null : (arabic ? c.Name : ((c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name)),
								   Price = p.SalesPrice ?? 0,
								   OldPrice = p.StoreOldPrice,
								   DefaultImage = p.ImagePath,
								   HoverImage = p.StoreHoverImage,
								   Badge = p.StoreBadge,
								   Rating = p.StoreRating ?? 0,
								   Vendor = p.StoreVendor
							   }).Take(4).ToListAsync();
			foreach (var r in d.Related) r.Token = Slug(r.Token) ?? "";

			d.Categories = await GetCategoriesAsync(companyId);
			return d;
		}

		// one featured category + its storefront products (STORE-* items in that category). Read-only.
		public async Task<StoreCategoryPageVM?> GetCategoryAsync(int companyId, int categoryId)
		{
			var arabic = DisplayName.IsArabic;   // GAPS §22 0.3
			var cat = await _db.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == companyId && c.ID == categoryId && c.StoreIcon != null)
				.Select(c => new StoreCategoryPageVM { Id = c.ID, Token = c.Code, Name = arabic ? c.Name : ((c.NameEn != null && c.NameEn != "") ? c.NameEn : c.Name), Icon = c.StoreIcon })
				.FirstOrDefaultAsync();
			if (cat == null) return null;

			cat.Products = await (from p in _db.Items.AsNoTracking()
								  where p.CompanyID == companyId && p.IsActive && p.ItemCategoryId == categoryId && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0
								  orderby p.ItemCode
								  select new StoreProductVM
								  {
									  Id = p.ID,
									  Token = p.ItemCode,
									  Name = arabic ? p.Name : ((p.NameEn != null && p.NameEn != "") ? p.NameEn : p.Name),
									  Category = cat.Name,
									  Price = p.SalesPrice ?? 0,
									  OldPrice = p.StoreOldPrice,
									  DefaultImage = p.ImagePath,
									  HoverImage = p.StoreHoverImage,
									  Badge = p.StoreBadge,
									  Rating = p.StoreRating ?? 0,
									  Vendor = p.StoreVendor
								  }).ToListAsync();
			cat.Token = Slug(cat.Token) ?? "";
			foreach (var p in cat.Products) p.Token = Slug(p.Token) ?? "";

			cat.Categories = await GetCategoriesAsync(companyId);
			return cat;
		}
		// GAPS §22 0.4 — stable links. Lower-case for a tidy address; the lookup is case-insensitive (the column collation is CI,
		// and the slug is upper-cased again before comparing, so a CS collation would match too).
		public static string? Slug(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToLowerInvariant();

		public async Task<int?> ProductIdBySlugAsync(int companyId, string? slug)
		{
			if (string.IsNullOrWhiteSpace(slug) || slug.Length > 60) return null;
			var code = slug.Trim().ToUpperInvariant();
			return await _db.Items.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.ItemCode == code && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0)
				.Select(p => (int?)p.ID).FirstOrDefaultAsync();
		}

		// ItemCategories.Code carries no unique key, so a repeated code resolves to the oldest storefront category: one
		// answer every time, never a random one.
		public async Task<int?> CategoryIdBySlugAsync(int companyId, string? slug)
		{
			if (string.IsNullOrWhiteSpace(slug) || slug.Length > 60) return null;
			var code = slug.Trim().ToUpperInvariant();
			return await _db.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == companyId && c.Code == code && c.StoreIcon != null)
				.OrderBy(c => c.ID).Select(c => (int?)c.ID).FirstOrDefaultAsync();
		}

		public async Task<string?> ProductSlugAsync(int companyId, int id) =>
			Slug(await _db.Items.AsNoTracking().Where(p => p.CompanyID == companyId && p.ID == id && p.ItemCode.StartsWith("STORE-") && p.SalesPrice > 0)
				.Select(p => p.ItemCode).FirstOrDefaultAsync());

		public async Task<string?> CategorySlugAsync(int companyId, int id) =>
			Slug(await _db.ItemCategories.AsNoTracking().Where(c => c.CompanyID == companyId && c.ID == id && c.StoreIcon != null)
				.Select(c => c.Code).FirstOrDefaultAsync());

			// store name + functional currency for the public pages (display only)
		public async Task<StoreMetaVM> GetStoreMetaAsync(int companyId)
		{
			var arabic = DisplayName.IsArabic;
			var co = await _db.Companies.AsNoTracking().Where(c => c.CompanyID == companyId)
				.Select(c => new { c.CompanyName, c.ComoanyNameAr }).FirstOrDefaultAsync();
			var meta = new StoreMetaVM
			{
				Name = co == null ? "" : (arabic ? DisplayName.Or(co.ComoanyNameAr, co.CompanyName) : DisplayName.Or(co.CompanyName, co.ComoanyNameAr))
			};
			var currencyId = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			if (currencyId > 0)
			{
				var cur = await _db.Currencies.AsNoTracking().Where(x => x.ID == currencyId)
					.Select(x => new { x.Code, x.Symbol }).FirstOrDefaultAsync();
				if (cur != null) meta.CurrencyLabel = arabic && !string.IsNullOrWhiteSpace(cur.Symbol) ? cur.Symbol : cur.Code;
				meta.Decimals = await _rounding.DecimalsAsync(companyId, currencyId);
			}
			return meta;
		}
}
}
