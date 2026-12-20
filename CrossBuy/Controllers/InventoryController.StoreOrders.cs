using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// GAPS §22 PHASE 1: THE ONLINE STORE'S ORDERS, ON THE STAFF SIDE.
	//
	// A shopper's order arrives as a web order (StoreOrders) and nothing else. Here an employee with the sales
	// document right ("doc", the same right that creates a sales order by hand) accepts it - which creates the customer
	// (or finds them by phone) and the sales order in one transaction - or rejects it with a reason. The store's
	// delivery fee and stock policy are a company setting, changed with the module's "manage" right.
	//
	// Messages travel as English keys in TempData and each view translates them with its own localizer, so no key is
	// added to the shared resource files.
	// ==========================================================================================
	public partial class InventoryController
	{
		private IStoreOrderService StoreOrderSvc => HttpContext.RequestServices.GetRequiredService<IStoreOrderService>();
		private string? StaffUserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.Identity?.Name;

		[HttpGet][InvPerm("read")]
		public IActionResult StoreOrders() => View();   // shell; rows via StoreOrdersData

		[HttpGet][InvPerm("read")]
		public async Task<IActionResult> StoreOrdersData(string? q, string? status, int page = 1, int pageSize = 25)
		{
			var rows = StoreOrderSvc.Search(co, q, status);
			var total = await rows.CountAsync();
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var list = await rows.OrderByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			SetPaging(total, page, pageSize);
			return PartialView("_StoreOrderRows", list);
		}

		[HttpGet][InvPerm("read")]
		public async Task<IActionResult> StoreOrderDetails(int id)
		{
			var order = await StoreOrderSvc.GetAsync(co, id);
			if (order == null) { TempData["StoreOrderErr"] = StoreOrderService.ErrNotFound; return RedirectToAction(nameof(StoreOrders)); }
			ViewBag.Warehouses = await _warehouses.GetWarehousesAsync(co);
			ViewBag.SalesOrderNo = order.SalesOrderId == null ? null
				: await _context.SalesOrders.AsNoTracking().Where(s => s.ID == order.SalesOrderId && s.CompanyID == co).Select(s => s.OrderNo).FirstOrDefaultAsync();
			return View(order);
		}

		[HttpPost][ValidateAntiForgeryToken][InvPerm("doc")]
		public async Task<IActionResult> AcceptStoreOrder(int id, int? warehouseId)
		{
			var (ok, err, soId) = await StoreOrderSvc.AcceptAsync(co, id, warehouseId, StaffUserId);
			if (!ok) { TempData["StoreOrderErr"] = err; return RedirectToAction(nameof(StoreOrderDetails), new { id }); }
			TempData["StoreOrderMsg"] = "The web order is accepted. Its sales order is ready for delivery.";
			return RedirectToAction(nameof(StoreOrderDetails), new { id });
		}

		[HttpPost][ValidateAntiForgeryToken][InvPerm("doc")]
		public async Task<IActionResult> RejectStoreOrder(int id, string? reason)
		{
			var (ok, err) = await StoreOrderSvc.RejectAsync(co, id, reason, StaffUserId);
			if (!ok)
			{
				// A missing or over-long reason belongs under the reason box; any other refusal goes above the page.
				TempData[err is StoreOrderService.ErrReason or StoreOrderService.ErrTooLong ? "StoreOrderReasonErr" : "StoreOrderErr"] = err;
				TempData["StoreOrderReason"] = reason;
				return RedirectToAction(nameof(StoreOrderDetails), new { id });
			}
			TempData["StoreOrderMsg"] = "The web order is rejected.";
			return RedirectToAction(nameof(StoreOrderDetails), new { id });
		}

		[HttpGet][InvPerm("manage")]
		public async Task<IActionResult> StoreSettings()
		{
			ViewBag.Meta = await HttpContext.RequestServices.GetRequiredService<IStoreCatalogService>().GetStoreMetaAsync(co);
			return View(await StoreOrderSvc.GetSettingsAsync(co));
		}

		[HttpPost][ValidateAntiForgeryToken][InvPerm("manage")]
		public async Task<IActionResult> StoreSettings(decimal shippingFee, decimal? freeShippingFrom, bool sellOutOfStock, int maxQtyPerLine)
		{
			var input = new StoreSetting { CompanyID = co, ShippingFee = shippingFee, FreeShippingFrom = freeShippingFrom, SellOutOfStock = sellOutOfStock, MaxQtyPerLine = maxQtyPerLine };
			var (ok, errors) = await StoreOrderSvc.SaveSettingsAsync(co, input, StaffUserId);
			if (!ok)
			{
				ViewBag.Errors = errors;
				ViewBag.Meta = await HttpContext.RequestServices.GetRequiredService<IStoreCatalogService>().GetStoreMetaAsync(co);
				return View(input);
			}
			TempData["StoreOrderMsg"] = "The store settings are saved.";
			return RedirectToAction(nameof(StoreSettings));
		}
	}
}
