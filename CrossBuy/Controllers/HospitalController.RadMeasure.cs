using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL p118 B2 — the ultrasound machine's measurements added to the report's draft. The same right as the report
	// itself (RadReport): the button on the card is shown only to who holds it.
	public partial class HospitalController
	{
		private HospitalRadMeasureService? _radMeasureSvc;
		private HospitalRadMeasureService RadMeasureSvc => _radMeasureSvc ??= ActivatorUtilities.CreateInstance<HospitalRadMeasureService>(HttpContext.RequestServices, _rad);

		[HttpPost("Radiology/{id:int}/Measurements/Insert"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.RadReport)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadMeasureInsert(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await RadMeasureSvc.InsertAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
