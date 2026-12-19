using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	/// <summary>
	/// GAPS §19 PHASE 1 — the sales rep's van as a warehouse.
	///
	/// A van is a Warehouse of type "Van" whose keeper is the rep. Nothing here writes stock: loading and unloading are
	/// ordinary stock transfers (StockService.TransferAsync, through the transfer screen and its approval limit), the
	/// end-of-day settlement is an ordinary stock count (StockService.PostCountAsync posts the shortage or the excess),
	/// and a sale from the van is a sales order whose delivery leaves the van. This service only reads: which van is a
	/// rep's, what each van holds, and when it was last loaded and unloaded.
	///
	/// Constructed with `new`, like SalesRepRouteService, so no DI registration is needed.
	/// </summary>
	public sealed class SalesRepVanService
	{
		private readonly CrossDbContext _db;
		public SalesRepVanService(CrossDbContext db) { _db = db; }

		/// The warehouse a phone order should come from: the one the phone asked for, else the rep's van, else none
		/// (the order's own default applies).
		public static int? PickWarehouse(int? requested, int? repVan) => requested is > 0 ? requested : repVan;

		/// The rep's van: the active Van warehouse the rep keeps (the lowest id if, by mistake, there are two).
		public async Task<int?> VanOfAsync(int companyId, int repEmployeeId, CancellationToken ct = default) =>
			await _db.Warehouses.AsNoTracking()
				.Where(w => w.CompanyID == companyId && w.IsActive && w.WarehouseType == WarehouseService.VanType && w.KeeperEmployeeId == repEmployeeId)
				.OrderBy(w => w.ID).Select(w => (int?)w.ID).FirstOrDefaultAsync(ct);

		public sealed record VanRow(int WarehouseId, string Code, string Name, string? NameEn, int? KeeperId, string Keeper, string? KeeperEn, string? Photo,
			int Items, decimal Qty, decimal Value, DateTime? LastLoad, decimal LastLoadValue, DateTime? LastUnload, decimal LastUnloadValue);

		/// Every active van with what it holds and its last load and unload. Search: van code or name, or the keeper's name.
		public async Task<(List<VanRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			var vans = _db.Warehouses.AsNoTracking().Where(w => w.CompanyID == companyId && w.IsActive && w.WarehouseType == WarehouseService.VanType);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				vans = vans.Where(w => w.Code.Contains(t) || w.Name.Contains(t) || w.NameEn.Contains(t)
					|| _db.Employee.Any(e => e.ID == w.KeeperEmployeeId && (e.FullName.Contains(t) || (e.FullNameEn != null && e.FullNameEn.Contains(t)))));
			}
			var total = await vans.CountAsync(ct);
			var list = await vans.OrderBy(w => w.Code).Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize)
				.Select(w => new { w.ID, w.Code, w.Name, w.NameEn, w.KeeperEmployeeId }).ToListAsync(ct);
			if (list.Count == 0) return (new(), total);
			var ids = list.Select(w => w.ID).ToList();
			var keeperIds = list.Where(w => w.KeeperEmployeeId != null).Select(w => w.KeeperEmployeeId!.Value).Distinct().ToList();
			var emps = await _db.Employee.AsNoTracking().Where(e => keeperIds.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToDictionaryAsync(e => e.ID, ct);
			var stock = await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == companyId && ids.Contains(b.WarehouseId) && b.QtyOnHand != 0)
				.GroupBy(b => b.WarehouseId).Select(g => new { g.Key, Items = g.Count(), Qty = g.Sum(b => b.QtyOnHand), Value = g.Sum(b => b.TotalValue) })
				.ToDictionaryAsync(x => x.Key, ct);
			var transfers = await _db.StockTransfers.AsNoTracking()
				.Where(t => t.CompanyID == companyId && t.Status == "Posted" && (ids.Contains(t.ToWarehouseId) || ids.Contains(t.FromWarehouseId)))
				.Select(t => new { t.ID, t.FromWarehouseId, t.ToWarehouseId, t.TransferDate, t.TotalCost }).ToListAsync(ct);
			return (list.Select(w =>
			{
				var e = w.KeeperEmployeeId is int k ? emps.GetValueOrDefault(k) : null;
				var s = stock.GetValueOrDefault(w.ID);
				var load = transfers.Where(t => t.ToWarehouseId == w.ID).OrderByDescending(t => t.TransferDate).ThenByDescending(t => t.ID).FirstOrDefault();
				var unload = transfers.Where(t => t.FromWarehouseId == w.ID).OrderByDescending(t => t.TransferDate).ThenByDescending(t => t.ID).FirstOrDefault();
				return new VanRow(w.ID, w.Code, w.Name, w.NameEn, w.KeeperEmployeeId, e?.FullName ?? "", e?.FullNameEn, e?.ProfileImage,
					s?.Items ?? 0, s?.Qty ?? 0m, s?.Value ?? 0m, load?.TransferDate, load?.TotalCost ?? 0m, unload?.TransferDate, unload?.TotalCost ?? 0m);
			}).ToList(), total);
		}

		public sealed record StockRow(int ItemId, string Code, string Name, string? NameEn, decimal Qty, decimal AvgCost, decimal Value);

		/// What one van holds, item by item (only lines with a quantity). Search: item code or name.
		public async Task<(List<StockRow> Rows, int Total)> StockAsync(int companyId, int vanId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			var rows = from b in _db.StockBalances.AsNoTracking()
					   join i in _db.Items.AsNoTracking() on b.ItemId equals i.ID
					   where b.CompanyID == companyId && b.WarehouseId == vanId && b.QtyOnHand != 0
					   select new { b.ItemId, i.ItemCode, i.Name, i.NameEn, b.QtyOnHand, b.AvgCost, b.TotalValue };
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				rows = rows.Where(r => r.ItemCode.Contains(t) || r.Name.Contains(t) || (r.NameEn != null && r.NameEn.Contains(t)));
			}
			var total = await rows.CountAsync(ct);
			var list = await rows.OrderBy(r => r.ItemCode).Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			return (list.Select(r => new StockRow(r.ItemId, r.ItemCode, r.Name, r.NameEn, r.QtyOnHand, r.AvgCost, r.TotalValue)).ToList(), total);
		}
	}
}
