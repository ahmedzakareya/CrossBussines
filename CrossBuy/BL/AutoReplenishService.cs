using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ============================================================================================
	// AUTO-REPLENISHMENT — the scheduled arm of suggested purchasing.
	//
	// Suggested purchasing already works out what is below its reorder level, groups it under the
	// supplier it was last bought from, and drafts one purchase order per supplier — when a buyer
	// clicks. This is the SAME computation on a timer, with ONE thing the manual screen does not do:
	// it subtracts what is ALREADY ON ORDER. An unattended job that re-ordered an item every night
	// because it is still below its level — while yesterday's order is in transit — would bury the
	// supplier in duplicates. So the open-PO guard is not a nicety here, it is the thing that makes
	// unattended generation safe.
	//
	// It drafts ONLY. A draft purchase order posts no GL and commits nobody; a human still approves
	// it. Items with no purchase history have no supplier to infer, so they are never auto-ordered —
	// they wait for a person on the suggested-purchasing screen. All writes go through the one
	// procurement writer (IProcurementService), never a second path.
	// ============================================================================================
	public sealed class ReplenishLine
	{
		public int ItemId { get; set; }
		public string ItemCode { get; set; } = "";
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public decimal OnHand { get; set; }
		public decimal ReorderPoint { get; set; }
		public decimal OnOrder { get; set; }     // already on an open PO — subtracted from the suggestion
		public decimal Suggested { get; set; }   // net of OnOrder
		public decimal UnitPrice { get; set; }
		public int? UoMId { get; set; }
		public bool PriceFromHistory { get; set; }
		public int VendorId { get; set; }                 // grouping only
		public DateTime? LastOrderedFrom { get; set; }
		public decimal LineValue => System.Math.Round(Suggested * UnitPrice, 2);
	}

	public sealed class ReplenishBasket
	{
		public int VendorId { get; set; }
		public string VendorName { get; set; } = "";
		public string? VendorNameEn { get; set; }
		public DateTime? LastOrderedFrom { get; set; }
		public List<ReplenishLine> Lines { get; set; } = new();
		public decimal Total => Lines.Sum(l => l.LineValue);
		public bool Assigned => VendorId > 0;
	}

	public sealed class AutoReplenishResult
	{
		public int Created { get; set; }
		public int SkippedNoVendor { get; set; }
		public int Failed { get; set; }
		public List<string> Orders { get; set; } = new();
		public string? Error { get; set; }
	}

	public interface IAutoReplenishService
	{
		Task<AutoReplenishConfig> GetConfigAsync(int companyId, CancellationToken ct = default);
		Task SaveConfigAsync(int companyId, bool enabled, int intervalHours, int? warehouseId, CancellationToken ct = default);
		Task<IReadOnlyList<ReplenishBasket>> PreviewAsync(int companyId, int? warehouseId, CancellationToken ct = default);
		Task<AutoReplenishResult> GenerateAsync(int companyId, int? warehouseId, string? userId, bool manual, CancellationToken ct = default);
	}

	public sealed class AutoReplenishService : IAutoReplenishService
	{
		private readonly CrossDbContext _db;
		private readonly IProcurementService _proc;
		public AutoReplenishService(CrossDbContext db, IProcurementService proc) { _db = db; _proc = proc; }

		public async Task<AutoReplenishConfig> GetConfigAsync(int companyId, CancellationToken ct = default)
			=> await _db.AutoReplenishConfigs.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyID == companyId, ct)
			   ?? new AutoReplenishConfig { CompanyID = companyId };

		public async Task SaveConfigAsync(int companyId, bool enabled, int intervalHours, int? warehouseId, CancellationToken ct = default)
		{
			if (intervalHours < 1) intervalHours = 1; else if (intervalHours > 720) intervalHours = 720;
			var c = await _db.AutoReplenishConfigs.FirstOrDefaultAsync(x => x.CompanyID == companyId, ct);
			if (c == null) { c = new AutoReplenishConfig { CompanyID = companyId }; _db.AutoReplenishConfigs.Add(c); }
			c.Enabled = enabled; c.IntervalHours = intervalHours; c.WarehouseId = warehouseId;
			await _db.SaveChangesAsync(ct);
		}

		public async Task<IReadOnlyList<ReplenishBasket>> PreviewAsync(int companyId, int? warehouseId, CancellationToken ct = default)
		{
			int co = companyId;
			var items = await _db.Items.AsNoTracking().Where(i => i.CompanyID == co)
				.Select(i => new { i.ID, i.ItemCode, i.Name, i.NameEn, i.OpeningCost, i.BaseUoMId }).ToListAsync(ct);
			var itemMap = items.ToDictionary(i => i.ID);
			var settings = await _db.ItemWarehouseSettings.AsNoTracking()
				.Where(s => warehouseId == null || s.WarehouseId == warehouseId).ToListAsync(ct);
			var balances = await _db.StockBalances.AsNoTracking()
				.Where(b => b.CompanyID == co && (warehouseId == null || b.WarehouseId == warehouseId)).ToListAsync(ct);

			// Below reorder, with a positive top-up — the same rule the suggested-purchasing screen uses.
			var shortLines = new List<ReplenishLine>();
			foreach (var b in balances)
			{
				var s = settings.FirstOrDefault(x => x.ItemId == b.ItemId && x.WarehouseId == b.WarehouseId);
				var rp = s?.ReorderPoint ?? 0m; var mx = s?.MaxQty ?? 0m;
				if (rp <= 0 || b.QtyOnHand > rp) continue;
				var target = mx > rp ? mx : rp;
				var suggested = System.Math.Max(0, target - b.QtyOnHand);
				if (suggested <= 0) continue;
				itemMap.TryGetValue(b.ItemId, out var it);
				shortLines.Add(new ReplenishLine
				{
					ItemId = b.ItemId, ItemCode = it?.ItemCode ?? ("#" + b.ItemId),
					Name = it?.Name ?? "", NameEn = it?.NameEn,
					OnHand = b.QtyOnHand, ReorderPoint = rp, Suggested = suggested,
					UnitPrice = it?.OpeningCost ?? b.AvgCost, UoMId = it?.BaseUoMId
				});
			}
			if (shortLines.Count == 0) return System.Array.Empty<ReplenishBasket>();

			var ids = shortLines.Select(l => l.ItemId).Distinct().ToList();

			// OPEN-PO GUARD — qty already on order and not yet received, on POs that are not closed/cancelled.
			var onOrder = await (from l in _db.PurchaseOrderLines.AsNoTracking()
								 join p in _db.PurchaseOrders.AsNoTracking() on l.PurchaseOrderId equals p.ID
								 where p.CompanyID == co && l.ItemId != null && ids.Contains(l.ItemId.Value)
									&& p.Status != "Closed" && p.Status != "Cancelled" && l.Qty > l.ReceivedQty
								 group l by l.ItemId!.Value into g
								 select new { ItemId = g.Key, Qty = g.Sum(x => x.Qty - x.ReceivedQty) }).ToListAsync(ct);
			var onOrderMap = onOrder.ToDictionary(x => x.ItemId, x => x.Qty);

			// Last supplier per item — most recent PO that contained it, this company only.
			var history = await (from l in _db.PurchaseOrderLines.AsNoTracking()
								 join p in _db.PurchaseOrders.AsNoTracking() on l.PurchaseOrderId equals p.ID
								 where p.CompanyID == co && p.VendorId > 0 && l.ItemId != null && ids.Contains(l.ItemId.Value)
								 select new { ItemId = l.ItemId!.Value, p.VendorId, p.OrderDate, l.UnitPrice }).ToListAsync(ct);
			var lastByItem = history.GroupBy(h => h.ItemId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.OrderDate).First());

			var vendors = await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == co && v.IsActive).ToListAsync(ct);
			var vById = vendors.ToDictionary(v => v.ID);

			// Merge the same item short in several warehouses into one line, apply the guard, attach the supplier.
			var netLines = new List<ReplenishLine>();
			foreach (var g in shortLines.GroupBy(l => l.ItemId))
			{
				var f = g.First();
				decimal onHand = g.Sum(x => x.OnHand), sugg = g.Sum(x => x.Suggested);
				decimal order = onOrderMap.TryGetValue(f.ItemId, out var oo) ? oo : 0m;
				decimal net = System.Math.Max(0, sugg - order);
				if (net <= 0) continue;   // fully covered by an open PO — do not re-order
				var line = new ReplenishLine
				{
					ItemId = f.ItemId, ItemCode = f.ItemCode, Name = f.Name, NameEn = f.NameEn,
					OnHand = onHand, ReorderPoint = f.ReorderPoint, OnOrder = order,
					Suggested = net, UnitPrice = f.UnitPrice, UoMId = f.UoMId
				};
				if (lastByItem.TryGetValue(f.ItemId, out var h) && vById.ContainsKey(h.VendorId))
				{
					line.VendorId = h.VendorId;
					line.LastOrderedFrom = h.OrderDate;
					if (h.UnitPrice > 0) { line.UnitPrice = h.UnitPrice; line.PriceFromHistory = true; }
				}
				netLines.Add(line);
			}

			return netLines
				.GroupBy(l => l.VendorId)
				.Select(grp => new ReplenishBasket
				{
					VendorId = grp.Key,
					VendorName = grp.Key > 0 && vById.TryGetValue(grp.Key, out var v) ? v.Name : "",
					VendorNameEn = grp.Key > 0 && vById.TryGetValue(grp.Key, out var v2) ? v2.NameEn : null,
					LastOrderedFrom = grp.Max(x => x.LastOrderedFrom),
					Lines = grp.OrderByDescending(x => x.LineValue).ToList()
				})
				.OrderBy(b => b.VendorId == 0 ? 1 : 0).ThenByDescending(b => b.Total)
				.ToList();
		}

		public async Task<AutoReplenishResult> GenerateAsync(int companyId, int? warehouseId, string? userId, bool manual, CancellationToken ct = default)
		{
			var res = new AutoReplenishResult();
			var baskets = await PreviewAsync(companyId, warehouseId, ct);

			foreach (var bk in baskets)
			{
				if (!bk.Assigned) { res.SkippedNoVendor++; continue; }   // no history → no supplier → never auto-ordered
				var lines = bk.Lines.Where(l => l.Suggested > 0).Select(l => new PoLineInput
				{
					ItemId = l.ItemId, Qty = l.Suggested, UoMId = l.UoMId,
					UnitPrice = l.UnitPrice, DiscountAmount = 0, TaxRate = 0
				}).ToList();
				if (lines.Count == 0) continue;

				var (ok, err, po) = await _proc.CreatePurchaseOrderAsync(companyId, bk.VendorId, warehouseId,
					DateTime.Today, null,
					manual ? "Auto-replenishment (run now)" : "Auto-replenishment (scheduled)", lines, userId);
				if (ok && po != null) { res.Created++; res.Orders.Add(po.OrderNo ?? ("#" + po.ID)); }
				else { res.Failed++; res.Error ??= err; }
			}

			var cfg = await _db.AutoReplenishConfigs.FirstOrDefaultAsync(x => x.CompanyID == companyId, ct);
			if (cfg == null) { cfg = new AutoReplenishConfig { CompanyID = companyId }; _db.AutoReplenishConfigs.Add(cfg); }
			cfg.LastRunAt = DateTime.Now;
			cfg.LastCreated = res.Created;
			cfg.LastNote = $"{res.Created} draft order(s)"
				+ (res.SkippedNoVendor > 0 ? $", {res.SkippedNoVendor} without a supplier" : "")
				+ (res.Failed > 0 ? $", {res.Failed} failed" : "");
			await _db.SaveChangesAsync(ct);
			return res;
		}
	}
}
