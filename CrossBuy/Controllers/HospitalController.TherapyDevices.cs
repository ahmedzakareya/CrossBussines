using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// SQL-137 — infusion pumps and ventilators, READ ONLY: every reading they sent, placed on the patient its bed and file
	// number name. No action: nothing is charted from here and nothing is sent to a device. `admit` (the ward's nursing work).
	public partial class HospitalController
	{
		[HttpGet("Wards/Pumps")]
		[HospitalPerm(HospitalActions.Admit)]
		public async Task<IActionResult> TherapyDevices(string? q, string? kind, string? status, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20;
			if (!string.IsNullOrEmpty(kind) && !HospitalTherapyDeviceKind.All.Contains(kind)) kind = null;
			if (!string.IsNullOrEmpty(status) && !HospitalTherapyReadingStatus.All.Contains(status)) status = null;
			var svc = ActivatorUtilities.CreateInstance<HospitalTherapyDeviceService>(HttpContext.RequestServices, DevVitalSvc);
			var (rows, total, ready) = await svc.ListAsync(ctx, q, kind, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Kind = kind; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size);
			ViewBag.Total = total; ViewBag.Ready = ready;
			return View(rows);
		}
	}
}
