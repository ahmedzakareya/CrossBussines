using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CrossBuy.Controllers
{
	// DENTAL PHASE 3j — the standalone dental clinic: the facility's mode is read once per request; the menu follows it
	// (Chrome) and the hospital's landing pages open the chair schedule in a dental clinic.
	public partial class HospitalController
	{
		private string? _practiceMode;

		public sealed class HospitalPracticeModeInput { public string? Mode { get; set; } }

		public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			var ctx = await ContextAsync(HttpContext.RequestAborted);
			if (ctx != null) _practiceMode = await HospitalPracticeModeRules.ModeAsync(_db, ctx.CompanyId, HttpContext.RequestAborted);
			if (HospitalPracticeMode.IsDentalClinic(_practiceMode) && HttpMethods.IsGet(Request.Method) && Request.Headers.XRequestedWith != "XMLHttpRequest"
				&& context.ActionDescriptor.RouteValues.TryGetValue("action", out var action) && action != null && HospitalPracticeModeRules.HospitalLandings.Contains(action))
			{
				context.Result = RedirectToAction("Dental");
				return;
			}
			await next();
		}

		[HospitalReceptionAllowed]   // H156: administrative, beside the billing settings
		[HttpPost("Settings/PracticeMode"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> SavePracticeMode([FromBody] HospitalPracticeModeInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var r = await HospitalPracticeModeRules.SetAsync(_db, _access, ctx, input.Mode, ctx.EmployeeId, ct);
			if (!r.Ok && r.Error == HospitalPracticeModeRules.UnknownMode) return Json(new { ok = false, error = _t[r.Error].Value, field = "mode" });
			return Result(r);
		}
	}
}
