using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Controllers
{
	// sg109 — the sign-in code from an authenticator app: the patient sets up their own app here. The account is the
	// signed-in one (MeAsync); no id is read from the route or the form. The page that shows the key is never stored by
	// the browser, and once the app is set up it shows nothing of the key again.
	public partial class PatientPortalController
	{
		private Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users> PortalUsers =>
			HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>>();

		private void NoStore()
		{
			Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
			Response.Headers.Pragma = "no-cache";
			Response.Headers.Expires = "0";
		}

		[HttpGet("Security")]
		public async Task<IActionResult> Security(CancellationToken ct = default)
		{
			NoStore();
			if (await MeAsync(ct) is not { } me) return NotAPatient();
			await PrepareAsync(me, "security", ct);
			var user = me.Account.UserId == null ? null : await PortalUsers.FindByIdAsync(me.Account.UserId);
			if (user == null) return NotAPatient();
			var offered = HospitalAuthenticatorRules.AppCode(ViewBag.Settings as HospitalPortalSettings);
			return View(await Auth.PageAsync(user, offered));
		}

		[HttpPost("Security/Authenticator"), ValidateAntiForgeryToken]
		public async Task<IActionResult> ConfirmAuthenticator([FromBody] HospitalAuthenticatorConfirmInput input, CancellationToken ct = default)
		{
			NoStore();
			if (await MeAsync(ct) is not { } me || input == null) return Unauthorized();
			if (!HospitalAuthenticatorRules.AppCode(await Rules.SettingsAsync(me.Ctx, ct)))
				return base.Json(new { ok = false, error = _t[HospitalAuthenticatorRules.NotOffered].Value });
			var user = me.Account.UserId == null ? null : await PortalUsers.FindByIdAsync(me.Account.UserId);
			if (user == null) return Unauthorized();
			var r = await Auth.ConfirmAsync(user, input.Code);
			if (r.Ok) return base.Json(new { ok = true });
			// the portal's Json(HospitalResult) carries no field: a refusal names its field here, so it stands under it
			return base.Json(new { ok = false, field = r.Field, error = _t[r.Error!, r.Args ?? Array.Empty<object>()].Value });
		}
	}
}
