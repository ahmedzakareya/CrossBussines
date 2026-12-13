using CrossBuy.Models;
using CrossBuy.BL;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// DENTAL PHASE 3 — the dental practice's indicators (HospitalDentalKpiService decides every figure).
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalDentalKpiService? _dentalKpis;
		private HospitalDentalKpiService DentalKpiSvc => _dentalKpis ??= ActivatorUtilities.CreateInstance<HospitalDentalKpiService>(HttpContext.RequestServices, DentalSvc);

		[HttpGet("Dental/Indicators")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DentalIndicators(int days = 30, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var model = await DentalKpiSvc.KpisAsync(ctx, days, DateTime.UtcNow, DateTime.Now, ct);
			if (model == null) return Forbid();
			Chrome();
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			return View(model);
		}
	}
}
