using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// WHAT A STORE LOOKS LIKE RIGHT NOW, IN ONE READ.
	//
	// The inventory dashboard counts items, categories, warehouses and value. Every one of those is a
	// number about the CATALOGUE. Not one of them is a number about the STORE — nothing on that screen
	// says a single item has run out below the level somebody set for it, and nothing says a carton is
	// about to expire. Those are the two questions a storekeeper actually has, and until now the only
	// way to answer either was to open the balances list and read it.
	//
	// READ-ONLY, AND DELIBERATELY NOT A WRITER. StockService writes stock; this reads it. It is a
	// snapshot taken once and handed to whoever asked, so the report and the act that follows it see
	// the SAME store — a figure read twice from two queries is a figure that can disagree with itself
	// between the sentence and the confirmation.
	//
	// EXPIRY IS NOT ON THE BATCH ROW. StockBatches carries the number and the date but no quantity and
	// no warehouse: what is actually left of a batch is the signed sum of its movements, which is how
	// the pharmacy already computes it. A batch with nothing left of it is not an expiry problem, so
	// the sum comes first and the date second — the other order reports cartons that were used months
	// ago.
	//
	// ITEMWAREHOUSESETTINGS HAS NO CompanyID. It is reachable only through its item, so every read of
	// it is scoped by the item ids this company owns and never by the settings row itself.
	// =================================================================================================
	public sealed record InvStockRow(
		int ItemId, string Code, string Name, string NameEn,
		int WarehouseId, string Warehouse, string WarehouseEn,
		decimal OnHand, decimal? Reorder, decimal Value)
	{
		/// Nothing left at all. Worse than low, and counted separately — "below the level" and
		/// "there is none" are two different conversations with a supplier.
		public bool Out => OnHand <= 0;
		/// At or under the level somebody set. A row with no level set is NOT low: it is unmeasured,
		/// and reporting it as low would make the figure mean "items nobody has configured".
		public bool Low => Reorder is decimal r && OnHand <= r && OnHand > 0;
		public decimal? Short => Reorder is decimal r && OnHand < r ? r - OnHand : null;
	}

	public sealed record InvExpiryRow(
		int ItemId, string Code, string Name, string NameEn,
		int WarehouseId, string Warehouse, string WarehouseEn,
		string BatchNo, DateTime Expiry, decimal Qty, int DaysLeft)
	{
		public bool Expired => DaysLeft < 0;
	}

	public sealed record InvPendingRow(int Id, string DocType, decimal Amount, DateTime? RequestedAt);

	public sealed record InvBoard(
		IReadOnlyList<InvStockRow> Rows,
		IReadOnlyList<InvExpiryRow> Expiry,
		IReadOnlyList<InvPendingRow> Pending,
		IReadOnlyDictionary<int, string> WarehouseNames,
		decimal TotalValue,
		int NearDays,
		int ItemCount,
		/// <summary>How many active items are tracked for expiry at all.</summary>
		/// <remarks>
		/// WITHOUT THIS THE EXPIRY FIGURES ARE UNREADABLE. "13 lines expired" sounds like a small
		/// problem; "13 expired, and only 28 of 239 items are tracked for expiry at all" says
		/// something quite different — that the number is a floor, not a count, and most of the
		/// catalogue simply cannot report an expiry it may well have. A figure whose coverage is
		/// unknown invites the reader to treat it as complete.
		/// </remarks>
		int ExpiryTracked,
		decimal ApprovalThreshold);

	public sealed class InventoryBoardService
	{
		private readonly CrossDbContext _db;
		public InventoryBoardService(CrossDbContext db) { _db = db; }

		/// <summary>How far ahead counts as "about to expire".</summary>
		/// <remarks>
		/// A CONSTANT, AND SAID OUT LOUD WHEREVER THE FIGURE IS SHOWN. InventorySettings has no such
		/// column, and inventing one would be a schema change nobody asked for; sixty days is the
		/// usual window a general store orders within. Because it is an assumption and not a setting,
		/// every screen that reports the number also reports the window, so a reader can judge it
		/// instead of trusting it.
		/// </remarks>
		public const int NearExpiryDays = 60;

		/// How many rows of each kind are worth carrying back. A store with ten thousand items has a
		/// low-stock list nobody reads past the top of; the counts are exact, the rows are the worst.
		private const int MaxRows = 400;

		public async Task<InvBoard> BoardAsync(int companyId, DateTime nowUtc, CancellationToken ct = default)
		{
			var today = nowUtc.Date;

			var items = await _db.Items.AsNoTracking()
				.Where(i => i.CompanyID == companyId)
				.Select(i => new { i.ID, i.ItemCode, i.Name, i.NameEn, i.IsActive, i.TrackExpiry })
				.ToListAsync(ct);
			var itemById = items.ToDictionary(i => i.ID);

			var warehouses = await _db.Warehouses.AsNoTracking()
				.Where(w => w.CompanyID == companyId)
				.Select(w => new { w.ID, w.Code, w.Name, w.NameEn })
				.ToListAsync(ct);
			var whById = warehouses.ToDictionary(w => w.ID);

			var balances = await _db.StockBalances.AsNoTracking()
				.Where(b => b.CompanyID == companyId)
				.Select(b => new { b.ItemId, b.WarehouseId, b.QtyOnHand, b.TotalValue })
				.ToListAsync(ct);

			// Scoped through the ITEM, because the settings row carries no company of its own.
			var itemIds = itemById.Keys.ToList();
			var settings = await _db.ItemWarehouseSettings.AsNoTracking()
				.Where(s => itemIds.Contains(s.ItemId) && (s.ReorderPoint != null || s.MinQty != null))
				.Select(s => new { s.ItemId, s.WarehouseId, s.ReorderPoint, s.MinQty })
				.ToListAsync(ct);
			var levelBy = settings
				.GroupBy(s => (s.ItemId, s.WarehouseId))
				.ToDictionary(g => g.Key, g => g.First().ReorderPoint ?? g.First().MinQty);

			string WhName(int id) => whById.TryGetValue(id, out var w) ? (w.Name ?? w.Code) : "#" + id;
			string WhNameEn(int id) => whById.TryGetValue(id, out var w)
				? DisplayName.Or(w.NameEn, w.Name ?? w.Code) : "#" + id;

			var rows = new List<InvStockRow>();
			foreach (var b in balances)
			{
				if (!itemById.TryGetValue(b.ItemId, out var it)) continue;
				rows.Add(new InvStockRow(
					b.ItemId, it.ItemCode, it.Name, DisplayName.Or(it.NameEn, it.Name),
					b.WarehouseId, WhName(b.WarehouseId), WhNameEn(b.WarehouseId),
					b.QtyOnHand, levelBy.GetValueOrDefault((b.ItemId, b.WarehouseId)), b.TotalValue));
			}

			// ---- expiry: what is LEFT of each batch, then how long it has ---------------------------
			var batchSums = await _db.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == companyId && m.BatchId != null)
				.GroupBy(m => new { m.ItemId, m.WarehouseId, m.BatchId })
				.Select(g => new { g.Key.ItemId, g.Key.WarehouseId, g.Key.BatchId, Qty = g.Sum(m => m.Direction * m.QtyBase) })
				.Where(x => x.Qty > 0)
				.ToListAsync(ct);

			var batchIds = batchSums.Select(s => s.BatchId!.Value).Distinct().ToList();
			var batches = await _db.StockBatches.AsNoTracking()
				.Where(b => b.CompanyID == companyId && batchIds.Contains(b.ID) && b.ExpiryDate != null)
				.Select(b => new { b.ID, b.BatchNo, b.ExpiryDate })
				.ToListAsync(ct);
			var batchById = batches.ToDictionary(b => b.ID);

			var expiry = new List<InvExpiryRow>();
			foreach (var s in batchSums)
			{
				if (!batchById.TryGetValue(s.BatchId!.Value, out var b)) continue;
				if (!itemById.TryGetValue(s.ItemId, out var it)) continue;
				int days = (int)(b.ExpiryDate!.Value.Date - today).TotalDays;
				if (days > NearExpiryDays) continue;   // nothing to say about a batch with a year left
				expiry.Add(new InvExpiryRow(
					s.ItemId, it.ItemCode, it.Name, DisplayName.Or(it.NameEn, it.Name),
					s.WarehouseId, WhName(s.WarehouseId), WhNameEn(s.WarehouseId),
					b.BatchNo, b.ExpiryDate!.Value.Date, s.Qty, days));
			}

			// ---- what is waiting on somebody's decision ----------------------------------------------
			//
			// NOT "transfers in transit": TransferAsync posts in one step, so no transfer is ever
			// half-done. What really waits here is a document that crossed the approval threshold,
			// which is the only queue this module has — and the same queue an assistant's own
			// transfer lands in when it is big enough.
			var pending = await _db.InventoryApprovals.AsNoTracking()
				.Where(a => a.CompanyID == companyId && a.Status == "Pending")
				.OrderBy(a => a.RequestedAt)
				.Select(a => new InvPendingRow(a.ID, a.DocType, a.Amount, a.RequestedAt))
				.ToListAsync(ct);

			var threshold = await _db.InventorySettings.AsNoTracking()
				.Where(s => s.CompanyID == companyId)
				.Select(s => s.ApprovalThreshold)
				.FirstOrDefaultAsync(ct);

			return new InvBoard(
				Rows: rows.OrderBy(r => r.Out ? 0 : r.Low ? 1 : 2)
						  .ThenByDescending(r => r.Short ?? 0)
						  .Take(MaxRows).ToList(),
				Expiry: expiry.OrderBy(e => e.DaysLeft).Take(MaxRows).ToList(),
				Pending: pending,
				WarehouseNames: warehouses.ToDictionary(w => w.ID, w => w.Name ?? w.Code),
				TotalValue: balances.Sum(b => b.TotalValue),
				NearDays: NearExpiryDays,
				ItemCount: items.Count(i => i.IsActive),
				ExpiryTracked: items.Count(i => i.IsActive && i.TrackExpiry),
				ApprovalThreshold: threshold);
		}

		/// <summary>How much of an item's stock in a warehouse sits on no batch at all.</summary>
		/// <remarks>
		/// ASKED BEFORE A PLAN SAYS "READY", because StockService refuses exactly this and refusing
		/// AFTER somebody has confirmed is the worst moment to do it. An expiry-tracked item whose
		/// stock was never entered against a batch cannot be issued — FEFO has nothing to allocate
		/// from — and the plan that does not check it shows a filled-in transfer, takes a
		/// confirmation, and only then reports a data problem that was true the whole time.
		///
		/// Returns zero for an item that is not expiry-tracked: there is nothing to be unbatched.
		/// </remarks>
		public async Task<decimal> UnbatchedAsync(int companyId, int itemId, int warehouseId, CancellationToken ct = default)
		{
			var tracks = await _db.Items.AsNoTracking()
				.Where(i => i.ID == itemId && i.CompanyID == companyId)
				.Select(i => i.TrackExpiry).FirstOrDefaultAsync(ct);
			if (!tracks) return 0m;

			var onHand = await _db.StockBalances.AsNoTracking()
				.Where(b => b.CompanyID == companyId && b.ItemId == itemId && b.WarehouseId == warehouseId)
				.SumAsync(b => (decimal?)b.QtyOnHand, ct) ?? 0m;

			var batched = await _db.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == companyId && m.ItemId == itemId
							&& m.WarehouseId == warehouseId && m.BatchId != null)
				.SumAsync(m => (decimal?)(m.Direction * m.QtyBase), ct) ?? 0m;

			return Math.Max(0m, onHand - batched);
		}

		/// <summary>Every balance row, unclipped — what the counts are taken from.</summary>
		/// <remarks>
		/// BoardAsync clips its lists to the worst few hundred because nobody reads further. A COUNT
		/// taken from a clipped list is wrong, so anything that counts calls this instead of
		/// Length-ing the rows it was handed.
		/// </remarks>
		public async Task<(int outOfStock, int low, int unmeasured)> CountsAsync(int companyId, CancellationToken ct = default)
		{
			var itemIds = await _db.Items.AsNoTracking().Where(i => i.CompanyID == companyId).Select(i => i.ID).ToListAsync(ct);
			var balances = await _db.StockBalances.AsNoTracking()
				.Where(b => b.CompanyID == companyId)
				.Select(b => new { b.ItemId, b.WarehouseId, b.QtyOnHand }).ToListAsync(ct);
			var levels = (await _db.ItemWarehouseSettings.AsNoTracking()
					.Where(s => itemIds.Contains(s.ItemId) && (s.ReorderPoint != null || s.MinQty != null))
					.Select(s => new { s.ItemId, s.WarehouseId, s.ReorderPoint, s.MinQty }).ToListAsync(ct))
				.GroupBy(s => (s.ItemId, s.WarehouseId))
				.ToDictionary(g => g.Key, g => g.First().ReorderPoint ?? g.First().MinQty);

			int outOf = 0, low = 0, unmeasured = 0;
			foreach (var b in balances)
			{
				var lvl = levels.GetValueOrDefault((b.ItemId, b.WarehouseId));
				if (b.QtyOnHand <= 0) outOf++;
				else if (lvl is decimal r && b.QtyOnHand <= r) low++;
				if (lvl == null) unmeasured++;
			}
			return (outOf, low, unmeasured);
		}
	}
}
