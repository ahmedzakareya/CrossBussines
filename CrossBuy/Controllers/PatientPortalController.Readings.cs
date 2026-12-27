using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// p136 — home readings, stage 1: the patient enters a home blood pressure or glucose reading and sees their own list.
	// The patient is the signed-in account's own file (MeAsync pins the company and the account); no id is read from the
	// route or the form. A refusal stands in red under the field it is about.
	public partial class PatientPortalController
	{
		private HospitalHomeReadingService? _home;
		// p137: the alert's notice to the doctor goes through the platform's notifications (resolved on use)
		private HospitalHomeReadingService Home => _home ??= new HospitalHomeReadingService(_db,
			HttpContext?.RequestServices?.GetService(typeof(CrossBuy.BL.INotificationService)) as CrossBuy.BL.INotificationService,
			HttpContext?.RequestServices?.GetService(typeof(CrossBuy.BL.Platform.IPlatformRoleDirectory)) as CrossBuy.BL.Platform.IPlatformRoleDirectory);   // p137c

		[HttpGet("Readings")]
		public async Task<IActionResult> Readings(CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me) return NotAPatient();
			await PrepareAsync(me, "readings", ct);
			var s = (HospitalPortalSettings)ViewBag.Settings;
			ViewBag.Refusal = HospitalHomeReadingService.AccountRefusal(s, me.Account) is string why ? _t[why].Value : null;
			ViewBag.NowLocal = NowLocal;
			return View(await Home.MineAsync(me.Ctx, me.Account, ct));
		}

		[HttpPost("Readings"), ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveReading([FromBody] HospitalHomeReadingInput input, CancellationToken ct = default)
		{
			if (await MeAsync(ct) is not { } me || input == null) return Unauthorized();
			var s = await Rules.SettingsAsync(me.Ctx, ct);
			var r = await Home.SaveAsync(me.Ctx, me.Account, s, input, NowLocal, DateTime.UtcNow, ct);
			// p137: a reading outside the patient's limits tells the care team, and the patient reads «أُبلغ فريقك الطبي»
			if (r.Ok) return base.Json(new { ok = true, id = r.Id, told = r.Notice == null ? null : _t[r.Notice].Value });
			if (r.Error == "not_found") return Json(r);
			// the portal's Json(HospitalResult) carries no field: a refusal names its field here, so it stands under it
			return base.Json(new { ok = false, field = r.Field, error = _t[r.Error!, r.Args ?? Array.Empty<object>()].Value });
		}
	}
}
