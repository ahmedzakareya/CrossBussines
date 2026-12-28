using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// D1 — the code status. A doctor records it on the patient's file (the doctor's right, consult, and the record's own
	// gate are the screen's attributes; the service also requires an active practitioner who is this employee). The
	// company's code-status settings are on the downtime screen, for the hospital's managers.
	public partial class HospitalController
	{
		[HttpPost("Patient/{id:int}/CodeStatus"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "id")]
		public async Task<IActionResult> SaveCodeStatus(int id, [FromBody] HospitalCodeStatusInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await new HospitalCodeStatusService(_db).SetAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Wards/Downtime/CodeStatusSettings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("the company's code-status settings")]
		public async Task<IActionResult> SaveCodeStatusSettings([FromBody] HospitalCodeStatusSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await new HospitalCodeStatusService(_db).SavePolicyAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
