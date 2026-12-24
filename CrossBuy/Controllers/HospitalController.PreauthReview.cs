using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL H272at — the review window of one prior-approval request (HospitalPreauthReview). The decision itself
	// still posts to Insurance/Preauth/{id}/Decide, which keeps its own permission and rules.
	public partial class HospitalController
	{
		[HttpGet("Insurance/Preauth/{id:int}")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Preauth, "id")]
		public async Task<IActionResult> PreauthReview(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			var review = await HospitalPreauthReview.BuildAsync(_db, ctx, id, ct);
			if (review == null) return NotFound();
			ViewBag.CanBill = await _access.CanAsync(ctx, HospitalActions.Bill, null, ct);
			ViewBag.Currency = await _facility.CurrencyAsync(ctx, ct);
			return PartialView("_PreauthReview", review);
		}
	}
}
