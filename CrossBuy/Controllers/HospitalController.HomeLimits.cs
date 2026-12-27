using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// p137 — home readings, stage 3: the doctor sets one patient's home-reading alert limits on the patient's trend (or puts
	// them back to the company's defaults). The doctor's right (consult) and the record's own gate (a restricted file) are
	// the screen's attributes; a refusal stands in red under the field it is about.
	public partial class HospitalController
	{
		[HttpPost("Patient/{id:int}/HomeLimits"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "id")]
		public async Task<IActionResult> SaveHomeLimits(int id, [FromBody] HospitalHomeLimitsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await new HospitalHomeAlertService(_db).SaveLimitsAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
