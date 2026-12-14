using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Controllers
{
	// Dental phase 3f — the patient's treatment plans: read them, accept a phase with an electronic signature, pay the
	// deposit through the payment link. The gate is the account's own people (HospitalPortalDentalService).
	public partial class PatientPortalController
	{
		private HospitalPortalDentalService? _portalDental;
		private HospitalPortalDentalService PortalDental => _portalDental ??= ActivatorUtilities.CreateInstance<HospitalPortalDentalService>(HttpContext.RequestServices,
			Dental, ActivatorUtilities.CreateInstance<HospitalDentalPlanTermsService>(HttpContext.RequestServices, Dental,
				ActivatorUtilities.CreateInstance<HospitalDepositService>(HttpContext.RequestServices, ActivatorUtilities.CreateInstance<HospitalBillingService>(HttpContext.RequestServices))),
			ActivatorUtilities.CreateInstance<HospitalInsuranceService>(HttpContext.RequestServices));

		[HttpGet("TreatmentPlans")]
		public async Task<IActionResult> TreatmentPlans(CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return NotAPatient();
			await PrepareAsync(me, "plans", ct);
			return View(await PortalDental.PlansAsync(me.Ctx, me.Account.ID, DateTime.UtcNow, NowLocal.Date, ct));
		}

		[HttpPost("TreatmentPlans/Phase/{id:int}/Accept"), ValidateAntiForgeryToken]
		public async Task<IActionResult> TreatmentPlanAccept(int id, [FromBody] HospitalPortalDentalAcceptInput input, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return Unauthorized();
			var r = await PortalDental.AcceptAsync(me.Ctx, me.Account.ID, id, input?.Signature, input?.Agree == true,
				HttpContext.Connection.RemoteIpAddress?.ToString(), DateTime.UtcNow, ct);
			if (r.Ok || r.Error == "not_found") return Json(r);
			// the owner's rule: a refusal stands under the control it is about
			string field = r.Error == HospitalPortalDentalRules.SignYourName ? "signature" : r.Error == HospitalPortalDentalRules.TickAgree ? "agree" : "phase";
			return base.Json(new { ok = false, field, error = _t[r.Error!].Value });
		}
	}

	public sealed class HospitalPortalDentalAcceptInput
	{
		public string? Signature { get; set; }
		public bool Agree { get; set; }
	}
}
