using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers.Api
{
	// SALES-REP MODE (mobile, 2026-11-10) — the customer card, a sales order taken on the visit, and the cash/bank
	// accounts a collection can be received into. The collection itself posts through the existing, authorized
	// POST /api/acc/ar/receipts (accounting "pay"), so there is one receipt endpoint, not two.
	//
	// SAME RULES AS THE WEB, NOT NEW ONES:
	//   * customers / cash accounts — the accounting module's own decision (IAccountingApiAuthorization: read / pay).
	//   * the order — InventoryController.CreateSalesOrder is [InvPerm("doc")]; this asks _access.CanAsync("doc").
	//   * PRICES ARE THE SERVER'S. The rep sends item + quantity only. Each line is priced by IPricingService.GetPriceAsync
	//     for THAT customer (price list, promotion), then checked by the same margin floor (CheckMarginAsync, Block
	//     rejects) and discount ceiling (EvaluateLineDiscountsAsync) the web form runs. A phone cannot type a price.
	//   * TAX is the item's own active VAT TaxCode (Item.DefaultTaxCodeId), else the company's default active VAT TaxCode
	//     (0 when it has none) - GAPS §19 0.5: an exempt item is no longer charged the default rate. Amounts round
	//     through ICurrencyRounding in the functional currency, not at a fixed 3 places.
	//   * COLLECTING (GAPS §19 0.1-0.3): POST /api/rep/collect and /api/rep/cheque post the receipt AND record it on the
	//     visit in ONE transaction, dated today by the server, under the approval threshold. Who may collect is the
	//     company's choice (AccountingSettings.RepCollectionRight): the accounting "pay" right (default), or the rep
	//     whose active route visits that customer, into a cash box in his own custody. The phone no longer types a
	//     "collected" amount: /visits/{id}/collected answers 410.
	//   * an ORDER carries the rep and the phone's ClientKey (unique per company): a retry returns the first order.
	//   * the credit limit is enforced at INVOICING (ReceivableService); the order only reports the headroom so the rep
	//     can see it before saving.
	[ApiController]
	[Route("api/rep")]
	[Produces("application/json")]
	[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
	public class RepApiController : ControllerBase
	{
		private readonly CrossDbContext _db;
		private readonly IAccountingApiAuthorization _guard;
		private readonly IInventoryAccessService _access;
		private readonly IBusinessContextAccessor _context;
		private readonly IReceivableService _ar;
		private readonly ISellingService _sell;
		private readonly IPricingService _pricing;
		private readonly IChartOfAccountsService _coa;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;

		public RepApiController(CrossDbContext db, IAccountingApiAuthorization guard, IInventoryAccessService access, IBusinessContextAccessor context,
			IReceivableService ar, ISellingService sell, IPricingService pricing, IChartOfAccountsService coa, ICurrencyService currency, ICurrencyRounding rounding)
		{ _db = db; _guard = guard; _access = access; _context = context; _ar = ar; _sell = sell; _pricing = pricing; _coa = coa; _currency = currency; _rounding = rounding; }

		// ---------------- WHO MAY COLLECT (GAPS §19 0.1) ----------------
		/// The pure rule: "pay" always may (today); without it, only when the company chose OwnRoute and the customer is on
		/// one of the caller's active routes (for the account list: when the caller has any active route).
		public static bool MayCollect(bool holdsPay, string? companyChoice, bool onOwnRoute) =>
			holdsPay || (companyChoice == Models.Context.Accounting.AccountingSettings.RepCollectOwnRoute && onOwnRoute);

		private sealed record CollectRight(bool Ok, bool ByRoute, int CompanyId, int? EmployeeId, IActionResult? Error);

		private async Task<CollectRight> CollectRightAsync(int? customerId, CancellationToken ct)
		{
			var pay = await _guard.AuthorizeAsync("pay", null, ct);
			if (pay.Ok) return new(true, false, pay.CompanyId, pay.EmployeeId, null);
			var (ctx, rep) = await RepAsync(ct);
			if (ctx == null) return new(false, false, 0, null, pay.Error);
			var choice = await _db.AccountingSettings.AsNoTracking().Where(s => s.CompanyID == ctx.CompanyId).Select(s => s.RepCollectionRight).FirstOrDefaultAsync(ct);
			var onRoute = await _db.SalesRepRoutes.AsNoTracking()
				.Where(r => r.CompanyID == ctx.CompanyId && r.RepEmployeeID == rep && r.IsActive)
				.AnyAsync(r => customerId == null || r.Stops.Any(s => s.CustomerID == customerId), ct);
			return MayCollect(false, choice, onRoute) ? new(true, true, ctx.CompanyId, rep, null) : new(false, false, 0, null, pay.Error);
		}

		/// Where a collection may go: with "pay", the company's cash and bank accounts (the cash flag - CashFlowCategory
		/// "Cash" or a cash box - not the "1101" code prefix); by route, only an active cash box in the rep's own custody.
		private async Task<List<Models.Context.Accounting.Account>> CollectAccountsAsync(int companyId, bool byRoute, int? rep, CancellationToken ct)
		{
			var ids = byRoute
				? (await _db.CashBoxes.AsNoTracking().Where(c => c.CompanyID == companyId && c.IsActive && c.CustodianEmployeeId == rep).Select(c => c.GlAccountId).ToListAsync(ct)).ToHashSet()
				: await CrossBuy.BL.CashAccounts.IdsAsync(_db, companyId, ct);
			return await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.IsPostable && a.IsActive && ids.Contains(a.ID))
				.OrderBy(a => a.Code).ToListAsync(ct);
		}

		private async Task<string?> ThresholdRefusalAsync(int companyId, int? employeeId, decimal amount, CancellationToken ct) =>
			AccountingApproval.NeedsChief(await AccountingApproval.ThresholdAsync(_db, companyId, ct), amount)
			&& !await AccountingApproval.IsChiefAsync(_db, companyId, employeeId, ct)
				? "The amount exceeds the approval threshold; the chief accountant is required" : null;

		// The functional currency's code: orders are priced, and balances kept, in it.
		private async Task<string> CurrencyCodeAsync(int companyId)
		{
			var id = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			return await _db.Currencies.AsNoTracking().Where(c => c.ID == id).Select(c => c.Code).FirstOrDefaultAsync() ?? "";
		}

		private bool IsAr => Request.Headers["Accept-Language"].ToString().StartsWith("ar");
		private string Pick(string? ar, string? en) => IsAr || string.IsNullOrWhiteSpace(en) ? (ar ?? "") : en;

		private async Task<object> CardAsync(int companyId, Models.Context.Accounting.Customer c)
		{
			var outstanding = await _ar.CustomerOutstandingAsync(companyId, c.ID);
			return new
			{
				id = c.ID, name = Pick(c.Name, c.NameEn), phone = c.Phone, address = c.Address,
				creditLimit = c.CreditLimit, outstanding,
				headroom = c.CreditLimit is > 0 ? c.CreditLimit.Value - outstanding : (decimal?)null,
			};
		}

		// GET /api/rep/customers?q=&page= — search + pagination (20 a page), each row with its outstanding and headroom
		[HttpGet("customers")]
		public async Task<IActionResult> Customers(string? q, int page = 1, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);
			if (!auth.Ok) return auth.Error!;
			var rows = _db.Customers.AsNoTracking().Where(c => c.CompanyID == auth.CompanyId && c.IsActive);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				rows = rows.Where(c => c.Name.Contains(t) || (c.NameEn != null && c.NameEn.Contains(t)) || (c.Phone != null && c.Phone.Contains(t)));
			}
			int total = await rows.CountAsync(ct);
			page = Math.Max(1, page);
			var list = await rows.OrderBy(c => c.Name).Skip((page - 1) * 20).Take(20).ToListAsync(ct);
			var data = new List<object>();
			foreach (var c in list) data.Add(await CardAsync(auth.CompanyId, c));
			return Ok(new { success = true, currency = await CurrencyCodeAsync(auth.CompanyId), total, page, pageSize = 20, data });
		}

		// GET /api/rep/customers/{id}
		[HttpGet("customers/{id:int}")]
		public async Task<IActionResult> Customer(int id, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);
			if (!auth.Ok) return auth.Error!;
			var c = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == auth.CompanyId, ct);
			if (c == null) return NotFound(new { success = false });
			return Ok(new { success = true, currency = await CurrencyCodeAsync(auth.CompanyId), data = await CardAsync(auth.CompanyId, c), canOrder = await _access.CanAsync("doc"),
				canCollect = (await _guard.AuthorizeAsync("pay", null, ct)).Ok, openInvoices = await OpenInvoicesAsync(auth.CompanyId, c, ct) });
		}

		// The customer's open invoices, oldest first, with what is still open on each. Receipts are not allocated to
		// invoices in this system, so every posted credit — receipts AND sales returns, the two things
		// ReceivableService.CustomerOutstandingAsync subtracts — is applied to the oldest posted invoices first (FIFO), in
		// the functional currency. The open parts therefore add up to the outstanding on the card. (AgingAsync applies
		// receipts only, so for a customer with returns it ages more than is owed.) The due date is the invoice date plus
		// the customer's payment terms (0 = due on the invoice date).
		private async Task<List<object>> OpenInvoicesAsync(int companyId, Models.Context.Accounting.Customer c, CancellationToken ct)
		{
			var inv = await _db.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == companyId && i.CustomerId == c.ID && i.Status == "Posted")
				.OrderBy(i => i.InvoiceDate).ThenBy(i => i.ID).Select(i => new { i.ID, i.InvoiceNo, i.InvoiceDate, Total = i.GrandTotalBase ?? i.GrandTotal }).ToListAsync(ct);
			var paid = await _db.Receipts.AsNoTracking().Where(r => r.CompanyID == companyId && r.CustomerId == c.ID && r.Status == "Posted")
				.SumAsync(r => (decimal?)(r.AmountBase ?? r.Amount), ct) ?? 0m;
			paid += await _db.SalesReturns.AsNoTracking().Where(s => s.CompanyID == companyId && s.CustomerId == c.ID && s.Status == "Posted")
				.SumAsync(s => (decimal?)(s.GrandTotalBase ?? s.GrandTotal), ct) ?? 0m;
			var today = DateTime.Today;
			var list = new List<object>();
			foreach (var i in inv)
			{
				var open = i.Total;
				if (paid > 0) { var used = Math.Min(paid, open); open -= used; paid -= used; }
				if (open <= 0) continue;
				var due = i.InvoiceDate.Date.AddDays(c.PaymentTermsDays ?? 0);
				list.Add(new { id = i.ID, invoiceNo = i.InvoiceNo, invoiceDate = i.InvoiceDate, dueDate = due, open = Math.Round(open, 3), overdueDays = Math.Max(0, (today - due).Days) });
			}
			return list;
		}

		private async Task<decimal> DefaultVatAsync(int companyId) =>
			await _db.TaxCodes.AsNoTracking().Where(t => t.CompanyID == companyId && t.IsActive && t.IsDefault && t.Kind == "VAT")
				.Select(t => (decimal?)t.Rate).FirstOrDefaultAsync() ?? 0m;

		/// The item's own active VAT rate when it names one, else the company default.
		public static decimal RateFor(int? itemTaxCodeId, IReadOnlyDictionary<int, decimal> activeVatRates, decimal companyDefault) =>
			itemTaxCodeId is int id && activeVatRates.TryGetValue(id, out var r) ? r : companyDefault;

		public sealed class OrderLineDto { public int ItemId { get; set; } public decimal Qty { get; set; } }
		public sealed class OrderDto { public int CustomerId { get; set; } public int? WarehouseId { get; set; } public string? Notes { get; set; } public List<OrderLineDto> Lines { get; set; } = new(); public int? VisitId { get; set; }
			/// GAPS §19 0.4: the phone's own key for this order (up to 64 characters); the same key twice returns the first order.
			public string? ClientKey { get; set; } }

		private async Task<IActionResult?> ReplayAsync(int companyId, string? key, CancellationToken ct)
		{
			if (key == null) return null;
			var first = await _db.SalesOrders.AsNoTracking().Where(o => o.CompanyID == companyId && o.ClientKey == key)
				.Select(o => new { o.ID, o.OrderNo, o.GrandTotal }).FirstOrDefaultAsync(ct);
			return first == null ? null : Ok(new { success = true, id = first.ID, orderNo = first.OrderNo, total = first.GrandTotal, replayed = true });
		}

		// Prices every line for the customer (server-side), so the preview and the saved order are the same computation.
		private async Task<(List<SoLineInput> lines, List<object> view, decimal total, string? block, string? warn)> PriceAsync(int companyId, OrderDto dto)
		{
			var date = DateTime.Today;
			var defaultVat = await DefaultVatAsync(companyId);
			var ids = dto.Lines.Select(l => l.ItemId).Distinct().ToList();
			var items = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.ID) && i.CompanyID == companyId).ToDictionaryAsync(i => i.ID);
			// GAPS §19 0.5: each item's own VAT code (active, this company), else the default.
			var codeIds = items.Values.Where(i => i.DefaultTaxCodeId != null).Select(i => i.DefaultTaxCodeId!.Value).Distinct().ToList();
			var rates = await _db.TaxCodes.AsNoTracking().Where(t => codeIds.Contains(t.ID) && t.CompanyID == companyId && t.IsActive && t.Kind == "VAT")
				.ToDictionaryAsync(t => t.ID, t => t.Rate);
			var dp = await _rounding.DecimalsAsync(companyId, null);
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			var lines = new List<SoLineInput>(); var view = new List<object>(); decimal total = 0; var warns = new List<string>();
			foreach (var l in dto.Lines.Where(x => x.Qty > 0).GroupBy(x => x.ItemId).Select(g => new OrderLineDto { ItemId = g.Key, Qty = g.Sum(x => x.Qty) }))
			{
				if (!items.TryGetValue(l.ItemId, out var it)) return (lines, view, 0, "Unknown item", null);
				var vat = RateFor(it.DefaultTaxCodeId, rates, defaultVat);
				var p = await _pricing.GetPriceAsync(companyId, it.ID, dto.CustomerId, null, null, l.Qty, date);
				decimal disc = R(l.Qty * p.UnitPrice * p.DiscountPercent / 100m);
				var mc = await _pricing.CheckMarginAsync(companyId, it.ID, l.Qty > 0 ? p.UnitPrice - disc / l.Qty : p.UnitPrice, null, null, date);
				if (!(mc.Mode == "Off" || mc.Ok || mc.Skipped))
				{
					var msg = $"{Pick(it.Name, it.NameEn)}: {mc.PriceFunctional:N3} < {mc.FloorFunctional:N3}";
					if (mc.Mode == "Block") return (lines, view, 0, "Minimum profit floor — " + msg, null);
					warns.Add(msg);
				}
				var net = l.Qty * p.UnitPrice - disc;
				var lineTotal = R(net) + R(R(net) * vat / 100m);
				total += lineTotal;
				lines.Add(new SoLineInput { ItemId = it.ID, ItemDescription = it.Name, Qty = l.Qty, UoMId = it.BaseUoMId, UnitPrice = p.UnitPrice, DiscountAmount = disc, TaxRate = vat });
				view.Add(new { itemId = it.ID, name = Pick(it.Name, it.NameEn), code = it.ItemCode, qty = l.Qty, unitPrice = p.UnitPrice, discount = disc, taxRate = vat, total = lineTotal, priceSource = p.Source });
			}
			var (dBlock, dWarn) = await _pricing.EvaluateLineDiscountsAsync(companyId, lines.Select(x => (x.Qty, x.UnitPrice, x.DiscountAmount)), await _access.CanAsync("manage"));
			if (dBlock != null) return (lines, view, 0, dBlock, null);
			if (dWarn != null) warns.Add(dWarn);
			return (lines, view, total, null, warns.Count > 0 ? string.Join(" · ", warns) : null);
		}

		// POST /api/rep/order/preview — the priced lines, total and credit headroom, without saving
		[HttpPost("order/preview")]
		public async Task<IActionResult> Preview([FromBody] OrderDto dto, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);
			if (!auth.Ok) return auth.Error!;
			if (dto == null || dto.Lines == null || dto.Lines.Count == 0) return BadRequest(new { success = false, message = "The sales order must contain at least one line" });
			var c = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.ID == dto.CustomerId && x.CompanyID == auth.CompanyId, ct);
			if (c == null) return NotFound(new { success = false });
			var (_, view, total, block, warn) = await PriceAsync(auth.CompanyId, dto);
			var outstanding = await _ar.CustomerOutstandingAsync(auth.CompanyId, c.ID);
			return Ok(new { success = block == null, message = block, warning = warn, lines = view, total, creditLimit = c.CreditLimit, outstanding,
				overLimit = c.CreditLimit is > 0 && outstanding + total > c.CreditLimit.Value });
		}

		// POST /api/rep/order — save the sales order (inventory "doc", as on the web)
		[HttpPost("order")]
		public async Task<IActionResult> Order([FromBody] OrderDto dto, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null || !await _access.CanAsync("doc")) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			if (dto == null || dto.Lines == null || dto.Lines.Count == 0) return BadRequest(new { success = false, message = "The sales order must contain at least one line" });
			if (!await _db.Customers.AsNoTracking().AnyAsync(x => x.ID == dto.CustomerId && x.CompanyID == ctx.CompanyId && x.IsActive, ct)) return NotFound(new { success = false });
			if (dto.WarehouseId is > 0 && !await _access.CanUseWarehouseAsync(dto.WarehouseId.Value)) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var key = string.IsNullOrWhiteSpace(dto.ClientKey) ? null : dto.ClientKey.Trim();
			if (key is { Length: > 64 }) return BadRequest(new { success = false, message = "The order key is longer than 64 characters" });
			if (await ReplayAsync(ctx.CompanyId, key, ct) is IActionResult replay) return replay;
			var visits = new SalesRepRouteService(_db);
			// GAPS §19 van sales: a rep who keeps a van sells out of it unless the phone named another warehouse
			if (ctx.EmployeeId is int seller)
				dto.WarehouseId = SalesRepVanService.PickWarehouse(dto.WarehouseId, await new SalesRepVanService(_db).VanOfAsync(ctx.CompanyId, seller, ct));
			if (dto.VisitId is int checkVisit)
			{
				if (ctx.EmployeeId is not int me) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
				var (vok, verr) = await visits.CheckWorkableAsync(ctx.CompanyId, me, checkVisit, dto.CustomerId, DateTime.Now, ct);
				if (!vok) return BadRequest(new { success = false, message = verr });
			}
			var (lines, _, _, block, warn) = await PriceAsync(ctx.CompanyId, dto);
			if (block != null) return BadRequest(new { success = false, message = block });
			// GAPS §19 0.4: the order, its rep and key, and the visit's link stand or fall together.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				var (ok, err, so) = await _sell.CreateSalesOrderAsync(ctx.CompanyId, dto.CustomerId, dto.WarehouseId, DateTime.Today, null, dto.Notes, lines, null);
				if (!ok || so == null) { await tx.RollbackAsync(); return BadRequest(new { success = false, message = err }); }
				so.RepEmployeeID = ctx.EmployeeId;
				so.ClientKey = key;
				await _db.SaveChangesAsync(ct);
				// taken at a visit: the order's value is the visit's — and the day's achievement against the route's target
				if (dto.VisitId is int visitId && ctx.EmployeeId is int rep)
					await visits.RecordOrderAsync(ctx.CompanyId, rep, visitId, so.ID, so.GrandTotal, ct);
				await tx.CommitAsync();
				return Ok(new { success = true, id = so.ID, orderNo = so.OrderNo, total = so.GrandTotal, warning = warn });
			}
			catch (DbUpdateException) when (key != null)
			{
				// the same key arrived twice at once: the unique index kept one; answer with it
				await tx.RollbackAsync();
				return await ReplayAsync(ctx.CompanyId, key, ct) ?? StatusCode(409, new { success = false, message = "The order could not be saved; try again" });
			}
		}

		// ---------------- TODAY'S VISITS (the prototype's "rep" page) ----------------
		// The signed-in rep's own day: their route, its daily target and what the day's orders achieved, and the visits in
		// order — each with the customer's card facts. A rep only ever reads and moves THEIR visits (RepEmployeeID is the
		// caller's employee); there is no visit id a caller can use to reach another rep's day.

		private async Task<(CrossBuy.Models.Platform.BusinessContext? ctx, int rep)> RepAsync(CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			return ctx is { CompanyId: > 0, EmployeeId: int e } ? (ctx, e) : (null, 0);
		}

		// GET /api/rep/today?date= — the day (today by default), generated from the rep's active routes the first time
		[HttpGet("today")]
		public async Task<IActionResult> Today(DateTime? date = null, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);   // the same gate as the rest of the rep API
			if (!auth.Ok) return auth.Error!;
			var (ctx, rep) = await RepAsync(ct);
			if (ctx == null) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var svc = new SalesRepRouteService(_db);
			var day = (date ?? DateTime.Today).Date;
			var visits = await svc.DayAsync(ctx.CompanyId, rep, day, ct);
			var route = await svc.RouteOfAsync(ctx.CompanyId, rep, ct);
			var live = await svc.LiveOrderValuesAsync(ctx.CompanyId, visits.Where(v => v.SalesOrderID != null).Select(v => v.SalesOrderID!.Value), ct);   // a cancelled order counts for nothing
			var custIds = visits.Select(v => v.CustomerID).Distinct().ToList();
			var custs = await _db.Customers.AsNoTracking().Where(c => custIds.Contains(c.ID) && c.CompanyID == ctx.CompanyId).ToDictionaryAsync(c => c.ID, ct);
			var me = await _db.Employee.AsNoTracking().Where(e => e.ID == rep).Select(e => new { e.FullName, e.FullNameEn }).FirstOrDefaultAsync(ct);
			var rows = new List<object>();
			foreach (var v in visits)
			{
				var c = custs.GetValueOrDefault(v.CustomerID);
				rows.Add(new
				{
					id = v.ID, customerId = v.CustomerID, customer = c == null ? "" : Pick(c.Name, c.NameEn), address = c?.Address,
					plannedTime = v.PlannedTime?.ToString(@"hh\:mm"), status = v.Status, arrivedAt = v.ArrivedAt, completedAt = v.CompletedAt,
					orderTotal = SalesRepRouteService.Achieved(v, live), collected = v.Collected, outcome = v.Outcome,
					outstanding = c == null ? 0 : await _ar.CustomerOutstandingAsync(ctx.CompanyId, c.ID),
				});
			}
			return Ok(new
			{
				success = true, currency = await CurrencyCodeAsync(ctx.CompanyId), date = day,
				rep = me == null ? "" : Pick(me.FullName, me.FullNameEn),
				route = route == null ? null : new { id = route.ID, name = Pick(route.Name, route.NameEn), target = route.DailyTarget },
				achieved = visits.Sum(v => SalesRepRouteService.Achieved(v, live)), collected = visits.Sum(v => v.Collected),
				left = visits.Count(v => v.Status is SalesRepVisit.Planned or SalesRepVisit.Arrived),
				visits = rows,
			});
		}

		// POST /api/rep/visits/{id}/arrive — the rep reached the customer (the first arrival is kept)
		[HttpPost("visits/{id:int}/arrive")]
		public async Task<IActionResult> Arrive(int id, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);   // the same gate as the rest of the rep API
			if (!auth.Ok) return auth.Error!;
			var (ctx, rep) = await RepAsync(ct);
			if (ctx == null) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var (ok, err, v) = await new SalesRepRouteService(_db).ArriveAsync(ctx.CompanyId, rep, id, ct);
			return ok ? Ok(new { success = true, arrivedAt = v!.ArrivedAt, status = v.Status }) : NotFound(new { success = false, message = err });
		}

		// POST /api/rep/visits/{id}/collected — RETIRED (GAPS §19 0.2). It added whatever amount the phone typed to the visit,
		// with no receipt behind it. A collection is now recorded by the server inside the receipt's own transaction
		// (POST /api/rep/collect, POST /api/rep/cheque with visitId). Nothing is written here.
		[HttpPost("visits/{id:int}/collected")]
		public async Task<IActionResult> Collected(int id, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);   // the same gate as before; it now writes nothing
			if (!auth.Ok) return auth.Error!;
			return StatusCode(StatusCodes.Status410Gone, new { success = false, message = "Collections are recorded with the receipt: use /api/rep/collect or /api/rep/cheque with the visit id" });
		}

		public sealed class CollectDto { public int CustomerId { get; set; } public decimal Amount { get; set; } public int CashAccountId { get; set; } public int? VisitId { get; set; } public string? Notes { get; set; } }

		// POST /api/rep/collect — cash from a customer: the receipt voucher, dated today by the server, and at a visit the
		// visit's collection, in one transaction (GAPS §19 0.1-0.3).
		[HttpPost("collect")]
		public async Task<IActionResult> Collect([FromBody] CollectDto dto, CancellationToken ct = default)
		{
			if (dto == null || dto.Amount <= 0) return BadRequest(new { success = false, message = "The amount must be positive" });
			var right = await CollectRightAsync(dto.CustomerId, ct);
			if (!right.Ok) return right.Error ?? StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			if (!await _db.Customers.AsNoTracking().AnyAsync(c => c.ID == dto.CustomerId && c.CompanyID == right.CompanyId && c.IsActive, ct)) return NotFound(new { success = false });
			if (await ThresholdRefusalAsync(right.CompanyId, right.EmployeeId, dto.Amount, ct) is string over) return BadRequest(new { success = false, message = over });
			var (_, rep) = await RepAsync(ct);
			if (!(await CollectAccountsAsync(right.CompanyId, right.ByRoute, rep, ct)).Any(a => a.ID == dto.CashAccountId))
				return BadRequest(new { success = false, message = "Choose one of the listed cash accounts" });
			var visits = new SalesRepRouteService(_db);
			if (dto.VisitId is int checkVisit)
			{
				var (vok, verr) = await visits.CheckWorkableAsync(right.CompanyId, rep, checkVisit, dto.CustomerId, DateTime.Now, ct);
				if (!vok) return BadRequest(new { success = false, message = verr });
			}
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (ok, err) = await _ar.CreateReceiptAsync(right.CompanyId, dto.CustomerId, DateTime.Today, dto.Amount, "Cash", dto.CashAccountId,
				string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(), right.EmployeeId);
			if (!ok) { await tx.RollbackAsync(); return BadRequest(new { success = false, message = err }); }
			if (dto.VisitId is int visitId)
			{
				var (cok, cerr) = await visits.RecordCollectionAsync(right.CompanyId, rep, visitId, dto.Amount, ct);
				if (!cok) { await tx.RollbackAsync(); return BadRequest(new { success = false, message = cerr }); }
			}
			await tx.CommitAsync();
			return Ok(new { success = true });
		}

		public sealed class CloseDto { public bool Skipped { get; set; } public string? Outcome { get; set; } }

		// POST /api/rep/visits/{id}/close — end the visit with what happened, or skip it with the reason
		[HttpPost("visits/{id:int}/close")]
		public async Task<IActionResult> Close(int id, [FromBody] CloseDto dto, CancellationToken ct = default)
		{
			var auth = await _guard.AuthorizeAsync("read", null, ct);   // the same gate as the rest of the rep API
			if (!auth.Ok) return auth.Error!;
			var (ctx, rep) = await RepAsync(ct);
			if (ctx == null || dto == null) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var (ok, err) = await new SalesRepRouteService(_db).CloseAsync(ctx.CompanyId, rep, id, dto.Skipped, dto.Outcome, ct);
			return ok ? Ok(new { success = true }) : BadRequest(new { success = false, message = err });
		}

		public sealed class ChequeDto { public int CustomerId { get; set; } public decimal Amount { get; set; } public string ChequeNo { get; set; } = ""; public DateTime DueDate { get; set; } public string? Bank { get; set; } public int? VisitId { get; set; } }

		// POST /api/rep/cheque — a customer's cheque: a receipt voucher on 1106 «cheques under collection» with the cheque
		// beside it (ChequeService), under the receipt's own gate, accounting "pay". At a visit, the visit records it.
		[HttpPost("cheque")]
		public async Task<IActionResult> Cheque([FromBody] ChequeDto dto, [FromServices] IJournalEntryService journals, CancellationToken ct = default)
		{
			if (dto == null) return BadRequest(new { success = false, message = "Invalid data" });
			var right = await CollectRightAsync(dto.CustomerId, ct);   // GAPS §19 0.1
			if (!right.Ok) return right.Error ?? StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			if (await ThresholdRefusalAsync(right.CompanyId, right.EmployeeId, dto.Amount, ct) is string over) return BadRequest(new { success = false, message = over });
			var (_, rep) = await RepAsync(ct);
			var visits = new SalesRepRouteService(_db);
			if (dto.VisitId is int checkVisit)
			{
				var (vok, verr) = await visits.CheckWorkableAsync(right.CompanyId, rep, checkVisit, dto.CustomerId, DateTime.Now, ct);
				if (!vok) return BadRequest(new { success = false, message = verr });
			}
			// GAPS §19 0.2: the cheque's receipt and the visit's collection in one transaction.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (ok, err, rc) = await new ChequeService(_db, _ar, journals, _currency).ReceiveAsync(right.CompanyId, dto.CustomerId, DateTime.Today, dto.Amount,
				dto.ChequeNo, dto.DueDate, dto.Bank, null, right.EmployeeId, User?.Identity?.Name, ct);
			if (!ok) { await tx.RollbackAsync(); return BadRequest(new { success = false, message = err }); }
			if (dto.VisitId is int v)
			{
				var (cok, cerr) = await visits.RecordCollectionAsync(right.CompanyId, rep, v, dto.Amount, ct);
				if (!cok) { await tx.RollbackAsync(); return BadRequest(new { success = false, message = cerr }); }
			}
			await tx.CommitAsync();
			return Ok(new { success = true, receiptNo = rc!.ReceiptNo });
		}

		// GET /api/rep/cash-accounts — where a collection may be received (the same cash & bank accounts as the web
		// receipt screen: postable accounts under 1101). Accounting "pay", as the receipt itself.
		[HttpGet("cash-accounts")]
		public async Task<IActionResult> CashAccounts(CancellationToken ct = default)
		{
			var right = await CollectRightAsync(null, ct);   // GAPS §19 0.1
			if (!right.Ok) return right.Error ?? StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var (_, rep) = await RepAsync(ct);
			var accounts = (await CollectAccountsAsync(right.CompanyId, right.ByRoute, rep, ct))
				.Select(a => new { id = a.ID, code = a.Code, name = Pick(a.Name, a.NameEn) });
			return Ok(new { success = true, data = accounts });
		}

		// GET /api/rep/van?q=&page= — the signed-in rep's van and what it holds (GAPS §19 van sales). Inventory "read".
		// A rep with no van gets van = null; only the caller's own van is ever read.
		[HttpGet("van")]
		public async Task<IActionResult> Van(string? q, int page = 1, CancellationToken ct = default)
		{
			var (ctx, rep) = await RepAsync(ct);
			if (ctx == null || !await _access.CanAsync("read")) return StatusCode(403, new { success = false, message = "You do not have permission to perform this action" });
			var svc = new SalesRepVanService(_db);
			var van = await svc.VanOfAsync(ctx.CompanyId, rep, ct);
			if (van == null) return Ok(new { success = true, van = (object?)null, data = Array.Empty<object>(), total = 0 });
			var w = await _db.Warehouses.AsNoTracking().Where(x => x.ID == van.Value).Select(x => new { x.ID, x.Code, x.Name, x.NameEn }).FirstAsync(ct);
			var (rows, total) = await svc.StockAsync(ctx.CompanyId, van.Value, q, page, 50, ct);
			return Ok(new
			{
				success = true, van = new { id = w.ID, code = w.Code, name = Pick(w.Name, w.NameEn) }, total,
				data = rows.Select(r => new { itemId = r.ItemId, code = r.Code, name = Pick(r.Name, r.NameEn), qty = r.Qty }),
			});
		}
	}
}
