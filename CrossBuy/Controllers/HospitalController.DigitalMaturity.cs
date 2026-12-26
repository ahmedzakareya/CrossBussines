using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — sg107: the digital-maturity (HIMSS EMRAM) screen. Read-only: the closed-loop and order-entry measures of
	// a period (EMRAM reads the previous four full months), the whole hospital month by month, and each ward. Aggregates
	// only - counts per ward and month, never a patient - and a ward's cell under five acts is not shown. Printed through
	// Report Studio (Hospital.HimssEvidence), which reads the same service.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed record HospitalDigitalMaturityPage(DateTime From, DateTime ToExclusive, int? Ward, IReadOnlyList<HospitalHimssRow> Rows,
			IReadOnlyList<HospitalWardOption> Wards, int WardStockOrders, IReadOnlyList<DateTime> Months);

		[HttpGet("Quality/DigitalMaturity")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DigitalMaturity(DateTime? from, DateTime? to, int? ward, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var today = HospitalNursingService.UtcToWard(DateTime.UtcNow).Date;
			var (f, t) = HospitalHimssRules.DefaultPeriod(today);
			// the screen's dates are inclusive days; the period is [from, to + 1 day), at most two years, never in the future
			if (from is DateTime a && to is DateTime b && a.Date <= b.Date)
			{
				f = a.Date; t = b.Date.AddDays(1);
				if (t > today.AddDays(1)) t = today.AddDays(1);
				if (f < t.AddMonths(-24)) f = t.AddMonths(-24);
				if (f >= t) (f, t) = HospitalHimssRules.DefaultPeriod(today);
			}
			var (rows, data) = await ActivatorUtilities.CreateInstance<HospitalDigitalMaturityService>(HttpContext.RequestServices).RowsAsync(ctx, f, t, ct);
			int? w = ward is int x && (x == HospitalHimssRules.NotOnAWard || data.Wards.Any(o => o.Id == x)) ? x : null;
			return View(new HospitalDigitalMaturityPage(f, t, w, rows, data.Wards, data.WardStockOrders, HospitalHimssRules.Months(f, t)));
		}
	}
}
