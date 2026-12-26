using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models;
using CrossBuy.Models.Context.Inventory;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Auto-replenishment: the scheduled arm of suggested purchasing. The screen turns the night job on/off,
	// sets its cadence, previews what it WOULD draft now (open-PO guard applied), and can run it once by hand.
	// All three — screen, "run now", and the background worker — go through the one AutoReplenishService, so
	// they never disagree, and every purchase order is drafted by the single procurement writer.
	public partial class InventoryController
	{
		[HttpGet]
		[InvPerm("purchase")] public async Task<IActionResult> AutoReplenish(int? warehouseId, [FromServices] IAutoReplenishService repl, CancellationToken ct = default)
		{
			var cfg = await repl.GetConfigAsync(co, ct);
			var wh = warehouseId ?? cfg.WarehouseId;
			var baskets = await repl.PreviewAsync(co, wh, ct);
			ViewData["PageAiKey"] = AutoReplenishPage.PageKey;
			return View(new AutoReplenishVm { Config = cfg, Baskets = baskets, WarehouseId = wh });
		}

		[HttpPost][ValidateAntiForgeryToken]
		[InvPerm("purchase")]
		public async Task<IActionResult> SaveAutoReplenish(bool enabled, int intervalHours, int? warehouseId,
			[FromServices] IAutoReplenishService repl, CancellationToken ct = default)
		{
			await repl.SaveConfigAsync(co, enabled, intervalHours, warehouseId, ct);
			TempData["InvMsg"] = L["Auto-replenishment settings saved"].Value;
			return RedirectToAction(nameof(AutoReplenish), new { warehouseId });
		}

		[HttpPost][ValidateAntiForgeryToken]
		[InvPerm("purchase")]
		public async Task<IActionResult> RunAutoReplenishNow(int? warehouseId,
			[FromServices] IAutoReplenishService repl, CancellationToken ct = default)
		{
			var res = await repl.GenerateAsync(co, warehouseId, User?.Identity?.Name, manual: true, ct);
			if (res.Created > 0)
				TempData["InvMsg"] = L["{0} draft order(s) created: {1}", res.Created, string.Join(", ", res.Orders)].Value;
			else if (res.SkippedNoVendor > 0)
				TempData["InvErr"] = L["Nothing to order: the below-reorder items have no supplier history yet"].Value;
			else
				TempData["InvErr"] = L["Nothing below reorder to order"].Value;
			return RedirectToAction(nameof(AutoReplenish), new { warehouseId });
		}
	}

	public sealed class AutoReplenishVm
	{
		public AutoReplenishConfig Config { get; set; } = new();
		public IReadOnlyList<ReplenishBasket> Baskets { get; set; } = System.Array.Empty<ReplenishBasket>();
		public int? WarehouseId { get; set; }
		public int ReadyBaskets => Baskets.Count(b => b.Assigned);
		public int ReadyLines => Baskets.Where(b => b.Assigned).Sum(b => b.Lines.Count);
		public int NoVendorLines => Baskets.Where(b => !b.Assigned).Sum(b => b.Lines.Count);
		public decimal ReadyValue => Baskets.Where(b => b.Assigned).Sum(b => b.Total);
	}
}
