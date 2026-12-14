using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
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

		private HospitalSurveyService? _surveys;
		private HospitalSurveyService Surveys => _surveys ??= new HospitalSurveyService(_db, _access);
		private HospitalDentalAfterCareService? _afterCare;
		private HospitalDentalAfterCareService AfterCare => _afterCare ??= new HospitalDentalAfterCareService(_db, _access);

		[HttpGet("TreatmentPlans")]
		public async Task<IActionResult> TreatmentPlans(CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return NotAPatient();
			await PrepareAsync(me, "plans", ct);
			// dental phase 3g: the care instructions of the recent sessions, and the sessions the patient may still rate
			var now = DateTime.UtcNow;
			var people = await Booking.ClinicalPeopleAsync(me.Ctx, me.Account.ID, ct);
			var ids = people.Select(p => p.PatientId).ToHashSet();
			var rateable = await Surveys.DentalRateableAsync(me.Ctx, ids, now, ct);
			ViewBag.AfterCare = await AfterCare.ForPeopleAsync(me.Ctx, people, rateable, now, ct);
			ViewBag.RateQuestions = await Surveys.PortalQuestionsAsync(me.Ctx, HospitalSurveyKind.Dental, ct);
			return View(await PortalDental.PlansAsync(me.Ctx, me.Account.ID, now, NowLocal.Date, ct));
		}

		/// Dental phase 3g: the patient rates a treatment session (H65 survey, kind Dental); a refusal stands under its control.
		[HttpPost("TreatmentPlans/Session/{id:int}/Rate"), ValidateAntiForgeryToken]
		public async Task<IActionResult> TreatmentSessionRate(int id, [FromBody] HospitalPortalRateInput input, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me || input == null) return Unauthorized();
			var people = (await Booking.ClinicalPeopleAsync(me.Ctx, me.Account.ID, ct)).Select(p => p.PatientId).ToList();
			var r = await Surveys.TakeFromPortalAsync(me.Ctx, me.Account.ID, people, new HospitalSurveyInput
			{
				Kind = HospitalSurveyKind.Dental, EpisodeId = id, Scores = input.Scores ?? new(), Recommend = input.Recommend, Comment = input.Comment, Anonymous = input.Anonymous,
			}, DateTime.UtcNow, ct);
			if (r.Ok || r.Error == "not_found") return Json(r);
			string field = r.Error switch { "Answer every question" => "questions", "Answer how likely you are to recommend us" => "recommend", "A text is too long" => "comment", _ => "rate" };
			return base.Json(new { ok = false, field, error = _t[r.Error!].Value });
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

	public sealed class HospitalPortalRateInput
	{
		public Dictionary<int, int>? Scores { get; set; }
		public int? Recommend { get; set; }
		public string? Comment { get; set; }
		public bool Anonymous { get; set; }
	}

	public sealed class HospitalPortalDentalAcceptInput
	{
		public string? Signature { get; set; }
		public bool Agree { get; set; }
	}
}
