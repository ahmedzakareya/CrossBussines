using CrossBuy.BL;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ===== QR SELF-ORDERING — the GUEST-facing, ANONYMOUS lane =====
	//
	// A guest scans the QR on their table and lands on /order/{token}. The opaque token is the only credential:
	// it resolves to exactly one table (hence one branch and company), the scope is pinned to that company inside
	// SelfOrderService, and the guest may only ADD items + send them to the kitchen. No sign-in, no pay, no void,
	// no reading another table's bill. Everything accounting happens later, at the cashier terminal.
	//
	// DELIBERATELY NOT [SessionValidation]. This is the one POS surface with no employee behind it. It touches no
	// GL and no stock itself — it reuses IPosOrderService, which does — so the public exposure is an order a waiter
	// could equally have typed. Abuse is bounded by physical presence (you need the printed code) and by the line
	// caps in SelfOrderService.
	[AllowAnonymous]
	public class SelfOrderController : Controller
	{
		private readonly SelfOrderService _self;
		public SelfOrderController(SelfOrderService self) { _self = self; }

		// The guest page: the branch menu for this table, or a friendly closed/invalid notice.
		// Two routes: /order/{token} (what the setup page prints) and /t/{token} (the shorter reserved URL the
		// existing per-table QR image generator — PosController.TableQr(int id) — already encodes).
		[HttpGet("/order/{token}")]
		[HttpGet("/t/{token}")]
		public async Task<IActionResult> Menu(string token)
		{
			var ctx = await _self.ResolveAsync(token);
			if (ctx == null) { ViewBag.Reason = "invalid"; return View("Closed"); }
			if (!ctx.Enabled) { ViewBag.Reason = "disabled"; ViewBag.Ctx = ctx; return View("Closed"); }
			ViewBag.Ctx = ctx;
			ViewBag.Token = token;
			ViewBag.Menu = await _self.GetMenuAsync(ctx);
			return View("Menu");
		}

		// The modifier chooser for one item (same options the cashier sees).
		[HttpGet("/order/{token}/modifiers/{itemId:int}")]
		public async Task<IActionResult> Modifiers(string token, int itemId)
		{
			var ctx = await _self.ResolveAsync(token);
			if (ctx == null || !ctx.Enabled) return Json(new { ok = false });
			var groups = await _self.GetItemModifiersAsync(ctx, itemId);
			return Json(new { ok = true, groups });
		}

		public class PlaceLine { public int itemId { get; set; } public decimal qty { get; set; } = 1; public List<int>? optionIds { get; set; } }
		public class PlaceRequest { public List<PlaceLine>? lines { get; set; } }

		// Submit the guest's cart: adds the lines to the table's order and fires them to the kitchen.
		[HttpPost("/order/{token}/place")]
		[IgnoreAntiforgeryToken]
		[AnonymousByDesign(
			"A seated guest adds items to THEIR table's bill, authorized by physical possession of the table's printed " +
			"QR token — there is no employee to sign in at a table. The opaque token resolves to exactly one table (hence " +
			"one branch/company, to which the scope is pinned); the guest can only ADD menu items of that branch and send " +
			"them to the kitchen — never pay, void, discount, or read another table. Orders settle later at the cashier. " +
			"Submits are capped (lines/qty) and the branch must have the QrOrder capability enabled; an invalid token is refused.")]
		public async Task<IActionResult> Place(string token, [FromBody] PlaceRequest req)
		{
			var lines = (req?.lines ?? new()).Select(l => new SelfOrderLineInput { ItemId = l.itemId, Qty = l.qty, OptionIds = l.optionIds }).ToList();
			var (ok, err, orderId) = await _self.PlaceAsync(token, lines);
			return Json(new { ok, error = err, orderId });
		}

		// Poll the table's order status (what reached the kitchen, the running total).
		[HttpGet("/order/{token}/status/{orderId:int}")]
		public async Task<IActionResult> Status(string token, int orderId)
		{
			var s = await _self.StatusAsync(token, orderId);
			if (s == null) return Json(new { ok = false });
			return Json(new { ok = true, status = s.Status, grandTotal = s.GrandTotal, lines = s.Lines });
		}
	}
}
