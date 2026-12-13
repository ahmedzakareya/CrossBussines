using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ===== QR SELF-ORDERING (guest scans the table code and orders from the phone) =====
	//
	// WHY THIS IS A THIN ORCHESTRATOR, NOT A SECOND ORDER ENGINE. Everything a guest order does — create a
	// dine-in order on a table, price a line through the price list, deduct a modifier's stock, send to the
	// kitchen — already exists on IPosOrderService and runs exactly once there. This service only RESOLVES the
	// opaque table token, GATES on the branch capability, and calls those same methods. It writes NOTHING to GL
	// or stock itself; a guest order settles at the cashier terminal like any other dine-in bill.
	//
	// THE TOKEN IS THE ONLY KEY. The guest endpoint is anonymous, so a request carries no company/branch/table of
	// its own — it carries a RestaurantTable.QrToken, and that token alone decides which table (hence which branch
	// and company) the order lands on. Nothing is read from the query string. A guest can only ADD items and send
	// them to the kitchen; there is no pay, void, discount, or read of another table from here.
	public class SelfOrderContext
	{
		public int CompanyId { get; set; }
		public int BranchId { get; set; }
		public int TableId { get; set; }
		public string TableCode { get; set; } = "";
		public string AreaName { get; set; } = "";
		public string? AreaNameEn { get; set; }
		// Branch naming is INVERTED (Name = English, NameAr = Arabic, no NameEn). Both are carried; the view picks by culture.
		public string BranchName { get; set; } = "";       // ENGLISH
		public string? BranchNameAr { get; set; }           // ARABIC
		public bool Enabled { get; set; }                   // QrOrder capability on this branch
	}

	// One line a guest submitted from the phone.
	public class SelfOrderLineInput
	{
		public int ItemId { get; set; }
		public decimal Qty { get; set; } = 1;
		public List<int>? OptionIds { get; set; }           // chosen modifier options (validated by AddLineAsync)
	}

	// A guest-safe view of the table's order (no prices of other parties, no payment detail beyond the total).
	public class SelfOrderStatusLine { public string Name { get; set; } = ""; public decimal Qty { get; set; } public string? KdsStatus { get; set; } }
	public class SelfOrderStatus
	{
		public int OrderId { get; set; }
		public string Status { get; set; } = "Open";
		public decimal GrandTotal { get; set; }
		public List<SelfOrderStatusLine> Lines { get; set; } = new();
	}

	// A table's QR for the setup screen.
	public class TableQrRow { public int TableId { get; set; } public string TableCode { get; set; } = ""; public string AreaName { get; set; } = ""; public string OrderUrl { get; set; } = ""; public string? QrDataUri { get; set; } }

	public class SelfOrderService
	{
		private readonly CrossDbContext _db;
		private readonly IPosOrderService _orders;
		private readonly IPosSetupService _setup;
		private readonly CrossBuy.BL.Platform.ICompanyScopeHolder _scope;
		public SelfOrderService(CrossDbContext db, IPosOrderService orders, IPosSetupService setup, CrossBuy.BL.Platform.ICompanyScopeHolder scope)
		{ _db = db; _orders = orders; _setup = setup; _scope = scope; }

		// A guest order may add at most this many distinct lines / this much of one item in a single submit.
		// A deliberate backstop on an anonymous endpoint — a real table order is well inside these.
		private const int MaxLinesPerSubmit = 40;
		private const decimal MaxQtyPerLine = 50m;

		// Resolve an opaque table token → the table, its branch and company, and whether the branch has QR ordering on.
		public async Task<SelfOrderContext?> ResolveAsync(string? token)
		{
			if (string.IsNullOrWhiteSpace(token)) return null;
			var t = token.Trim();
			var row = await (from tb in _db.RestaurantTables.AsNoTracking()
							 join a in _db.DiningAreas.AsNoTracking() on tb.DiningAreaId equals a.ID
							 join b in _db.Branches.AsNoTracking() on a.BranchId equals b.ID
							 where tb.QrToken == t && tb.IsActive
							 select new { tb.ID, TableCode = tb.Code, AreaName = a.Name, a.NameEn, BranchId = b.ID, b.CompanyID, BranchName = b.Name, BranchNameAr = b.NameAr })
							.FirstOrDefaultAsync();
			if (row == null) return null;
			var ctx = new SelfOrderContext
			{
				CompanyId = row.CompanyID, BranchId = row.BranchId, TableId = row.ID,
				TableCode = row.TableCode, AreaName = row.AreaName ?? "", AreaNameEn = row.NameEn,
				BranchName = row.BranchName ?? "", BranchNameAr = row.BranchNameAr,
			};
			ctx.Enabled = await _setup.IsCapabilityEnabledAsync(row.BranchId, "QrOrder");

			// PIN the company scope to the token's company so the EF company query filters (on Item, Customer, …)
			// return THIS branch's catalogue on an otherwise anonymous request. The tables/areas/branch read above
			// are deliberately unfiltered, so the company is known before anything filtered is touched. Pinning sets
			// AllowsCrossCompany = false, so reads AND writes stay confined to this one company — strictly narrower
			// than the storefront's public-catalog bypass, and resolved from physical possession of the table code.
			// Only on a truly anonymous scope: an authenticated admin (the setup page) already has its own scope.
			if (!_scope.IsResolved) _scope.Set(row.CompanyID, row.BranchId);
			return ctx;
		}

		// The branch's cashier menu (groups + items + prices) — the SAME assembly the terminal uses. The guest sees
		// only what the admin placed on the quick menu, nothing else from the catalogue.
		public Task<List<PosQuickMenuGroupDto>> GetMenuAsync(SelfOrderContext ctx) =>
			_setup.GetQuickMenuAsync(ctx.CompanyId, ctx.BranchId);

		// The add-time modifier chooser for one item (reused from the cashier path).
		public Task<List<ModChooserGroupDto>> GetItemModifiersAsync(SelfOrderContext ctx, int itemId) =>
			_orders.GetItemModifiersAsync(ctx.CompanyId, itemId);

		// Place a guest order: find (or open) the table's dine-in order, add the chosen lines through the existing
		// order engine, then send them to the kitchen so they appear on the KDS and the floor immediately.
		public async Task<(bool ok, string? error, int orderId)> PlaceAsync(string? token, List<SelfOrderLineInput> lines)
		{
			var ctx = await ResolveAsync(token);
			if (ctx == null) return (false, "الرمز غير صالح", 0);
			if (!ctx.Enabled) return (false, "الطلب الذاتي غير مُفعّل في هذا الفرع", 0);
			lines = (lines ?? new()).Where(l => l.ItemId > 0 && l.Qty > 0).ToList();
			if (lines.Count == 0) return (false, "السلة فارغة", 0);
			if (lines.Count > MaxLinesPerSubmit) return (false, "عدد الأصناف كبير جدًا", 0);

			// Only items that are actually on this branch's menu may be ordered — the token does not open the whole catalogue.
			var menu = await _setup.GetQuickMenuAsync(ctx.CompanyId, ctx.BranchId);
			var allowed = menu.SelectMany(g => g.Items).Select(i => i.ItemId).ToHashSet();
			if (lines.Any(l => !allowed.Contains(l.ItemId))) return (false, "صنف غير متاح في القائمة", 0);

			// ALL-OR-NOTHING. A guest submit that fails halfway (e.g. a required modifier not chosen) must leave the
			// table exactly as it was — never an empty open order that lights the table up with no bill behind it.
			// The inner order-engine calls JOIN this ambient transaction; returning before CommitAsync rolls them back.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);

			// Add to the table's current open order, or open a fresh dine-in order on the table.
			int? orderId = await _orders.GetOpenOrderByTableAsync(ctx.CompanyId, ctx.BranchId, ctx.TableId);
			bool created = false;
			if (orderId == null)
			{
				var (cok, cerr, oid) = await _orders.CreateOrderAsync(ctx.CompanyId, ctx.BranchId, "Dine-in", ctx.TableId, null);
				if (!cok) return (false, cerr, 0);
				orderId = oid; created = true;
			}

			foreach (var l in lines)
			{
				var qty = Math.Min(l.Qty, MaxQtyPerLine);
				var (aok, aerr) = await _orders.AddLineAsync(ctx.CompanyId, orderId.Value, l.ItemId, qty, l.OptionIds);
				if (!aok) return (false, aerr, 0);   // tx disposes unCommitted → the empty order and any added line roll back
			}

			// Mark a freshly-opened order as a self-order so the floor/cashier can see where it came from.
			if (created)
				await _orders.SetOrderNoteAsync(ctx.CompanyId, orderId.Value, "طلب ذاتي (QR) — طاولة " + ctx.TableCode);

			// Fire to the kitchen — the point of self-ordering is that the KDS sees it at once.
			var (sok, serr, _) = await _orders.SendToKitchenAsync(ctx.CompanyId, orderId.Value);
			if (!sok) return (false, serr, 0);

			await tx.CommitAsync();
			return (true, null, orderId.Value);
		}

		// A guest-safe status of the table's order. Verifies the order really belongs to THIS token's table —
		// a tampered order id cannot read another table's bill.
		public async Task<SelfOrderStatus?> StatusAsync(string? token, int orderId)
		{
			var ctx = await ResolveAsync(token);
			if (ctx == null) return null;
			var o = await _orders.GetOrderAsync(ctx.CompanyId, orderId);
			if (o == null || o.TableId != ctx.TableId) return null;
			return new SelfOrderStatus
			{
				OrderId = o.Id, Status = o.Status, GrandTotal = o.GrandTotal,
				Lines = o.Lines.Select(l => new SelfOrderStatusLine { Name = l.Name, Qty = l.Qty, KdsStatus = l.KdsStatus }).ToList(),
			};
		}

		// ===== Setup side (admin, authorized) =====

		// Ensure every ACTIVE table in the branch has a QR token (older tables created before QR may have none).
		// Returns how many were generated. Idempotent.
		public async Task<int> EnsureBranchTableTokensAsync(int branchId)
		{
			var areaIds = await _db.DiningAreas.Where(a => a.BranchId == branchId).Select(a => a.ID).ToListAsync();
			var tables = await _db.RestaurantTables.Where(t => areaIds.Contains(t.DiningAreaId) && t.IsActive && (t.QrToken == null || t.QrToken == "")).ToListAsync();
			foreach (var t in tables) t.QrToken = Guid.NewGuid().ToString("N").Substring(0, 16);
			if (tables.Count > 0) await _db.SaveChangesAsync();
			return tables.Count;
		}

		// All active tables of the branch with their guest order URL + an embedded QR image, for the setup/print page.
		public async Task<List<TableQrRow>> GetTableQrsAsync(int branchId, string baseUrl)
		{
			await EnsureBranchTableTokensAsync(branchId);
			var rows = await (from t in _db.RestaurantTables.AsNoTracking()
							  join a in _db.DiningAreas.AsNoTracking() on t.DiningAreaId equals a.ID
							  where a.BranchId == branchId && t.IsActive
							  orderby a.Sort, t.Code
							  select new { t.ID, t.Code, Area = a.Name, t.QrToken }).ToListAsync();
			var b = (baseUrl ?? "").TrimEnd('/');
			return rows.Select(r =>
			{
				var url = b + "/order/" + r.QrToken;
				return new TableQrRow
				{
					TableId = r.ID, TableCode = r.Code, AreaName = r.Area ?? "", OrderUrl = url,
					QrDataUri = CrossBuy.BL.Reporting.ReportQrCode.DataUri(url, CrossBuy.BL.Reporting.ReportQrEcc.Q, 6),
				};
			}).ToList();
		}
	}
}
