using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 0b — the dental work's consumables leave the dental store (from the system review: "dental consumables
	// are free text; no stock deduction, no cost of goods"). Nothing new is invented: a dental procedure is a catalogue
	// service, so it names its kit in the SAME table the theatre uses (HospitalProcedureKits: a bundle item whose bill of
	// materials lists the consumables), and the kit leaves through HospitalKitStock — the one place a kit becomes stock
	// movements (IBomExplosionService explodes it, IStockService writes each component, costed to its category's
	// cost-of-goods account). The dental store is the clinic's unit setting (HospitalUnitKits, unit "Dental").
	//   · when a plan line is done, its kit leaves once (KitIssuedAt claims it under the transaction);
	//   · a short store never undoes the work: the line stays "kit not issued", with the reason, and is issued from the plan
	//     once the store is stocked;
	//   · a line UNDONE (H184) gives its kit back: the same components come back in at the exact cost they left at, against
	//     the same cost-of-goods accounts — a reversal, not a deletion;
	//   · the consumables are not charged to the patient: the procedure's fee covers them; the stock and its cost were missing.
	// ==========================================================================================
	public static class HospitalDentalKitRules
	{
		public const string MovementSource = "HospitalDental";
		public const string ReturnSource = "HospitalDentalReturn";
		public const string AlreadyIssued = "This work's kit has already left the store";
		public const string NotDone = "The kit is issued when the work is done";
		public const string NoKit = "This procedure has no kit set";
		public const string NoStore = "Choose the dental store first";
		public const string NoComponents = "The kit item has no components (Inventory › the item's BOM)";

		/// Why this line's kit cannot leave the store now, or null.
		public static string? IssueRefusal(string lineStatus, DateTime? issuedAt, bool hasKit, bool hasStore, int lines)
		{
			if (issuedAt != null) return AlreadyIssued;
			if (lineStatus != HospitalDentalLineStatus.Completed) return NotDone;
			if (!hasKit) return NoKit;
			if (!hasStore) return NoStore;
			if (lines == 0) return NoComponents;
			return null;
		}

		/// What still has to come back for a line: per item, the quantity that left minus what already came back, at the
		/// average cost it left at (value-exact: the remaining value over the remaining quantity).
		public static IReadOnlyList<(int ItemId, int WarehouseId, decimal Qty, decimal UnitCost)> ToReturn(
			IEnumerable<(int ItemId, int WarehouseId, short Direction, decimal Qty, decimal Value)> moves)
		{
			return moves.GroupBy(m => (m.ItemId, m.WarehouseId)).Select(g =>
			{
				decimal outQ = g.Where(m => m.Direction < 0).Sum(m => m.Qty), outV = g.Where(m => m.Direction < 0).Sum(m => m.Value);
				decimal inQ = g.Where(m => m.Direction > 0).Sum(m => m.Qty), inV = g.Where(m => m.Direction > 0).Sum(m => m.Value);
				decimal q = outQ - inQ, v = outV - inV;
				return (g.Key.ItemId, g.Key.WarehouseId, q, q > 0 ? Math.Round(v / q, 4, MidpointRounding.AwayFromZero) : 0m);
			}).Where(r => r.Item3 > 0).ToList();
		}
	}

	/// A dental line's kit as the plan shows it.
	public sealed record HospitalDentalKitCell(int LineId, DateTime? IssuedAt, bool HasKit);

	public sealed class HospitalDentalKitService
	{
		public const string NoTables = "The dental kit columns are not created yet (hospital_dental_p0b_kits.sql)";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IBomExplosionService _bom;
		private readonly IStockService _stock;

		public HospitalDentalKitService(CrossDbContext db, IHospitalAccessService access, IBomExplosionService bom, IStockService stock)
		{ _db = db; _access = access; _bom = bom; _stock = stock; }

		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208 or 547;

		/// The dental store (the clinic's unit setting), or null.
		public async Task<int?> StoreAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return await _db.Set<HospitalUnitKit>().AsNoTracking().Where(k => k.CompanyId == ctx.CompanyId && k.Unit == HospitalKitUnits.Dental).Select(k => k.StoreWarehouseId).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return null; }
		}

		/// The dental procedures with the kit each names (the settings card).
		public async Task<IReadOnlyList<(int ServiceId, string Code, string Name, string NameEn, int? KitItemId)>> ProcedureKitsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var rows = await (from p in _db.Set<HospitalDentalProcedure>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId)
							  join s in _db.HospitalServices.AsNoTracking() on p.ServiceId equals s.ID
							  join k0 in _db.Set<HospitalProcedureKit>().AsNoTracking().Where(k => k.CompanyId == ctx.CompanyId) on p.ServiceId equals k0.ServiceId into kk
							  from k in kk.DefaultIfEmpty()
							  orderby s.Code
							  select new { s.ID, s.Code, s.Name, s.NameEn, Kit = k == null ? (int?)null : k.KitItemId }).ToListAsync(ct);
			return rows.Select(r => (r.ID, r.Code, r.Name, r.NameEn ?? r.Name, r.Kit)).ToList();
		}

		/// Each listed line's kit state (lines of a plan), empty when the column is not there yet.
		public async Task<IReadOnlyDictionary<int, HospitalDentalKitCell>> CellsAsync(BusinessContext ctx, IReadOnlyCollection<int> lineIds, CancellationToken ct = default)
		{
			if (lineIds.Count == 0) return new Dictionary<int, HospitalDentalKitCell>();
			try
			{
				var kits = _db.Set<HospitalProcedureKit>().Where(k => k.CompanyId == ctx.CompanyId).Select(k => k.ServiceId);
				var rows = await _db.Set<HospitalDentalPlanLine>().AsNoTracking().Where(l => l.CompanyId == ctx.CompanyId && lineIds.Contains(l.ID))
					.Select(l => new { l.ID, l.KitIssuedAt, HasKit = kits.Contains(l.ServiceId) }).ToListAsync(ct);
				return rows.ToDictionary(r => r.ID, r => new HospitalDentalKitCell(r.ID, r.KitIssuedAt, r.HasKit));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new Dictionary<int, HospitalDentalKitCell>(); }
		}

		/// The dental store (`manage`).
		public async Task<HospitalResult> SetStoreAsync(BusinessContext ctx, int? warehouseId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			if (warehouseId is int w && !await _db.Warehouses.AnyAsync(x => x.ID == w && x.CompanyID == ctx.CompanyId && x.IsActive, ct)) return HospitalResult.Fail("not_found");
			try
			{
				var row = await _db.Set<HospitalUnitKit>().FirstOrDefaultAsync(k => k.CompanyId == ctx.CompanyId && k.Unit == HospitalKitUnits.Dental, ct)
					?? _db.Set<HospitalUnitKit>().Add(new HospitalUnitKit { CompanyId = ctx.CompanyId, Unit = HospitalKitUnits.Dental }).Entity;
				row.StoreWarehouseId = warehouseId; row.UpdatedAt = nowUtc;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException s && Missing(s)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoTables); }
		}

		/// A done line's kit leaves the dental store: every component, or none (one transaction), once.
		/// Who did the work (`consult`) or the store's keepers (`pharmacy` / `manage`) may issue it.
		public async Task<HospitalResult> IssueAsync(BusinessContext ctx, int lineId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct) && !await Can(ctx, HospitalActions.Pharmacy, ct) && !await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var line = await _db.Set<HospitalDentalPlanLine>().AsNoTracking().Where(l => l.ID == lineId && l.CompanyId == ctx.CompanyId)
					.Select(l => new { l.ID, l.Status, l.ServiceId, l.KitIssuedAt, l.Tooth }).FirstOrDefaultAsync(ct);
				if (line == null) return HospitalResult.Fail("not_found");
				var kitId = await _db.Set<HospitalProcedureKit>().AsNoTracking().Where(k => k.CompanyId == ctx.CompanyId && k.ServiceId == line.ServiceId).Select(k => (int?)k.KitItemId).FirstOrDefaultAsync(ct);
				var store = await StoreAsync(ctx, ct);
				var lines = kitId is int kid ? await HospitalKitStock.LinesAsync(_db, _bom, ctx.CompanyId, kid, store, ct) : Array.Empty<HospitalKitLine>();
				if (HospitalDentalKitRules.IssueRefusal(line.Status, line.KitIssuedAt, kitId != null, store != null, lines.Count) is string why) return HospitalResult.Fail(why);
				var (noCogs, cogs) = await HospitalKitStock.CostAccountsAsync(_db, ctx.CompanyId, lines, ct);
				if (noCogs != null) return noCogs;
				if (HospitalKitStock.ShortRefusal(lines, 1) is { } shortOf) return shortOf;

				await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
				int claimed = await _db.Set<HospitalDentalPlanLine>().Where(l => l.ID == lineId && l.CompanyId == ctx.CompanyId && l.KitIssuedAt == null && l.Status == HospitalDentalLineStatus.Completed)
					.ExecuteUpdateAsync(u => u.SetProperty(l => l.KitIssuedAt, nowUtc), ct);
				if (claimed != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(HospitalDentalKitRules.AlreadyIssued); }
				if (await HospitalKitStock.PostAsync(_stock, ctx.CompanyId, lines, cogs, store!.Value, 1, HospitalDentalKitRules.MovementSource, lineId,
					"Dental kit, plan line " + lineId + (line.Tooth is int t ? " · tooth " + t : ""), userId, nowUtc) is { } refused)
				{ await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return refused; }
				await tx.CommitAsync();
				return HospitalResult.Success(lineId);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoTables); }
		}

		/// H184 undo: the line's kit comes back into the store, inside the CALLER's transaction, at the cost it left at and
		/// against the same cost-of-goods accounts. Null when nothing left or all came back; otherwise the refusal.
		public async Task<HospitalResult?> ReturnInTxAsync(BusinessContext ctx, int lineId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			var moves = await _db.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == ctx.CompanyId && m.SourceId == lineId && (m.SourceType == HospitalDentalKitRules.MovementSource || m.SourceType == HospitalDentalKitRules.ReturnSource))
				.Select(m => new { m.ItemId, m.WarehouseId, m.Direction, m.QtyBase, m.TotalCost }).ToListAsync(ct);
			var back = HospitalDentalKitRules.ToReturn(moves.Select(m => (m.ItemId, m.WarehouseId, m.Direction, m.QtyBase, m.TotalCost)));
			if (back.Count == 0) return null;
			// the counter of each return is the item's category cost-of-goods account, the account an issue charges
			var ids = back.Select(b => b.ItemId).ToList();
			var cats = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.ID) && i.CompanyID == ctx.CompanyId).ToDictionaryAsync(i => i.ID, i => i.ItemCategoryId, ct);
			var catIds = cats.Values.Distinct().ToList();
			var cogs = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => c.CogsAccountId, ct);
			int n = 0;
			foreach (var b in back)
			{
				var counter = cats.TryGetValue(b.ItemId, out var cat) ? cogs.GetValueOrDefault(cat) : null;
				if (counter == null) return HospitalResult.Fail("Map the cost-of-goods account of this item's inventory category first");
				var (ok, error, _) = await _stock.PostMovementAsync(ctx.CompanyId, new MovementRequest
				{
					Date = nowUtc, ItemId = b.ItemId, WarehouseId = b.WarehouseId, Direction = 1, Qty = b.Qty, UnitCostInBase = b.UnitCost,
					SourceType = HospitalDentalKitRules.ReturnSource, SourceId = lineId, SourceLineId = ++n, PostToGl = true, CounterAccountOverride = counter,
					Notes = "Dental kit returned, plan line " + lineId + " undone",
				}, userId);
				if (!ok) return HospitalResult.Fail("The kit could not come back into the store: {0}", error ?? "");
			}
			return null;
		}
	}
}
