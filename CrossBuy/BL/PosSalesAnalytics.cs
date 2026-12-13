using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ONE place that turns SETTLED POS sales into per-item quantity, revenue and COGS. Extracted from the
	// logic HyperController.ComputeItemRowsAsync shipped, so the hyper reports AND the restaurant
	// menu-engineering report read the EXACT same numbers from the EXACT same source — not a second copy of
	// "what did this item earn and cost". Returns RAW (unrounded) values; each caller rounds at its own
	// currency precision (hyper: KWD doc + EGP func; restaurant: a single functional currency).
	public class ItemSalesRow
	{
		public int ItemId { get; set; }
		public string ItemName { get; set; } = "";
		public int CategoryId { get; set; }
		public string CategoryName { get; set; } = "";
		public decimal Qty { get; set; }
		public decimal RevenueDoc { get; set; }    // document currency (Σ LineTotal), raw
		public decimal RevenueFunc { get; set; }   // functional currency (Σ LineTotal × invoice rate), raw
		public decimal Cogs { get; set; }          // functional, raw (Σ COGS movement TotalCost)
		public string Status { get; set; } = "";   // Unposted (a line has no COGS movement) | Costed | ZeroCost
	}

	public interface IPosSalesAnalytics
	{
		// Paid POS orders in [from, toExcl) for the company + branches → per-item sales + COGS (raw, unrounded).
		Task<List<ItemSalesRow>> ItemSalesAsync(int companyId, List<int> branchIds, DateTime from, DateTime toExcl, CancellationToken ct = default);
	}

	public class PosSalesAnalytics : IPosSalesAnalytics
	{
		private readonly CrossDbContext _db;
		public PosSalesAnalytics(CrossDbContext db) { _db = db; }

		public async Task<List<ItemSalesRow>> ItemSalesAsync(int companyId, List<int> branchIds, DateTime from, DateTime toExcl, CancellationToken ct = default)
		{
			if (branchIds == null || branchIds.Count == 0) return new();
			var invIds = await _db.PosOrders.AsNoTracking()
				.Where(o => o.CompanyId == companyId && branchIds.Contains(o.BranchId) && o.Status == "Paid" && o.InvoiceId != null && o.ClosedAt >= from && o.ClosedAt < toExcl)
				.Select(o => o.InvoiceId!.Value).ToListAsync(ct);
			if (invIds.Count == 0) return new();
			var invRate = await _db.SalesInvoices.AsNoTracking().Where(i => invIds.Contains(i.ID))
				.Select(i => new { i.ID, i.ExchangeRate }).ToDictionaryAsync(x => x.ID, x => x.ExchangeRate ?? 1m, ct);
			var lines = await _db.SalesInvoiceLines.AsNoTracking().Where(l => invIds.Contains(l.SalesInvoiceId) && l.ItemId != null)
				.Select(l => new { l.ID, l.SalesInvoiceId, ItemId = l.ItemId!.Value, l.Qty, l.LineTotal }).ToListAsync(ct);
			if (lines.Count == 0) return new();
			var lineIds = lines.Select(l => l.ID).ToList();
			// per-line COGS: the stock movement keyed (SourceType=SalesInvoice, SourceLineId).
			var moves = await _db.StockMovements.AsNoTracking()
				.Where(m => m.SourceType == "SalesInvoice" && m.SourceLineId != null && lineIds.Contains(m.SourceLineId.Value))
				.Select(m => new { LineId = m.SourceLineId!.Value, m.TotalCost }).ToListAsync(ct);
			var costByLine = moves.GroupBy(m => m.LineId).ToDictionary(g => g.Key, g => g.Sum(x => x.TotalCost));
			var lineHasMove = new HashSet<int>(moves.Select(m => m.LineId));
			var itemIds = lines.Select(l => l.ItemId).Distinct().ToList();
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.ID)).Select(i => new { i.ID, i.Name, i.NameEn, i.ItemCategoryId }).ToListAsync(ct);
			var catIds = items.Select(i => i.ItemCategoryId).Distinct().ToList();
			var cats = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => isAr ? c.Name : (c.NameEn ?? c.Name), ct);
			var info = items.ToDictionary(i => i.ID, i => (name: isAr ? i.Name : (i.NameEn ?? i.Name), catId: i.ItemCategoryId, catName: cats.TryGetValue(i.ItemCategoryId, out var cn) ? cn : ""));

			var agg = new Dictionary<int, (decimal qty, decimal revDoc, decimal revFunc, decimal cogs, bool anyUnposted, bool anyCosted)>();
			foreach (var l in lines)
			{
				var rate = invRate.TryGetValue(l.SalesInvoiceId, out var r) ? r : 1m;
				agg.TryGetValue(l.ItemId, out var a);
				a.qty += l.Qty; a.revDoc += l.LineTotal; a.revFunc += l.LineTotal * rate;
				if (!lineHasMove.Contains(l.ID)) a.anyUnposted = true;                       // no COGS movement ⇒ cost un-posted
				else { var tc = costByLine.TryGetValue(l.ID, out var c) ? c : 0m; a.cogs += tc; if (tc > 0m) a.anyCosted = true; }
				agg[l.ItemId] = a;
			}
			var rows = new List<ItemSalesRow>();
			foreach (var kv in agg)
			{
				var a = kv.Value;
				var it = info.TryGetValue(kv.Key, out var ii) ? ii : (name: "#" + kv.Key, catId: 0, catName: "");
				rows.Add(new ItemSalesRow
				{
					ItemId = kv.Key, ItemName = it.name, CategoryId = it.catId, CategoryName = it.catName,
					Qty = a.qty, RevenueDoc = a.revDoc, RevenueFunc = a.revFunc, Cogs = a.cogs,
					Status = a.anyUnposted ? "Unposted" : (a.anyCosted ? "Costed" : "ZeroCost"),
				});
			}
			return rows;
		}
	}
}
