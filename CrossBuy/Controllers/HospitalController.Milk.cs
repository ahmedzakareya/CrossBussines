using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// HOSPITAL sg115 — a mother's expressed milk for her baby on the neonatal board: a bag registered, frozen, thawed,
	// discarded or fed at the cot with the baby's band and the bag's label scanned. Every save is the baby's record.
	public partial class HospitalController
	{
		private HospitalMilkService? _milkSvc;
		private HospitalMilkService MilkSvc => _milkSvc ??= ActivatorUtilities.CreateInstance<HospitalMilkService>(HttpContext.RequestServices);

		[HttpPost("Nicu/{admissionId:int}/Milk"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Admission, "admissionId")]
		public async Task<IActionResult> NicuMilkRegister(int admissionId, [FromBody] HospitalMilkBagInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.RegisterAsync(ctx, admissionId, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nicu/Milk/{bagId:int}/Freeze"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MilkBag, "bagId")]
		public async Task<IActionResult> NicuMilkFreeze(int bagId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.FreezeAsync(ctx, bagId, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nicu/Milk/{bagId:int}/Thaw"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MilkBag, "bagId")]
		public async Task<IActionResult> NicuMilkThaw(int bagId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.ThawAsync(ctx, bagId, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nicu/Milk/{bagId:int}/Discard"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MilkBag, "bagId")]
		public async Task<IActionResult> NicuMilkDiscard(int bagId, [FromBody] HospitalMilkDiscardInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.DiscardAsync(ctx, bagId, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Nicu/Milk/{bagId:int}/Feed"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MilkBag, "bagId")]
		public async Task<IActionResult> NicuMilkFeed(int bagId, [FromBody] HospitalMilkFeedInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.FeedAsync(ctx, bagId, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// The company's milk storage hours (a policy, so a setting): the hospital's managers only.
		[HttpPost("Nicu/MilkSettings"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> NicuMilkSettings([FromBody] HospitalMilkSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await MilkSvc.SaveSettingsAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
