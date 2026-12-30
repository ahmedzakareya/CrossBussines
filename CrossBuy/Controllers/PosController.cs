using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using QRCoder;

namespace CrossBuy.Controllers
{
	// Operations platform (POS) — SETUP only (activity type + capabilities, sales warehouse, dining areas,
	// kitchen stations, table floor plan + QR). No cashier here — that's a later phase. Configuration only: no GL/stock.
	[SessionValidation]
	public partial class PosController : Controller
	{
		// COMPANY RESOLUTION — replaces `private const int co = 1;`
		//
		// WHAT THE CONSTANT DID. Every read, write, report and lookup on this controller named company 1,
		// whoever was signed in. That is not a display bug: PostMovementAsync, TransferAsync, WriteOffAsync,
		// PostCountAsync, PostLandedCostAsync, the whole ManufService write surface and the item / category /
		// unit / warehouse creators all received the literal, so another tenant's stock and work orders were
		// readable AND writable from any session.
		//
		// WHY AN ACTION FILTER AND A PLAIN PROPERTY, rather than `await CompanyIdAsync()` at each call site.
		// Resolution is async, but the company is needed inside LINQ lambdas, projections, expression-bodied
		// actions and sync helpers, and `await` is illegal in a non-async lambda — doing it inline produced 138
		// CS4034 errors. Resolving ONCE in OnActionExecutionAsync, before the action body runs, makes the value
		// an ordinary int that every one of those places can read. It is also one resolution per request instead
		// of one per call site.
		//
		// FAIL CLOSED. `co` is 0 when nothing resolves, and 0 is a company id no row can hold — so every
		// downstream `CompanyId == companyId` predicate matches nothing, for reads AND for the row lookups the
		// writes perform. That is the floor beneath every action, reached without the action having to remember
		// to check. CompanyRefusedView/Json are for actions that additionally want to say so out loud.
		private int? _companyId;

		/// The resolved company for this request. 0 when none resolves — never 1, never a fallback.
		private int co => _companyId ?? 0;

		public override async Task OnActionExecutionAsync(
			Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context,
			Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
		{
			if (!_companyId.HasValue)
			{
				var scope = await _company.ResolveAsync();
				_companyId = scope.Ok ? scope.CompanyId : 0;
			}
			await next();
		}

		/// Page-shaped refusal, matching what InvPerm already does to a denied page request.
		private IActionResult CompanyRefusedView()
		{
			TempData["Err"] = "The company for this session could not be determined";
			return RedirectToAction("Index", "Home");
		}

		/// Endpoint-shaped refusal for the JSON actions these controllers expose.
		private IActionResult CompanyRefusedJson() =>
			Json(new { ok = false, error = "no_company_resolved" });
		private readonly IPosSetupService _pos;
		private readonly IWarehouseService _warehouses;
		private readonly CrossDbContext _context;
		private readonly IPosOrderService _orders;       // POS-A: shared floor builder (reused from the cashier)
		private readonly IReceivableService _receivables; // POS-A: shared customer search/add (reused from the cashier POS-4e)
		// D1 Wave 1: the REAL POS role check (over BranchUserRoles — the documented POS exception) and the
		// validated company source (CORRECTION-005). PosLaneActivityGuard is a lane guard and is NOT authorization.
		private readonly PosAccessService _posAccess;
		private readonly CrossBuy.BL.Platform.IRequestCompanyResolver _company;
		private readonly CrossBuy.BL.Platform.IBusinessContextAccessor _businessContexts;
		private readonly AccountingAccessService _accounting;
		private readonly ICurrencyRounding _rounding;              // report currency precision
		private readonly IPosSalesAnalytics _analytics;           // shared per-item sales/COGS — same source the hyper reports read
		private readonly SelfOrderService _selfOrder;             // QR self-ordering — table QR setup page
		private readonly IGiftCardService _giftCards;             // gift cards / stored value
		private readonly IStringLocalizer<CrossBuy.SharedResources> L;
		public PosController(IPosSetupService pos, IWarehouseService warehouses, CrossDbContext context, IPosOrderService orders, IReceivableService receivables,
			PosAccessService posAccess, CrossBuy.BL.Platform.IRequestCompanyResolver company,
			CrossBuy.BL.Platform.IBusinessContextAccessor businessContexts, AccountingAccessService accounting,
			IStringLocalizer<CrossBuy.SharedResources> localizer, ICurrencyRounding rounding, IPosSalesAnalytics analytics, SelfOrderService selfOrder, IGiftCardService giftCards)
		{ _pos = pos; _warehouses = warehouses; _context = context; _orders = orders; _receivables = receivables; L = localizer; _posAccess = posAccess; _company = company; _businessContexts = businessContexts; _accounting = accounting; _rounding = rounding; _analytics = analytics; _selfOrder = selfOrder; _giftCards = giftCards; }
		// =====================================================================================
		// STAGE 1 BATCH D1 WAVE 1 — THE POS ADMIN GATE
		//
		// This is the POS SETUP/ADMIN controller, not the cashier lane. Before this wave its shift, production and
		// customer actions carried [HttpPost][ValidateAntiForgeryToken] and nothing else, with the company from the
		// `co` constant. So any signed-in employee could open and close shifts (closing posts a cash
		// VARIANCE journal), run branch production (which MOVES STOCK), and create customers.
		//
		// It asks `IPosAccessService.CanAsync`, which reads the assigned `BranchUserRoles` — the DOCUMENTED PERMANENT
		// POS EXCEPTION, preserved rather than replaced. `PosLaneActivityGuard` is not consulted as authorization,
		// because it checks a branch's lane activity and no role.
		//
		// `branchId` arrives on the request, so it is NOT trusted: it is passed as the PermissionTarget's branch and
		// the POS service decides whether this employee holds a role AT THAT BRANCH. A branch the caller has no role
		// at therefore denies, which is the cross-branch case.
		private sealed class PosGate { public bool Ok; public int CompanyId; public int? EmployeeId; }

		private async Task<PosGate> PosGateAsync(string action, int branchId, bool requireAccountingPost = false)
		{
			if (branchId <= 0) return new PosGate();

			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return new PosGate();

			var ctx = await _businessContexts.TryGetCurrentAsync();
			if (ctx == null) return new PosGate();

			if (!await _posAccess.CanAsync(ctx, action, new CrossBuy.Models.Platform.PermissionTarget { BranchId = branchId })) return new PosGate();

			if (requireAccountingPost && !await _accounting.CanAsync(ctx, "post")) return new PosGate();

			return new PosGate { Ok = true, CompanyId = scope.CompanyId, EmployeeId = scope.EmployeeId };
		}

		// SYSTEM-GAPS-MASTER §10 0.2: the writes that belong to no branch - the company's modifier catalogue and a
		// sync conflict - had no gate at all, so any signed-in employee could change extra prices and what a
		// modifier deducts from stock. They now ask the SAME service the same action, at module level (no branch
		// named): a POS estate administrator of this company, or a POS manager.
		private async Task<PosGate> PosCompanyGateAsync(string action)
		{
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return new PosGate();
			var ctx = await _businessContexts.TryGetCurrentAsync();
			if (ctx == null) return new PosGate();
			if (!await _posAccess.CanAsync(ctx, action, null)) return new PosGate();
			return new PosGate { Ok = true, CompanyId = scope.CompanyId, EmployeeId = scope.EmployeeId };
		}

		private IActionResult PosDenied(string redirectAction, object? routeValues = null)
		{
			TempData["PosErr"] = L["You do not have permission to perform this action"].Value;
			return RedirectToAction(redirectAction, routeValues);
		}


		// ==================== MENU ENGINEERING (restaurant report) ====================
		// Classifies every item SOLD in the period by POPULARITY (quantity) × PROFITABILITY (margin %) into the
		// four classic quadrants — Star / Plowhorse / Puzzle / Dog — so the owner sees which dishes to promote,
		// reprice, reposition or drop. It reads the SAME settled-sales + COGS source the hyper item-margin
		// report uses (IPosSalesAnalytics), so a dish's numbers never disagree between two screens. Read-only.
		public class MenuEngRow
		{
			public int ItemId { get; set; }
			public string ItemName { get; set; } = "";
			public string CategoryName { get; set; } = "";
			public decimal Qty { get; set; }
			public decimal Revenue { get; set; }
			public decimal Cogs { get; set; }
			public decimal? Margin { get; set; }       // null when cost is un-posted (unknown, never 0)
			public decimal? MarginPct { get; set; }
			public string Status { get; set; } = "";   // Unposted | Costed | ZeroCost
			public string Quadrant { get; set; } = "";  // Star | Plowhorse | Puzzle | Dog | Unknown
		}

		public async Task<IActionResult> MenuEngineering(int? branchId = null, DateTime? from = null, DateTime? to = null)
		{
			if (co == 0) return CompanyRefusedView();
			var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
			var toDay = (to ?? DateTime.Today).Date; var toExcl = toDay.AddDays(1);
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			// the restaurant/cafe branches of this company (the lanes the restaurant POS serves; no-activity included)
			var branches = await _context.Branches.AsNoTracking()
				.Where(b => b.CompanyID == co && (b.ActivityPresetCode == "Restaurant" || b.ActivityPresetCode == "Cafe" || b.ActivityPresetCode == null))
				.OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync();
			var branchIds = branchId != null ? new List<int> { branchId.Value } : branches.Select(b => b.ID).ToList();

			int dp = await _rounding.DecimalsAsync(co, null);
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			var core = branchIds.Count == 0 ? new List<ItemSalesRow>() : await _analytics.ItemSalesAsync(co, branchIds, f, toExcl);

			var rows = core.Select(a =>
			{
				decimal margin = a.RevenueFunc - a.Cogs;
				bool known = a.Status != "Unposted";
				return new MenuEngRow
				{
					ItemId = a.ItemId, ItemName = a.ItemName, CategoryName = a.CategoryName,
					Qty = a.Qty, Revenue = R(a.RevenueFunc), Cogs = R(a.Cogs),
					Margin = known ? R(margin) : (decimal?)null,
					MarginPct = (known && a.RevenueFunc != 0m) ? Math.Round(margin / a.RevenueFunc * 100m, 1) : (decimal?)null,
					Status = a.Status,
				};
			}).ToList();

			// Thresholds: an item is POPULAR if its qty ≥ the average, PROFITABLE if its margin% ≥ the average.
			// Profitability averages over costed items only, because an un-posted item's margin is unknown.
			var costed = rows.Where(r => r.MarginPct != null).ToList();
			decimal avgQty = rows.Count > 0 ? rows.Average(r => r.Qty) : 0m;
			decimal avgPct = costed.Count > 0 ? costed.Average(r => r.MarginPct!.Value) : 0m;
			foreach (var r in rows)
			{
				if (r.MarginPct == null) { r.Quadrant = "Unknown"; continue; }
				bool pop = r.Qty >= avgQty, prof = r.MarginPct.Value >= avgPct;
				r.Quadrant = pop ? (prof ? "Star" : "Plowhorse") : (prof ? "Puzzle" : "Dog");
			}

			ViewBag.Rows = rows.OrderByDescending(r => r.Revenue).ToList();
			ViewBag.Branches = branches.Select(b => new { b.ID, Name = isAr ? (string.IsNullOrWhiteSpace(b.NameAr) ? b.Name : b.NameAr) : b.Name }).ToList();
			ViewBag.BranchId = branchId; ViewBag.From = f; ViewBag.To = toDay; ViewBag.Dp = dp;
			ViewBag.Star = rows.Count(r => r.Quadrant == "Star"); ViewBag.Plow = rows.Count(r => r.Quadrant == "Plowhorse");
			ViewBag.Puzzle = rows.Count(r => r.Quadrant == "Puzzle"); ViewBag.Dog = rows.Count(r => r.Quadrant == "Dog");
			ViewBag.AnyUnposted = rows.Any(r => r.Status == "Unposted");
			return View("~/Views/Pos/MenuEngineering.cshtml");
		}

		// ==================== FLOOR SERVICE REPORT (restaurant) ====================
		// Who served, how much they sold, and how fast tables turn — from data the order already carries:
		// CashierUserId (the employee who opened/ran the bill = the server) and OpenedAt→ClosedAt (the table's
		// turn time for dine-in). No schema, no change to the cashier flow — a pure read of settled orders.
		public class ServerRow
		{
			public int EmployeeId { get; set; }
			public string Name { get; set; } = "";
			public int Orders { get; set; }
			public decimal Revenue { get; set; }
			public decimal AvgCheck { get; set; }
			public int Guests { get; set; }
		}

		public async Task<IActionResult> ServiceReport(int? branchId = null, DateTime? from = null, DateTime? to = null)
		{
			if (co == 0) return CompanyRefusedView();
			var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
			var toDay = (to ?? DateTime.Today).Date; var toExcl = toDay.AddDays(1);
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			var branches = await _context.Branches.AsNoTracking()
				.Where(b => b.CompanyID == co && (b.ActivityPresetCode == "Restaurant" || b.ActivityPresetCode == "Cafe" || b.ActivityPresetCode == null))
				.OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync();
			var branchIds = branchId != null ? new List<int> { branchId.Value } : branches.Select(b => b.ID).ToList();

			int dp = await _rounding.DecimalsAsync(co, null);
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);

			var ords = branchIds.Count == 0 ? new List<PosOrderLite>() : await _context.PosOrders.AsNoTracking()
				.Where(o => o.CompanyId == co && branchIds.Contains(o.BranchId) && o.Status == "Paid" && o.ClosedAt >= f && o.ClosedAt < toExcl)
				.Select(o => new PosOrderLite { CashierUserId = o.CashierUserId, GrandTotal = o.GrandTotal, GuestCount = o.GuestCount, TableId = o.TableId, OpenedAt = o.OpenedAt, ClosedAt = o.ClosedAt })
				.ToListAsync();

			var byServer = ords.Where(o => o.CashierUserId != null)
				.GroupBy(o => o.CashierUserId!.Value)
				.Select(g => new { EmpId = g.Key, Orders = g.Count(), Revenue = g.Sum(x => x.GrandTotal), Guests = g.Sum(x => x.GuestCount ?? 0) })
				.ToList();
			var empIds = byServer.Select(s => s.EmpId).ToList();
			var empNames = await _context.Employee.AsNoTracking().Where(e => empIds.Contains(e.ID))
				.ToDictionaryAsync(e => e.ID, e => isAr ? (e.FullName ?? ("#" + e.ID)) : (e.FullNameEn ?? e.FullName ?? ("#" + e.ID)));
			var servers = byServer.Select(s => new ServerRow
			{
				EmployeeId = s.EmpId,
				Name = empNames.TryGetValue(s.EmpId, out var n) ? n : (isAr ? "غير معرّف" : "Unassigned"),
				Orders = s.Orders, Revenue = R(s.Revenue), Guests = s.Guests,
				AvgCheck = s.Orders > 0 ? R(s.Revenue / s.Orders) : 0m,
			}).OrderByDescending(s => s.Revenue).ToList();

			// TABLE TURN TIME — dine-in bills only (a table), and only where the close is genuinely after the open.
			var dine = ords.Where(o => o.TableId != null && o.ClosedAt != null && o.ClosedAt > o.OpenedAt).ToList();
			double? avgTurnMin = dine.Count > 0 ? Math.Round(dine.Average(o => (o.ClosedAt!.Value - o.OpenedAt).TotalMinutes), 1) : (double?)null;

			ViewBag.Servers = servers; ViewBag.AvgTurnMin = avgTurnMin; ViewBag.DineCount = dine.Count;
			ViewBag.TotalOrders = ords.Count; ViewBag.TotalRevenue = R(ords.Sum(o => o.GrandTotal));
			ViewBag.Branches = branches.Select(b => new { b.ID, Name = isAr ? (string.IsNullOrWhiteSpace(b.NameAr) ? b.Name : b.NameAr) : b.Name }).ToList();
			ViewBag.BranchId = branchId; ViewBag.From = f; ViewBag.To = toDay; ViewBag.Dp = dp;
			return View("~/Views/Pos/ServiceReport.cshtml");
		}
		private sealed class PosOrderLite
		{
			public int? CashierUserId { get; set; }
			public decimal GrandTotal { get; set; }
			public int? GuestCount { get; set; }
			public int? TableId { get; set; }
			public DateTime OpenedAt { get; set; }
			public DateTime? ClosedAt { get; set; }
		}

		// ==================== TOP CUSTOMERS (restaurant guest report) ====================
		// Who the real (non-walk-in) customers are, what they spend, when they last came, and their loyalty
		// balance — the first slice of guest-360 from data the system already has. Read-only. Walk-in sales are
		// excluded the same way the loyalty engine excludes them (Customer.NameEn == "POS Walk-in").
		public class CustomerRow
		{
			public int CustomerId { get; set; }
			public string Name { get; set; } = "";
			public string Phone { get; set; } = "";
			public int Orders { get; set; }
			public decimal Spend { get; set; }
			public decimal AvgCheck { get; set; }
			public DateTime? LastVisit { get; set; }
			public long Points { get; set; }
		}

		public async Task<IActionResult> CustomerReport(int? branchId = null, DateTime? from = null, DateTime? to = null)
		{
			if (co == 0) return CompanyRefusedView();
			var f = (from ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
			var toDay = (to ?? DateTime.Today).Date; var toExcl = toDay.AddDays(1);
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			var branches = await _context.Branches.AsNoTracking()
				.Where(b => b.CompanyID == co && (b.ActivityPresetCode == "Restaurant" || b.ActivityPresetCode == "Cafe" || b.ActivityPresetCode == null))
				.OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync();
			var branchIds = branchId != null ? new List<int> { branchId.Value } : branches.Select(b => b.ID).ToList();

			int dp = await _rounding.DecimalsAsync(co, null);
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);

			// settled orders of REAL (non-walk-in) customers, flat; grouped in memory (EF-safe).
			var ords = branchIds.Count == 0 ? new List<CustOrderLite>() : await (
				from o in _context.PosOrders.AsNoTracking()
				join c in _context.Customers.AsNoTracking() on o.CustomerId equals c.ID
				where o.CompanyId == co && branchIds.Contains(o.BranchId) && o.Status == "Paid"
					&& o.ClosedAt >= f && o.ClosedAt < toExcl && c.NameEn != "POS Walk-in"
				select new CustOrderLite { CustomerId = o.CustomerId!.Value, Name = c.Name, Phone = c.Phone, GrandTotal = o.GrandTotal, ClosedAt = o.ClosedAt }
			).ToListAsync();

			var grouped = ords.GroupBy(x => new { x.CustomerId, x.Name, x.Phone })
				.Select(g => new { g.Key.CustomerId, g.Key.Name, g.Key.Phone, Orders = g.Count(), Spend = g.Sum(x => x.GrandTotal), LastVisit = g.Max(x => x.ClosedAt) })
				.ToList();

			var custIds = grouped.Select(g => g.CustomerId).ToList();
			var pts = custIds.Count == 0 ? new Dictionary<int, long>() : await _context.PointsMovements.AsNoTracking()
				.Where(m => m.CompanyID == co && custIds.Contains(m.CustomerId))
				.GroupBy(m => m.CustomerId).Select(g => new { Cid = g.Key, Bal = g.Sum(x => (long?)x.Points) ?? 0L })
				.ToDictionaryAsync(x => x.Cid, x => x.Bal);

			var rows = grouped.Select(g => new CustomerRow
			{
				CustomerId = g.CustomerId,
				Name = string.IsNullOrWhiteSpace(g.Name) ? ("#" + g.CustomerId) : g.Name,
				Phone = g.Phone ?? "",
				Orders = g.Orders, Spend = R(g.Spend), AvgCheck = g.Orders > 0 ? R(g.Spend / g.Orders) : 0m,
				LastVisit = g.LastVisit, Points = pts.TryGetValue(g.CustomerId, out var b) ? b : 0L,
			}).OrderByDescending(r => r.Spend).ToList();

			ViewBag.Rows = rows;
			ViewBag.Branches = branches.Select(b => new { b.ID, Name = isAr ? (string.IsNullOrWhiteSpace(b.NameAr) ? b.Name : b.NameAr) : b.Name }).ToList();
			ViewBag.BranchId = branchId; ViewBag.From = f; ViewBag.To = toDay; ViewBag.Dp = dp;
			ViewBag.TotalCustomers = rows.Count; ViewBag.TotalSpend = R(rows.Sum(r => r.Spend));
			return View("~/Views/Pos/CustomerReport.cshtml");
		}
		private sealed class CustOrderLite
		{
			public int CustomerId { get; set; }
			public string? Name { get; set; }
			public string? Phone { get; set; }
			public decimal GrandTotal { get; set; }
			public DateTime? ClosedAt { get; set; }
		}

		// POS-A2: every restaurant-setup screen shows the unified "Restaurant" sidebar (not the generic Admin menu).
		public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
		{
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Restaurant();
			base.OnActionExecuting(context);
		}

		public static readonly (string key, string ar, string en)[] Capabilities = new[]
		{
			("Tables", "طاولات", "Tables"), ("Kitchen", "مطبخ", "Kitchen"), ("Manufacturing", "تصنيع/وصفات", "Manufacturing"),
			("Modifiers", "إضافات (Modifiers)", "Modifiers"), ("QrOrder", "طلب عبر QR", "QR ordering"),
			("Barcode", "باركود", "Barcode"), ("Weight", "وزن", "Weight"),
		};

		// Company first, then its branches. Branch data carries its own CompanyID (this DB's branches live under
		// several companies), so the admin picks the company, then a branch scoped to it.
		private async Task PopulateBranchesAsync(int? companyId, int? branchId)
		{
			// POS always needs a branch, so only offer companies that actually have one (avoids picking an empty company)
			var branchCompanyIds = await _context.Branches.AsNoTracking().Select(b => b.CompanyID).Distinct().ToListAsync();
			ViewBag.Companies = await _context.Companies.AsNoTracking().Where(c => branchCompanyIds.Contains(c.CompanyID)).OrderBy(c => c.CompanyName).ToListAsync();
			ViewBag.FilterCompanyId = companyId;
			ViewBag.Branches = companyId != null
				? await _context.Branches.AsNoTracking().Where(b => b.CompanyID == companyId).OrderBy(b => b.Name).ToListAsync()
				: new List<CrossBuy.Models.Context.Admin.Branch>();
			ViewBag.FilterBranchId = branchId;
		}

		// ---------------- Main dashboard (system landing) — live POS stats, no fabricated data ----------------
		[HttpGet]
		public async Task<IActionResult> Dashboard(string? activity = null)
		{
			int companyId = co;
			var today = DateTime.Today;
			var monthStart = new DateTime(today.Year, today.Month, 1);
			var yearStart = new DateTime(today.Year, 1, 1);
			var since = today.AddDays(-6);

			// HM-10 slice B: OPTIONAL activity filter. Default (null) = ALL company-1 orders — the current behavior, ZERO
			// regression. activity=="restaurant" EXCLUDES hyper-activity branches so this restaurant dashboard shows only
			// restaurant sales (and ByType — Dine-in/Takeaway/Delivery — becomes accurate, no hyper Takeaway leaking in).
			var hyperIds = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == companyId && b.ActivityPresetCode == "Hyper").Select(b => b.ID).ToListAsync();
			bool restaurantOnly = activity == "restaurant";
			ViewBag.Activity = activity;

			var paid = await _context.PosOrders.AsNoTracking()
				.Where(o => o.CompanyId == companyId && o.Status == "Paid" && (!restaurantOnly || !hyperIds.Contains(o.BranchId)))
				.Select(o => new { o.GrandTotal, o.OrderType, o.ClosedAt, o.OpenedAt, o.ReceiptNo, o.Status })
				.ToListAsync();
			DateTime When(DateTime? closed, DateTime opened) => (closed ?? opened);

			var dto = new PosDashboardDto { Year = today.Year };
			dto.SalesToday = paid.Where(o => When(o.ClosedAt, o.OpenedAt).Date == today).Sum(o => o.GrandTotal);
			dto.SalesMonth = paid.Where(o => When(o.ClosedAt, o.OpenedAt).Date >= monthStart).Sum(o => o.GrandTotal);
			dto.SalesYtd = paid.Where(o => When(o.ClosedAt, o.OpenedAt).Date >= yearStart).Sum(o => o.GrandTotal);
			dto.OrdersToday = paid.Count(o => When(o.ClosedAt, o.OpenedAt).Date == today);
			dto.OrdersMonth = paid.Count(o => When(o.ClosedAt, o.OpenedAt).Date >= monthStart);

			// last 7 days sales
			for (int i = 0; i < 7; i++)
			{
				var d = since.AddDays(i);
				dto.Last7.Add(new PosDayPoint { Date = d, Total = paid.Where(o => When(o.ClosedAt, o.OpenedAt).Date == d).Sum(o => o.GrandTotal) });
			}

			// orders by type (this month)
			var monthPaid = paid.Where(o => When(o.ClosedAt, o.OpenedAt).Date >= monthStart).ToList();
			var maxTypeAmt = new[] { "Dine-in", "Takeaway", "Delivery" }.Select(t => monthPaid.Where(o => o.OrderType == t).Sum(o => o.GrandTotal)).DefaultIfEmpty(0m).Max();
			dto.ByType = new[] { "Dine-in", "Takeaway", "Delivery" }
				.Select(t => { var amt = monthPaid.Where(o => o.OrderType == t).Sum(o => o.GrandTotal); return new PosTypeSlice { Type = t, Count = monthPaid.Count(o => o.OrderType == t), Amount = amt, Pct = maxTypeAmt > 0m ? (int)Math.Round(100m * amt / maxTypeAmt) : 0 }; })
				.Where(x => x.Count > 0).ToList();

			// live operational figures
			var openOrders = await _context.PosOrders.AsNoTracking().Where(o => o.CompanyId == companyId && o.Status == "Open" && !o.IsHeld && (!restaurantOnly || !hyperIds.Contains(o.BranchId))).ToListAsync();
			dto.OpenOrders = openOrders.Count;
			dto.OccupiedTables = openOrders.Where(o => o.TableId != null).Select(o => o.TableId).Distinct().Count();
			var branchIds = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == companyId && (!restaurantOnly || b.ActivityPresetCode != "Hyper")).Select(b => b.ID).ToListAsync();
			var terminalIds = await _context.PosTerminals.AsNoTracking().Where(t => branchIds.Contains(t.BranchId)).Select(t => t.ID).ToListAsync();
			dto.Terminals = terminalIds.Count;
			dto.OpenShifts = await _context.PosShifts.AsNoTracking().CountAsync(s => terminalIds.Contains(s.TerminalId) && s.Status == "Open");

			// recent paid orders
			dto.Recent = paid.OrderByDescending(o => When(o.ClosedAt, o.OpenedAt)).Take(8)
				.Select(o => new PosRecentOrder { ReceiptNo = o.ReceiptNo, Type = o.OrderType, Total = o.GrandTotal, When = When(o.ClosedAt, o.OpenedAt), Status = o.Status }).ToList();

			// top items this month (from order lines of paid orders)
			var paidIds = await _context.PosOrders.AsNoTracking()
				.Where(o => o.CompanyId == companyId && o.Status == "Paid" && (o.ClosedAt ?? o.OpenedAt) >= monthStart && (!restaurantOnly || !hyperIds.Contains(o.BranchId)))
				.Select(o => o.ID).ToListAsync();
			if (paidIds.Count > 0)
			{
				var lines = await _context.PosOrderLines.AsNoTracking().Where(l => paidIds.Contains(l.OrderId)).ToListAsync();
				var grouped = lines.GroupBy(l => l.ItemName)
					.Select(g => new { Name = g.Key, Qty = g.Sum(x => x.Qty), Amount = g.Sum(x => x.LineTotal) })
					.OrderByDescending(x => x.Amount).Take(6).ToList();
				var maxAmt = grouped.Select(x => x.Amount).DefaultIfEmpty(0m).Max();
				dto.TopItems = grouped.Select(x => new PosTopItem { Name = x.Name, Qty = x.Qty, Amount = x.Amount, Pct = maxAmt > 0m ? (int)Math.Round(100m * x.Amount / maxAmt) : 0 }).ToList();
			}

			return View(dto);
		}

		// ---------------- Setup hub: activity type + capabilities + sales warehouse ----------------
		[HttpGet]
		public async Task<IActionResult> Setup(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			ViewBag.Presets = await _pos.GetPresetsAsync();
			ViewBag.CapabilityDefs = Capabilities;
			if (branchId != null)
			{
				var branch = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.ID == branchId);
				ViewBag.Branch = branch;
				ViewBag.Caps = await _pos.GetCapabilitiesAsync(branchId.Value);
				// NEVER CONFIGURED is not the same state as ALL OFF, and seven switches look identical
				// in both. A branch that has had no preset applied holds no BranchCapability rows at
				// all, so the screen renders every switch off and reads as broken - which is exactly
				// how it was reported. The service already answers this question and HyperController
				// and HyperPosController already ask it; this screen, the one where capabilities are
				// actually SET, was the only one that did not.
				ViewBag.HasCapConfig = await _pos.HasCapabilityConfigAsync(branchId.Value);
				ViewBag.PosSetting = await _pos.GetPosSettingAsync(branchId.Value);
				ViewBag.Warehouses = await _warehouses.GetWarehousesAsync(co);
				ViewBag.PriceLists = await _context.PriceLists.AsNoTracking().Where(p => p.CompanyID == co).OrderBy(p => p.Name).ToListAsync();
				ViewBag.Currencies = await _context.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync();
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> ApplyPreset(int branchId, string presetCode)
		{
			// HM-28: branchId arrives on the request and is NOT trusted. PosGateAsync asks the POS service
			// whether this employee holds a role AT THAT BRANCH, which is also the cross-company check: a
			// branch belonging to another company denies, because the caller holds no role there.
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Setup), new { branchId });
			var (ok, err) = await _pos.ApplyPresetAsync(branchId, presetCode);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Activity type and its default capabilities have been enabled"].Value : err;
			return RedirectToAction(nameof(Setup), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveCapabilities(int branchId, string[] enabled)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Setup), new { branchId });
			var set = new HashSet<string>(enabled ?? Array.Empty<string>());
			var caps = Capabilities.ToDictionary(c => c.key, c => set.Contains(c.key));
			var (ok, err) = await _pos.SaveCapabilitiesAsync(branchId, caps);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Capabilities saved"].Value : err;
			return RedirectToAction(nameof(Setup), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SavePosSetting(int branchId, int? defaultSalesWarehouseId, int? defaultPriceListId, decimal? serviceChargePct, int? defaultCurrencyId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Setup), new { branchId });
			var (ok, err) = await _pos.SavePosSettingAsync(branchId, defaultSalesWarehouseId, defaultPriceListId, serviceChargePct, defaultCurrencyId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Sales settings saved"].Value : err;
			return RedirectToAction(nameof(Setup), new { branchId });
		}

		// ---------------- Dining areas + kitchen stations ----------------
		[HttpGet]
		public async Task<IActionResult> Areas(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				ViewBag.Areas = await _pos.GetDiningAreasAsync(branchId.Value);
				ViewBag.Stations = await _pos.GetStationsAsync(branchId.Value);
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveDiningArea(int branchId, int id, string code, string name, int sort, bool isActive = true, string? nameEn = null)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Areas), new { branchId });
			var (ok, err) = await _pos.SaveDiningAreaAsync(branchId, id, code, name, sort, isActive, nameEn);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Dining area saved"].Value : err;
			return RedirectToAction(nameof(Areas), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteDiningArea(int id, int branchId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Areas), new { branchId });
			var (ok, err) = await _pos.DeleteDiningAreaAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Dining area deleted"].Value : err;
			return RedirectToAction(nameof(Areas), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveStation(int branchId, int id, string code, string name, string? nameEn, string stationType, bool isActive = true)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Areas), new { branchId });
			var (ok, err) = await _pos.SaveStationAsync(branchId, id, code, name, nameEn, stationType, isActive);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Station saved"].Value : err;
			return RedirectToAction(nameof(Areas), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteStation(int id, int branchId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Areas), new { branchId });
			var (ok, err) = await _pos.DeleteStationAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Station deleted"].Value : err;
			return RedirectToAction(nameof(Areas), new { branchId });
		}

		// ---------------- POS-C2: delivery drivers ----------------
		[HttpGet]
		public async Task<IActionResult> Drivers(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null) ViewBag.Drivers = await _pos.GetDriversAsync(branchId.Value);
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveDriver(int branchId, int id, string name, string? nameEn, string? phone, bool isActive = true)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Drivers), new { branchId });
			var (ok, err) = await _pos.SaveDriverAsync(branchId, id, name, nameEn, phone ?? "", isActive);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Driver saved"].Value : err;
			return RedirectToAction(nameof(Drivers), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteDriver(int branchId, int id)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Drivers), new { branchId });
			var (ok, err) = await _pos.DeleteDriverAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Driver deleted"].Value : err;
			return RedirectToAction(nameof(Drivers), new { branchId });
		}

		// ---------------- POS-A1: delivery zones (name + fee, per-branch) ----------------
		[HttpGet]
		public async Task<IActionResult> DeliveryZones(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null) ViewBag.Zones = await _pos.GetAllDeliveryZonesAsync(branchId.Value);
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveDeliveryZone(int branchId, int id, string name, string? nameEn, decimal fee, bool isActive = true)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(DeliveryZones), new { branchId });
			var (ok, err) = await _pos.SaveDeliveryZoneAsync(branchId, id, name, nameEn, fee, isActive);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Delivery zone saved"].Value : err;
			return RedirectToAction(nameof(DeliveryZones), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteDeliveryZone(int branchId, int id)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(DeliveryZones), new { branchId });
			var (ok, err) = await _pos.DeleteDeliveryZoneAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Delivery zone deleted"].Value : err;
			return RedirectToAction(nameof(DeliveryZones), new { branchId });
		}

		// ---------------- BIS-1: per-branch item sourcing (setup only, no GL/stock) ----------------
		[HttpGet]
		public async Task<IActionResult> ItemSourcing(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				ViewBag.Rows = await _pos.GetBranchSourcingAsync(co, branchId.Value);
				// semi-finished candidates + source-branch options (POS runs under company 1; branches for source = all branches)
				ViewBag.SemiItems = await _context.Items.AsNoTracking().Where(i => i.CompanyID == co && i.IsActive)
					.OrderBy(i => i.ItemCode).Select(i => new PosSemiItem { ID = i.ID, ItemCode = i.ItemCode, Name = i.Name }).ToListAsync();
				ViewBag.AllBranches = await _context.Branches.AsNoTracking().OrderBy(b => b.Name).Select(b => new PosBranchOption { ID = b.ID, Name = b.Name }).ToListAsync();
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveItemSourcing(int branchId, int itemId, string method, int? sourceBranchId, int? semiFinishedItemId, string? transferTiming)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(ItemSourcing), new { branchId });
			var (ok, err) = await _pos.SaveBranchItemSourcingAsync(co, branchId, itemId, method, sourceBranchId, semiFinishedItemId, transferTiming);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Sourcing saved"].Value : err;
			return RedirectToAction(nameof(ItemSourcing), new { branchId });
		}

		// BIS-4: read-only overview of every branch's item sourcing (for review). Writes nothing.
		[HttpGet]
		public async Task<IActionResult> SourcingOverview()
		{
			ViewBag.Overview = await _pos.GetSourcingOverviewAsync(co);
			return View();
		}

		// POS-9e: manager review of sync conflicts noticed while replaying offline orders (non-blocking record only).
		[HttpGet]
		public async Task<IActionResult> SyncConflicts(bool includeAcknowledged = false)
		{
			ViewBag.IncludeAck = includeAcknowledged;
			ViewBag.Conflicts = await _pos.GetSyncConflictsAsync(co, includeAcknowledged);
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AckSyncConflict(int id, bool includeAcknowledged = false)
		{
			var gate = await PosCompanyGateAsync("manage");
			if (!gate.Ok) return PosDenied(nameof(SyncConflicts), new { includeAcknowledged });
			var (ok, err) = await _pos.AcknowledgeSyncConflictAsync(co, id, gate.EmployeeId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Conflict acknowledged"].Value : err;
			return RedirectToAction(nameof(SyncConflicts), new { includeAcknowledged });
		}

		// BIS-3 (method 2): Prepaid replenishment — transfer finished stock from the source branch. Reuses TransferAsync.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> PrepareFinished(int branchId, int itemId, decimal qty)
		{
			var gate = await PosGateAsync("manage", branchId, requireAccountingPost: true);
			if (!gate.Ok) return PosDenied(nameof(ItemSourcing), new { branchId });

			var (ok, err, _) = await _orders.ReplenishFinishedFromBranchAsync(gate.CompanyId, branchId, itemId, qty, DateTime.Today, null);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Stock transferred from the source branch"].Value : err;
			return RedirectToAction(nameof(ItemSourcing), new { branchId });
		}

		// BIS-3 (method 3): transfer the semi-finished + complete a WO here. Reuses TransferAsync + ManufService.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> PrepareSemi(int branchId, int itemId, decimal qty, decimal labor = 0, decimal overhead = 0)
		{
			var gate = await PosGateAsync("manage", branchId, requireAccountingPost: true);
			if (!gate.Ok) return PosDenied(nameof(ItemSourcing), new { branchId });

			var (ok, err, _) = await _orders.PrepareSemiFinishedAsync(gate.CompanyId, branchId, itemId, qty, labor, overhead, DateTime.Today, null);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Semi transferred and finished produced"].Value : err;
			return RedirectToAction(nameof(ItemSourcing), new { branchId });
		}

		// ---------------- POS-B1: table reservations ----------------
		[HttpGet]
		public async Task<IActionResult> Reservations(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			// the POS operates under co (1) regardless of the branch's admin company — same as the cashier (PosCompanyId)
			if (branchId != null)
				ViewBag.Reservations = await _pos.GetReservationsAsync(co, branchId.Value);
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveReservation(int branchId, int id, int tableId, int? customerId, string guestName, string? guestPhone, DateTime reservedAt, int durationMinutes, int partySize, string? notes)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Reservations), new { branchId });
			var (ok, err) = await _pos.SaveReservationAsync(co, branchId, id, tableId, customerId, guestName, guestPhone ?? "", reservedAt, durationMinutes, partySize, notes);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Reservation saved"].Value : err;
			return RedirectToAction(nameof(Reservations), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetReservationStatus(int branchId, int id, string status)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Reservations), new { branchId });
			var (ok, err) = await _pos.SetReservationStatusAsync(co, id, status);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Reservation updated"].Value : err;
			return RedirectToAction(nameof(Reservations), new { branchId });
		}

		// POS-B: reservations as a FullCalendar event feed (view + book surface). Naive-local ISO (no Z/offset) so the
		// calendar shows the same wall-clock the reservation was entered with. Colours track status.
		[HttpGet]
		public async Task<IActionResult> ReservationEvents(int branchId, int? tableId)
		{
			var evs = await _pos.GetReservationEventsAsync(co, branchId, tableId);
			var isAr = (HttpContext.Items["Culture"]?.ToString() == "ar");
			var walkIn = isAr ? "عميل نقدي" : "Walk-in";
			var data = evs.Select(e =>
			{
				var who = string.IsNullOrWhiteSpace(e.CustomerName) ? e.GuestName : e.CustomerName;
				if (who == "عميل نقدي (كاشير)") who = walkIn;
				// Metronic themed event classes (fc-event-*) — the SAME the FullCalendar demo uses.
				var cls = e.Status switch { "Booked" => "fc-event-primary", "Arrived" => "fc-event-success", "Cancelled" => "fc-event-secondary", "NoShow" => "fc-event-danger", _ => "fc-event-primary" };
				return new
				{
					id = e.Id,
					title = e.TableCode + " · " + who + (e.PartySize > 0 ? " (" + e.PartySize + ")" : ""),
					start = e.Start.ToString("yyyy-MM-ddTHH:mm:ss"),
					end = e.Start.AddMinutes(e.DurationMinutes).ToString("yyyy-MM-ddTHH:mm:ss"),
					className = cls,
					extendedProps = new { status = e.Status, tableId = e.TableId, tableCode = e.TableCode, customer = who, party = e.PartySize }
				};
			});
			return Json(data);
		}

		// POS-A: floor board data for the reservations screen — the SAME builder the cashier uses (3-way status).
		[HttpGet]
		public async Task<IActionResult> FloorData(int branchId)
			=> Json(new { ok = true, halls = await _orders.GetFloorAsync(co, branchId) });

		// POS-A: customer search + quick-add — the SAME receivables service the cashier uses (POS-4e). New customer persists in the admin.
		[HttpGet]
		public async Task<IActionResult> CustomerSearch(string? q)
		{
			var (rows, _) = await _receivables.SearchCustomersAsync(co, q, true, 1, 15);
			return Json(new { ok = true, customers = rows.Select(x => new { id = x.ID, name = x.Name, phone = x.Phone }) });
		}

		[HttpPost][ValidateAntiForgeryToken]
		// D1 WAVE 1 — CRITICAL (financial master data). A Customer carries a control account and a credit limit, so
		// an unauthorized one is a receivable nobody approved. The right is the SAME one that governs the identical
		// entity elsewhere: AccountingController.SaveCustomer / CustomerQuickAdd both require accounting "post", so
		// the accounting module governs the entity regardless of which screen creates it. ApiPerm because this
		// returns JSON — an MVC redirect would hand a fetch() caller an HTML login page as a 200.
		[CrossBuy.Models.ApiPerm(CrossBuy.Models.ApiPermAttribute.Accounting, "post")]
		public async Task<IActionResult> CustomerQuickAdd(string name, string? phone)
		{
			if (string.IsNullOrWhiteSpace(name)) return Json(new { ok = false, error = L["Enter the customer name"].Value });
			// CORRECTION-005: the company is resolved, never the constant.
			var scope = await _company.ResolveAsync();
			if (!scope.Ok) return Json(new { ok = false, error = L["You do not have permission to perform this action"].Value });
			var cust = await _receivables.CreateCustomerAsync(scope.CompanyId, name.Trim(), null, null, null);
			if (!string.IsNullOrWhiteSpace(phone)) { cust.Phone = phone.Trim(); await _context.SaveChangesAsync(); }
			return Json(new { ok = true, customer = new { id = cust.ID, name = cust.Name, phone = cust.Phone } });
		}

		// ---------------- Floor plan (tables) ----------------
		[HttpGet]
		public async Task<IActionResult> FloorPlan(int? companyId, int? branchId, int? areaId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				var areas = await _pos.GetDiningAreasAsync(branchId.Value);
				ViewBag.Areas = areas;
				var area = areaId != null ? areas.FirstOrDefault(a => a.ID == areaId) : areas.FirstOrDefault();
				ViewBag.Area = area;
				ViewBag.Tables = area != null ? await _pos.GetTablesAsync(area.ID) : new List<CrossBuy.Models.Context.Pos.RestaurantTable>();
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTable(int diningAreaId, int branchId, int id, string code, int seats, decimal x, decimal y, decimal w, decimal h, string shape, bool isActive = true)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(FloorPlan), new { branchId });
			var (ok, err) = await _pos.SaveTableAsync(diningAreaId, id, code, seats, x, y, w, h, shape, isActive);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Table saved"].Value : err;
			return RedirectToAction(nameof(FloorPlan), new { branchId, areaId = diningAreaId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveLayout(int branchId, int areaId, string? layoutJson)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(FloorPlan), new { branchId, areaId });
			List<LayoutRow> rows;
			try { rows = System.Text.Json.JsonSerializer.Deserialize<List<LayoutRow>>(layoutJson ?? "[]", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new(); } catch { rows = new(); }
			await _pos.SaveTableLayoutAsync(rows.Select(r => (r.Id, r.X, r.Y, r.W, r.H)).ToList());
			TempData["PosMsg"] = L["Table positions saved"].Value;
			return RedirectToAction(nameof(FloorPlan), new { branchId, areaId });
		}
		public class LayoutRow { public int Id { get; set; } public decimal X { get; set; } public decimal Y { get; set; } public decimal W { get; set; } public decimal H { get; set; } }

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteTable(int id, int branchId, int areaId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(FloorPlan), new { branchId, areaId });
			var (ok, err) = await _pos.DeleteTableAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Table deleted"].Value : err;
			return RedirectToAction(nameof(FloorPlan), new { branchId, areaId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> RegenerateQr(int id, int branchId, int areaId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(FloorPlan), new { branchId, areaId });
			var (ok, err) = await _pos.RegenerateQrAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["QR code regenerated"].Value : err;
			return RedirectToAction(nameof(FloorPlan), new { branchId, areaId });
		}

		// QR image generated ON DEMAND from the stored opaque token (no image stored). Reserved URL: /t/{token}.
		[HttpGet]
		public async Task<IActionResult> TableQr(int id)
		{
			var t = await _pos.GetTableAsync(id);
			if (t == null || string.IsNullOrEmpty(t.QrToken)) return NotFound();
			var url = $"{Request.Scheme}://{Request.Host}/t/{t.QrToken}";
			using var gen = new QRCodeGenerator();
			using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
			var png = new PngByteQRCode(data).GetGraphic(10);
			return File(png, "image/png");
		}

		// ---------------- Cashier setup (RC-1): quick-touch menu ----------------
		[HttpGet]
		public async Task<IActionResult> QuickMenu(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				ViewBag.Groups = await _pos.GetMenuGroupsAsync(branchId.Value);
				ViewBag.Stations = await _pos.GetStationsAsync(branchId.Value);   // RC-3e: for the per-tab station dropdown
				ViewBag.QuickItems = await _pos.GetQuickItemsAsync(branchId.Value);
				// only the items already used as buttons are loaded for display (NOT the whole catalog — picking is via the search popup)
				var usedIds = ((List<CrossBuy.Models.Context.Pos.PosQuickItem>)ViewBag.QuickItems).Select(q => q.ItemId).ToList();
				ViewBag.ItemsById = await _context.Items.AsNoTracking().Where(i => usedIds.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i);
				ViewBag.Categories = await _context.ItemCategories.AsNoTracking().Where(c => c.CompanyID == co && c.IsActive).OrderBy(c => c.Kind).ThenBy(c => c.Code).ToListAsync();
			}
			return View();
		}

		// ---------------- QR self-ordering: the printable table codes ----------------
		// Each active table carries an opaque QR token; this page shows the guest order link + its QR per table, and
		// fills in a token for any older table that lacked one. The guest lane itself is SelfOrderController (anonymous).
		// NB: named QrCodes (NOT TableQr) because TableQr(int id) above already serves a single table's QR image.
		[HttpGet]
		public async Task<IActionResult> QrCodes(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				var enabled = await _pos.IsCapabilityEnabledAsync(branchId.Value, "QrOrder");
				ViewBag.QrEnabled = enabled;
				var baseUrl = $"{Request.Scheme}://{Request.Host}";
				ViewBag.BaseUrl = baseUrl;
				ViewBag.Tables = await _selfOrder.GetTableQrsAsync(branchId.Value, baseUrl);
			}
			return View();
		}

		// ---------------- Guest 360 — the customer profile over POS history ----------------
		// READ-ONLY over existing data (PosOrders + PosOrderLines + Customers + PointsMovements). No schema, no GL, no writes.
		// The lifetime figures come from PAID orders only; the loyalty balance reuses LoyaltyPointsHelper (the one derivation).
		public class GuestRow { public int CustomerId { get; set; } public string Name { get; set; } = ""; public string? NameEn { get; set; } public string? Phone { get; set; } public string? Segment { get; set; } public int Orders { get; set; } public decimal Spend { get; set; } public DateTime? LastVisit { get; set; } public long Points { get; set; } }

		[HttpGet]
		public async Task<IActionResult> Guests(string? term, string? segment, int page = 1, int pageSize = 12)
		{
			if (co == 0) return CompanyRefusedView();
			// paid POS orders per identified (non walk-in) customer
			var paid = _context.PosOrders.AsNoTracking().Where(o => o.CompanyId == co && o.Status == "Paid" && o.CustomerId != null);
			var agg = paid.GroupBy(o => o.CustomerId!.Value)
				.Select(g => new { CustomerId = g.Key, Orders = g.Count(), Spend = g.Sum(x => x.GrandTotal), LastVisit = (DateTime?)g.Max(x => x.OpenedAt) });
			var q = from a in agg
					join c in _context.Customers.AsNoTracking() on a.CustomerId equals c.ID
					where c.CompanyID == co && c.NameEn != "POS Walk-in"
					select new { c.ID, c.Name, c.NameEn, c.Phone, c.Segment, a.Orders, a.Spend, a.LastVisit };
			var t = (term ?? "").Trim();
			if (t.Length > 0) q = q.Where(x => x.Name.Contains(t) || (x.NameEn != null && x.NameEn.Contains(t)) || (x.Phone != null && x.Phone.Contains(t)));
			var seg = (segment ?? "").Trim();
			if (seg.Length > 0) q = q.Where(x => x.Segment == seg);
			int total = await q.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1 || pageSize > 60) pageSize = 12;
			var rows = await q.OrderByDescending(x => x.Spend).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			var ids = rows.Select(r => r.ID).ToList();
			var pts = await _context.PointsMovements.AsNoTracking().Where(m => m.CompanyID == co && ids.Contains(m.CustomerId))
				.GroupBy(m => m.CustomerId).Select(g => new { CustomerId = g.Key, P = g.Sum(x => (long?)x.Points) ?? 0L }).ToDictionaryAsync(x => x.CustomerId, x => x.P);
			ViewBag.Rows = rows.Select(r => new GuestRow { CustomerId = r.ID, Name = r.Name, NameEn = r.NameEn, Phone = r.Phone, Segment = r.Segment, Orders = r.Orders, Spend = r.Spend, LastVisit = r.LastVisit, Points = pts.TryGetValue(r.ID, out var p) ? p : 0L }).ToList();
			ViewBag.Total = total; ViewBag.Page = page; ViewBag.PageSize = pageSize; ViewBag.Term = term; ViewBag.SegmentSel = segment;
			ViewBag.Segments = await _context.Customers.AsNoTracking().Where(c => c.CompanyID == co && c.Segment != null && c.Segment != "").Select(c => c.Segment!).Distinct().OrderBy(s => s).ToListAsync();
			return View();
		}

		public class GuestOrderRow { public int Id { get; set; } public DateTime OpenedAt { get; set; } public decimal GrandTotal { get; set; } public string Branch { get; set; } = ""; public int Items { get; set; } }
		public class GuestFavRow { public string Name { get; set; } = ""; public decimal Qty { get; set; } public int Times { get; set; } }
		public class GuestPointRow { public string Kind { get; set; } = ""; public long Points { get; set; } public DateTime CreatedAt { get; set; } }

		[HttpGet]
		public async Task<IActionResult> GuestProfile(int customerId)
		{
			if (co == 0) return CompanyRefusedView();
			var c = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == customerId && x.CompanyID == co);
			if (c == null) { TempData["PosErr"] = L["Customer not found."]; return RedirectToAction("Guests"); }
			ViewBag.Customer = c;
			var isAr = Request.HttpContext.Items["Culture"]?.ToString() == "ar";
			var paid = _context.PosOrders.AsNoTracking().Where(o => o.CompanyId == co && o.CustomerId == customerId && o.Status == "Paid");
			ViewBag.Orders = await paid.CountAsync();
			ViewBag.Spend = await paid.SumAsync(o => (decimal?)o.GrandTotal) ?? 0m;
			ViewBag.LastVisit = await paid.MaxAsync(o => (DateTime?)o.OpenedAt);
			ViewBag.FirstVisit = await paid.MinAsync(o => (DateTime?)o.OpenedAt);
			ViewBag.Points = await CrossBuy.BL.LoyaltyPointsHelper.GetBalanceAsync(_context, co, customerId);
			// recent 10 orders + branch name (Branch naming is INVERTED: Name=English, NameAr=Arabic)
			var recent = await (from o in paid
								join b in _context.Branches.AsNoTracking() on o.BranchId equals b.ID into gb
								from b in gb.DefaultIfEmpty()
								orderby o.OpenedAt descending
								select new { o.ID, o.OpenedAt, o.GrandTotal, BName = b.Name, BNameAr = b.NameAr })
							   .Take(10).ToListAsync();
			var recentIds = recent.Select(r => r.ID).ToList();
			var itemCounts = await _context.PosOrderLines.AsNoTracking().Where(l => recentIds.Contains(l.OrderId))
				.GroupBy(l => l.OrderId).Select(g => new { OrderId = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.OrderId, x => x.N);
			ViewBag.Recent = recent.Select(r => new GuestOrderRow { Id = r.ID, OpenedAt = r.OpenedAt, GrandTotal = r.GrandTotal, Branch = isAr ? (string.IsNullOrWhiteSpace(r.BNameAr) ? (r.BName ?? "") : r.BNameAr) : (r.BName ?? ""), Items = itemCounts.TryGetValue(r.ID, out var n) ? n : 0 }).ToList();
			// favourite items (top 6 by qty across paid orders)
			ViewBag.Favs = await (from l in _context.PosOrderLines.AsNoTracking()
								  join o in paid on l.OrderId equals o.ID
								  group l by l.ItemName into g
								  orderby g.Sum(x => x.Qty) descending
								  select new GuestFavRow { Name = g.Key, Qty = g.Sum(x => x.Qty), Times = g.Count() }).Take(6).ToListAsync();
			// points history (last 15 movements)
			ViewBag.History = await _context.PointsMovements.AsNoTracking().Where(m => m.CompanyID == co && m.CustomerId == customerId)
				.OrderByDescending(m => m.CreatedAt).Take(15).Select(m => new GuestPointRow { Kind = m.Kind, Points = m.Points, CreatedAt = m.CreatedAt }).ToListAsync();
			return View();
		}

		// ---------------- Gift cards / stored value ----------------
		// Issuing a card POSTS GL (Dr cash / Cr liability) via GiftCardService → JournalEntryService (the sole writer).
		// The mutating actions are gated by PosGateAsync with requireAccountingPost — the same gate the shift-close uses.
		[HttpGet]
		public async Task<IActionResult> GiftCards(string? term, string? status)
		{
			if (co == 0) return CompanyRefusedView();
			ViewBag.Cards = await _giftCards.ListAsync(co, term, status);
			ViewBag.Term = term; ViewBag.StatusSel = status;
			ViewBag.Branches = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == co).OrderBy(b => b.Name).ToListAsync();
			int dp = await _rounding.DecimalsAsync(co, null); ViewBag.Dp = dp;
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> IssueGiftCard(int branchId, decimal amount, string? code, int? customerId, string? paidBy)
		{
			var gate = await PosGateAsync("manage", branchId, requireAccountingPost: true);
			if (!gate.Ok) { TempData["PosErr"] = L["You are not authorized to issue gift cards at this branch."]; return RedirectToAction("GiftCards"); }
			var (ok, err, id, cardCode) = await _giftCards.IssueAsync(gate.CompanyId, branchId, amount, code, customerId, paidBy, null, gate.EmployeeId);
			if (!ok) { TempData["PosErr"] = err; return RedirectToAction("GiftCards"); }
			TempData["PosMsg"] = string.Format(L["Gift card {0} issued."].Value, cardCode);
			return RedirectToAction("GiftCard", new { id });
		}

		[HttpGet]
		public async Task<IActionResult> GiftCard(int id)
		{
			if (co == 0) return CompanyRefusedView();
			var (card, moves) = await _giftCards.GetAsync(co, id);
			if (card == null) { TempData["PosErr"] = L["Gift card not found."]; return RedirectToAction("GiftCards"); }
			ViewBag.Card = card; ViewBag.Moves = moves;
			ViewBag.Branches = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == co).OrderBy(b => b.Name).ToListAsync();
			int dp = await _rounding.DecimalsAsync(co, null); ViewBag.Dp = dp;
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> VoidGiftCard(int id, int branchId)
		{
			var gate = await PosGateAsync("manage", branchId, requireAccountingPost: true);
			if (!gate.Ok) { TempData["PosErr"] = L["You are not authorized."]; return RedirectToAction("GiftCard", new { id }); }
			var (ok, err) = await _giftCards.VoidAsync(gate.CompanyId, id, gate.EmployeeId);
			if (!ok) TempData["PosErr"] = err; else TempData["PosMsg"] = L["Gift card voided."].Value;
			return RedirectToAction("GiftCard", new { id });
		}

		// server-side item search for the picker popup — data-table style, paged; filters: group / category(+its groups) / barcode / name
		[HttpGet]
		public async Task<IActionResult> ItemSearch(string? term, string? barcode, int? categoryId, int? groupId, int page = 1, int pageSize = 10)
		{
			var q = _context.Items.AsNoTracking().Where(i => i.CompanyID == co && i.ItemType == "Stockable");
			if (groupId.HasValue && groupId.Value > 0)
				q = q.Where(i => i.ItemCategoryId == groupId.Value);
			else if (categoryId.HasValue && categoryId.Value > 0)
			{
				var childIds = await _context.ItemCategories.Where(c => c.CompanyID == co && c.ParentId == categoryId.Value).Select(c => c.ID).ToListAsync();
				childIds.Add(categoryId.Value);
				q = q.Where(i => childIds.Contains(i.ItemCategoryId));
			}
			var bc = (barcode ?? "").Trim();
			if (bc.Length > 0) q = q.Where(i => i.Barcode == bc);   // exact barcode (for scan/Enter add)
			var t = (term ?? "").Trim();
			if (t.Length > 0) q = q.Where(i => i.ItemCode.Contains(t) || i.Name.Contains(t) || (i.NameEn != null && i.NameEn.Contains(t)) || (i.QuickCode != null && i.QuickCode.Contains(t)));
			if (page < 1) page = 1; if (pageSize < 1 || pageSize > 100) pageSize = 10;
			var total = await q.CountAsync();
			var pageItems = await q.OrderBy(i => i.ItemCode).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			// resolve category/group/uom names in memory
			var cats = await _context.ItemCategories.AsNoTracking().Where(c => c.CompanyID == co).ToDictionaryAsync(c => c.ID, c => c);
            var uoms = await _context.UnitsOfMeasure.AsNoTracking().Where(u => u.CompanyID == co).ToDictionaryAsync(u => u.ID, u => u.Name);
			var isAr = Request.HttpContext.Items["Culture"]?.ToString() == "ar";
			var rows = pageItems.Select(i =>
			{
				cats.TryGetValue(i.ItemCategoryId, out var leaf);
				string cat = "—", grp = "—";
				if (leaf != null)
				{
					if (leaf.Kind == "Group") { grp = leaf.Name; if (leaf.ParentId != null && cats.TryGetValue(leaf.ParentId.Value, out var par)) cat = par.Name; }
					else cat = leaf.Name;
				}
				return new
				{
					id = i.ID, code = i.ItemCode, name = i.Name, nameEn = i.NameEn, barcode = i.Barcode,
					category = cat, group = grp, uom = uoms.TryGetValue(i.BaseUoMId, out var un) ? un : "—",
					price = i.SalesPrice, image = i.ImagePath, active = i.IsActive
				};
			}).ToList();
			return Json(new { total, page, pageSize, pages = (int)Math.Ceiling(total / (double)pageSize), rows });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AddQuickItemJson(int branchId, int? groupId, int itemId)
		{
			// JSON endpoint: refuse in JSON. A redirect here would reach a fetch() caller as a 200
			// with an HTML body, which reads as success and silently does nothing.
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return Json(new { ok = false, error = L["You do not have permission to perform this action"].Value });
			var (ok, err) = await _pos.AddQuickItemAsync(branchId, groupId, itemId);
			return Json(new { ok, error = err });
		}

		// ==================== MODIFIERS (setup only — reusable option groups, no GL/stock) ====================
		[HttpGet]
		public async Task<IActionResult> Modifiers(int? groupId)
		{
			ViewBag.Groups = await _pos.GetModifierGroupsAsync(co);
			if (groupId != null)
			{
				var g = await _pos.GetModifierGroupAsync(co, groupId.Value);
				if (g != null)
				{
					ViewBag.Group = g;
					ViewBag.Options = await _pos.GetOptionsAsync(co, groupId.Value);
					ViewBag.GroupItems = await _pos.GetGroupItemsAsync(co, groupId.Value);
				}
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveModifierGroup(int id, string name, string? nameEn, string type, int minSelect, int maxSelect, int sort, bool isActive = true)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return PosDenied(nameof(Modifiers), new { groupId = id > 0 ? id : (int?)null });
			var (ok, err, gid) = await _pos.SaveModifierGroupAsync(co, new CrossBuy.Models.Context.Pos.ModifierGroup { ID = id, Name = name, NameEn = nameEn, Type = type, MinSelect = minSelect, MaxSelect = maxSelect, Sort = sort, IsActive = isActive });
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Group saved"].Value : err;
			return RedirectToAction(nameof(Modifiers), new { groupId = ok ? gid : id });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteModifierGroup(int id)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return PosDenied(nameof(Modifiers), null);
			var (ok, err) = await _pos.DeleteModifierGroupAsync(co, id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Group deleted"].Value : err;
			return RedirectToAction(nameof(Modifiers));
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveModifierOption(int groupId, int id, string? name, string? nameEn, int linkedItemId, decimal qtyDeducted, decimal extraPrice, bool isDefault = false)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return PosDenied(nameof(Modifiers), new { groupId });
			var (ok, err) = await _pos.SaveOptionAsync(co, groupId, id, name, nameEn, linkedItemId, qtyDeducted, extraPrice, isDefault);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Option saved"].Value : err;
			return RedirectToAction(nameof(Modifiers), new { groupId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteModifierOption(int groupId, int id)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return PosDenied(nameof(Modifiers), new { groupId });
			var (ok, err) = await _pos.DeleteOptionAsync(co, id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Option deleted"].Value : err;
			return RedirectToAction(nameof(Modifiers), new { groupId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AttachModifierItemJson(int groupId, int itemId)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return Json(new { ok = false, error = L["You do not have permission to perform this action"].Value });
			var (ok, err) = await _pos.AttachGroupToItemAsync(co, groupId, itemId);
			return Json(new { ok, error = err });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DetachModifierItem(int groupId, int linkId)
		{
			if (!(await PosCompanyGateAsync("manage")).Ok) return PosDenied(nameof(Modifiers), new { groupId });
			var (ok, err) = await _pos.DetachGroupFromItemAsync(co, linkId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Unlinked"].Value : err;
			return RedirectToAction(nameof(Modifiers), new { groupId });
		}

		// ==================== PAYMENT METHODS (setup only — method → GL account, no payment/GL now) ====================
		[HttpGet]
		public async Task<IActionResult> PaymentMethods(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				ViewBag.Methods = await _pos.GetPaymentMethodsAsync(branchId.Value);
				var accs = await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == co && a.IsPostable && a.IsActive).OrderBy(a => a.Code).ToListAsync();
				ViewBag.Accounts = accs;
				ViewBag.AccountsById = accs.ToDictionary(a => a.ID, a => a);
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SavePaymentMethod(int branchId, int id, string paymentMethod, string? displayName, string? displayNameEn, int? targetAccountId, int sort, bool isActive = true)
		{
			// HM-28: this names the GL account a tender settles to, so an ungated write re-routes money.
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(PaymentMethods), new { branchId });
			var (ok, err) = await _pos.SavePaymentMethodAsync(branchId, id, paymentMethod, displayName, displayNameEn, targetAccountId, isActive, sort);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Payment method saved"].Value : err;
			return RedirectToAction(nameof(PaymentMethods), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeletePaymentMethod(int branchId, int id)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(PaymentMethods), new { branchId });
			var (ok, err) = await _pos.DeletePaymentMethodAsync(branchId, id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Deleted"].Value : err;
			return RedirectToAction(nameof(PaymentMethods), new { branchId });
		}

		// ==================== CASHIER ROLES (setup only — assign branch employees to POS roles) ====================
		public static readonly (string key, string ar, string en)[] PosRoleDefs = new[]
		{
			("pos-waiter", "Waiter", "Waiter"), ("pos-kitchen", "Kitchen", "Kitchen"),
			("pos-cashier", "Cashier", "Cashier"), ("pos-manager", "Manager", "Manager"),
		};

		[HttpGet]
		public async Task<IActionResult> CashierRoles(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			ViewBag.RoleDefs = PosRoleDefs;
			if (branchId != null)
			{
				ViewBag.Employees = await _pos.GetBranchEmployeesAsync(branchId.Value);
				ViewBag.Roles = await _pos.GetBranchRolesAsync(branchId.Value);
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AssignPosRole(int branchId, int employeeId, string posRole)
		{
			// HM-28: an UNGATED role grant is privilege escalation, not a configuration gap - it would let any session grant itself pos-manager at any branch and so defeat every branch guard in this module.
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(CashierRoles), new { branchId });
			var (ok, err) = await _pos.AssignPosRoleAsync(branchId, employeeId, posRole);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Role assigned"].Value : err;
			return RedirectToAction(nameof(CashierRoles), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> RemovePosRole(int branchId, int id)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(CashierRoles), new { branchId });
			var (ok, err) = await _pos.RemovePosRoleAsync(branchId, id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Role removed"].Value : err;
			return RedirectToAction(nameof(CashierRoles), new { branchId });
		}

		// ==================== POS-1: CASHIER TERMINALS (isolated till) — setup only ====================
		[HttpGet]
		public async Task<IActionResult> Terminals(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				var terminals = await _pos.GetTerminalsAsync(branchId.Value);
				ViewBag.Terminals = terminals;
				ViewBag.CashAccounts = await _pos.GetCashAccountsAsync();
				var accIds = terminals.Where(t => t.CashAccountId != null).Select(t => t.CashAccountId!.Value).ToList();
				ViewBag.AccNames = await _context.Accounts.AsNoTracking().Where(a => accIds.Contains(a.ID)).ToDictionaryAsync(a => a.ID, a => a.Code + " — " + a.Name);
				var openShifts = new Dictionary<int, CrossBuy.Models.Context.Pos.PosShift?>();
				foreach (var t in terminals) openShifts[t.ID] = await _pos.GetOpenShiftAsync(t.ID);
				ViewBag.OpenShifts = openShifts;
				var gate = await PosGateAsync("manage", branchId.Value);   // SQL-206: the counted tills, to a manager of this branch only
				ViewBag.Review = gate.Ok ? await _pos.ShiftsToReviewAsync(gate.CompanyId, branchId.Value, gate.EmployeeId) : null;
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveTerminal(int branchId, int id, string code, string name, string? nameEn, string? receiptPrefix, int? cashAccountId, bool autoCreateCash = true, bool isActive = true, int paperWidthMm = 80, int copies = 1, string? printerName = null)
		{
			// HM-28: a terminal carries its own cash account and receipt series; both are money trails.
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Terminals), new { branchId });
			var (ok, err, _) = await _pos.SaveTerminalAsync(branchId, id, code, name, nameEn, receiptPrefix, cashAccountId, autoCreateCash, isActive, paperWidthMm, copies, printerName);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Device saved"].Value : err;
			return RedirectToAction(nameof(Terminals), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteTerminal(int branchId, int id)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Terminals), new { branchId });
			var (ok, err) = await _pos.DeleteTerminalAsync(branchId, id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Device deleted"].Value : err;
			return RedirectToAction(nameof(Terminals), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> OpenShift(int branchId, int terminalId, string shiftType, int? employeeId, decimal openingFloat)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Terminals), new { branchId });

			var (ok, err) = await _pos.OpenShiftAsync(terminalId, shiftType, employeeId, openingFloat);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Shift opened"].Value : err;
			return RedirectToAction(nameof(Terminals), new { branchId });
		}

		// SQL-206: a drawer the cashier left without counting. The manager counts it blind too: the screen shows no amount.
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> CountShift(int branchId, int terminalId, int shiftId, decimal? counted = null)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Terminals), new { branchId });
			var (ok, err) = await _pos.CountShiftAsync(gate.CompanyId, terminalId, shiftId, counted ?? -1m, gate.EmployeeId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["The count is saved and waits for the review"].Value : err;
			return RedirectToAction(nameof(Terminals), new { branchId });
		}

		// SQL-206: the manager closes a COUNTED till. The figure is the cashier's count, never one typed here, and not the
		// manager's own shift; so "manage" on the branch is the authority. (Before, a manager typed the figure, or let the
		// close invent one equal to what was expected, and that asked for the accounting "post" right as well.)
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> CloseShift(int branchId, int terminalId, int shiftId, string? reason = null, string? returnTo = null)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(Terminals), new { branchId });
			var (ok, err) = await _pos.ReviewShiftAsync(gate.CompanyId, branchId, terminalId, shiftId, gate.EmployeeId ?? 0, reason);
			bool hyper = returnTo == "zreport";
			TempData[hyper ? (ok ? "HyperMsg" : "HyperErr") : (ok ? "PosMsg" : "PosErr")] = ok ? L["Shift closed"].Value : err;
			return hyper ? RedirectToAction("ZReport", "Hyper", new { branchId, shiftId }) : RedirectToAction(nameof(Terminals), new { branchId });
		}

		// NOTE: cashier OPERATION (selling) moved OUT of the admin panel into the independent /pos environment
		// (PosAppController). This admin controller keeps SETUP + the read-only Preview only.

		// ==================== CASHIER LAYOUT PREVIEW (setup phase — NO selling) ====================
		// Admin-only, read-only. Shows how the configured quick buttons + tabs will look to the cashier.
		// Deliberately NO order/pay/invoice/stock here — cashier OPERATION is a later, separate phase.
		[HttpGet]
		public async Task<IActionResult> Preview(int? companyId, int? branchId)
		{
			if (companyId == null && branchId != null) companyId = await _context.Branches.Where(b => b.ID == branchId).Select(b => (int?)b.CompanyID).FirstOrDefaultAsync();
			await PopulateBranchesAsync(companyId, branchId);
			if (branchId != null)
			{
				ViewBag.Menu = await _pos.GetQuickMenuAsync(co, branchId.Value);
				ViewBag.PosSetting = await _pos.GetPosSettingAsync(branchId.Value);
				var menu = (List<PosQuickMenuGroupDto>)ViewBag.Menu;
				var ids = menu.SelectMany(g => g.Items).Select(i => i.ItemId).Distinct().ToList();
				ViewBag.Images = await _context.Items.AsNoTracking().Where(i => ids.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.ImagePath);
			}
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveMenuGroup(int branchId, int id, string name, string? nameEn, int sort, bool isActive = true, int? kitchenStationId = null)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(QuickMenu), new { branchId });
			var (ok, err) = await _pos.SaveMenuGroupAsync(branchId, id, name, nameEn, sort, isActive, kitchenStationId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Tab saved"].Value : err;
			return RedirectToAction(nameof(QuickMenu), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteMenuGroup(int id, int branchId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(QuickMenu), new { branchId });
			var (ok, err) = await _pos.DeleteMenuGroupAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Tab deleted"].Value : err;
			return RedirectToAction(nameof(QuickMenu), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> AddQuickItem(int branchId, int? groupId, int itemId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(QuickMenu), new { branchId });
			var (ok, err) = await _pos.AddQuickItemAsync(branchId, groupId, itemId);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Quick button added"].Value : err;
			return RedirectToAction(nameof(QuickMenu), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> RemoveQuickItem(int id, int branchId)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(QuickMenu), new { branchId });
			var (ok, err) = await _pos.RemoveQuickItemAsync(id);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Button deleted"].Value : err;
			return RedirectToAction(nameof(QuickMenu), new { branchId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SetQuickCode(int branchId, int itemId, string? code)
		{
			var gate = await PosGateAsync("manage", branchId);
			if (!gate.Ok) return PosDenied(nameof(QuickMenu), new { branchId });
			var (ok, err) = await _pos.SetQuickCodeAsync(co, itemId, code);
			TempData[ok ? "PosMsg" : "PosErr"] = ok ? L["Quick code saved"].Value : err;
			return RedirectToAction(nameof(QuickMenu), new { branchId });
		}
	}

	// public DTOs for ItemSourcing ViewBag (avoid anonymous-type dynamic binding across the Views assembly)
	public class PosBranchOption { public int ID { get; set; } public string Name { get; set; } = ""; }
	public class PosSemiItem { public int ID { get; set; } public string ItemCode { get; set; } = ""; public string Name { get; set; } = ""; }
}
