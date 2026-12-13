using CrossBuy.Models.Menu;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// HM-EXP2 — EXPIRY COVERAGE cockpit at /hyper/stock/expiry.
	//
	// The expiry ENGINE is already built and needs no second copy:
	//   • StockService issues nearest-expiry-first (FEFO), skips expired batches, and blocks selling
	//     un-batched stock that would bypass expiry (HM-D8).
	//   • /Inventory/ExpiryAlerts already lists expired + soon-to-expire batches with days remaining.
	//   • The till now ENFORCES it: HyperPosController refuses an expired line when the branch's
	//     ExpiryControl capability is on.
	//
	// The one gap the /hyper/plan blueprint names for "expiry" is COVERAGE, not a feature: Item.TrackExpiry
	// is on for only a slice of the catalogue, so every line without it is invisible to all of the above.
	// Nothing in the product measures that slice. This read-only screen does — per category, with the live
	// stock exposure — and routes the fix to the item screen.
	//
	// It deliberately does NOT bulk-flip TrackExpiry here: turning it on for an item that already holds
	// un-batched on-hand makes that stock FEFO-invisible and BLOCKS its sale until an opening batch is
	// assigned (HM-D8). Enabling must pair with capturing that batch, which belongs on the item screen,
	// not behind a blind toggle on a dashboard.
	public partial class HyperController
	{
		[HttpGet("stock/expiry")]
		public async Task<IActionResult> ExpiryControl(int? branchId = null, int days = 30)
		{
			if (days < 1) days = 30;
			ViewBag.SidebarMenu = MainMenu.Hyper();
			ViewBag.Days = days;

			var branches = await _db.Branches.AsNoTracking()
				.Where(b => b.CompanyID == PosCompanyId && b.ActivityPresetCode == "Hyper").OrderBy(b => b.ID)
				.Select(b => new HyperBranchItem { Id = b.ID, Name = b.Name, NameAr = b.NameAr })
				.ToListAsync();
			ViewBag.HyperBranches = branches;

			var cur = branchId ?? (branches.Count > 0 ? branches[0].Id : (int?)null);
			if (cur != null)
			{
				ViewBag.Branch = await _db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.ID == cur.Value);
				ViewBag.ExpiryCapOn = await _pos.IsCapabilityEnabledAsync(cur.Value, "ExpiryControl");
			}

			int co = PosCompanyId;
			var today = DateTime.Today;

			// Active, stockable items — the set the expiry engine is meant to protect.
			var items = await _db.Items.AsNoTracking()
				.Where(i => i.CompanyID == co && i.IsActive && i.ItemType == "Stockable")
				.Select(i => new { i.ID, i.ItemCategoryId, i.TrackExpiry })
				.ToListAsync();

			var cats = await _db.ItemCategories.AsNoTracking()
				.Where(c => c.CompanyID == co)
				.Select(c => new { c.ID, c.Name, c.NameEn })
				.ToListAsync();
			var catMap = cats.ToDictionary(c => c.ID, c => (c.Name, c.NameEn));

			// Live on-hand per item, summed across warehouses. Untracked items that actually HOLD stock
			// are the real exposure — a tracked flag on a zero-stock item protects nothing today.
			var onHand = await _db.StockBalances.AsNoTracking()
				.Where(s => s.CompanyID == co && s.QtyOnHand > 0)
				.GroupBy(s => s.ItemId)
				.Select(g => new { ItemId = g.Key, Val = g.Sum(x => x.TotalValue) })
				.ToListAsync();
			var onHandVal = onHand.ToDictionary(x => x.ItemId, x => x.Val);

			int total = items.Count;
			int tracked = items.Count(i => i.TrackExpiry);

			int exposedItems = 0; decimal exposedValue = 0m;
			foreach (var i in items)
				if (!i.TrackExpiry && onHandVal.TryGetValue(i.ID, out var v) && v != 0m) { exposedItems++; exposedValue += v; }

			var catRows = items.GroupBy(i => i.ItemCategoryId).Select(g =>
			{
				string? nameAr = null, nameEn = null;
				if (catMap.TryGetValue(g.Key, out var nm)) { nameAr = nm.Item1; nameEn = nm.Item2; }
				int exposed = g.Count(i => !i.TrackExpiry && onHandVal.TryGetValue(i.ID, out var v) && v != 0m);
				return new HyperExpiryCatRow
				{
					Name = string.IsNullOrWhiteSpace(nameAr) ? null : nameAr,
					NameEn = string.IsNullOrWhiteSpace(nameEn) ? null : nameEn,
					Total = g.Count(),
					Tracked = g.Count(i => i.TrackExpiry),
					ExposedWithStock = exposed
				};
			}).Where(r => r.Total > 0)
			  .OrderByDescending(r => r.ExposedWithStock).ThenBy(r => r.Pct).ThenByDescending(r => r.Untracked)
			  .ToList();

			// Headline batch counts. The full, stock-accurate list lives at /Inventory/ExpiryAlerts; this is
			// just the number on the door, read from the same StockBatch rows, not a second engine.
			var expiries = await _db.StockBatches.AsNoTracking()
				.Where(b => b.CompanyID == co && b.ExpiryDate != null)
				.Select(b => b.ExpiryDate!.Value)
				.ToListAsync();
			int expiredBatches = expiries.Count(d => d.Date < today);
			int expiringBatches = expiries.Count(d => d.Date >= today && d.Date <= today.AddDays(days));

			var vm = new HyperExpiryVm
			{
				TotalItems = total,
				Tracked = tracked,
				ExposedItems = exposedItems,
				ExposedValue = exposedValue,
				ExpiredBatches = expiredBatches,
				ExpiringBatches = expiringBatches,
				Categories = catRows
			};
			return View("~/Views/Hyper/ExpiryControl.cshtml", vm);
		}
	}

	public class HyperExpiryVm
	{
		public int TotalItems { get; set; }
		public int Tracked { get; set; }
		public int ExposedItems { get; set; }
		public decimal ExposedValue { get; set; }
		public int ExpiredBatches { get; set; }
		public int ExpiringBatches { get; set; }
		public List<HyperExpiryCatRow> Categories { get; set; } = new();
		public int Untracked => TotalItems - Tracked;
		public int Pct => TotalItems == 0 ? 0 : (int)System.Math.Round(100.0 * Tracked / TotalItems);
	}

	public class HyperExpiryCatRow
	{
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public int Total { get; set; }
		public int Tracked { get; set; }
		public int ExposedWithStock { get; set; }
		public int Untracked => Total - Tracked;
		public int Pct => Total == 0 ? 0 : (int)System.Math.Round(100.0 * Tracked / Total);
	}
}
