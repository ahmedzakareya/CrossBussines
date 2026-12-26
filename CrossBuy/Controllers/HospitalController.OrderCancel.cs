using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL sg94c — a test or a scan cancelled before work starts: from the lab's and radiology's worklists, from a
	// visit's note, and (H75) from a stay's orders. Each place first asks what the cancel would do (GET: the confirm names
	// the test, the patient and the bill's effect, or the refusal it would meet), then cancels with a reason (POST).
	// `read` at the door: who may cancel is the company's setting, asked by the service (HospitalOrderCancelRules.WhoRefusal).
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalOrderCancelService? _orderCancelSvc;
		private HospitalOrderCancelService OrderCancelSvc => _orderCancelSvc ??= ActivatorUtilities.CreateInstance<HospitalOrderCancelService>(HttpContext.RequestServices);

		public sealed class HospitalOrderCancelInput { public string? Reason { get; set; } }

		private string? CallerIp => HttpContext.Connection.RemoteIpAddress?.ToString();

		/// Whether a worklist shows the cancel button: a doctor or a nurse might be allowed (the setting decides, at the service).
		private async Task<bool> MayCancelOrdersAsync(BusinessContext ctx, CancellationToken ct) =>
			await _access.CanAsync(ctx, HospitalActions.Consult, null, ct) || await _access.CanAsync(ctx, HospitalActions.Admit, null, ct);

		/// The confirm's sentence for a preview, in the reader's language, with the amount in the facility's currency.
		private async Task<IActionResult> CancelAskAsync(BusinessContext ctx, HospitalResult? refused, HospitalOrderCancelPreview? p, CancellationToken ct)
		{
			if (refused != null) return Result(refused);
			var cur = await _facility.CurrencyAsync(ctx, ct);
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			string money = p!.Amount.ToString("N" + (cur?.Decimals ?? 3), inv) + (cur == null ? "" : " " + cur.Code);
			string what = HospitalUi.Name(p.Name, p.NameEn), who = HospitalUi.Name(p.PatientName, p.PatientNameEn);
			string where = _t[p.Department == "lab" ? "the laboratory worklist" : "the radiology worklist"].Value;
			string key = p.Effect switch
			{
				HospitalOrderCancelEffect.Line => "Cancel {0} for {1}? It leaves {2}, and its charge of {3} leaves bill {4}.",
				HospitalOrderCancelEffect.Credit => "Cancel {0} for {1}? It leaves {2}; bill {4} is closed, so a credit note of {3} is issued.",
				_ => "Cancel {0} for {1}? It leaves {2}.",
			};
			return Json(new { ok = true, ask = string.Format(_t[key].Value, what, who, where, money, p.BillNo ?? "") });
		}

		/// The visit line or the stay's order behind a department's row (a row with neither is not found).
		private async Task<IActionResult> CancelBehindAsync(BusinessContext ctx, (int? Visit, int? Stay) behind, string? reason, bool ask, CancellationToken ct)
		{
			if (behind.Visit is int v)
			{
				if (ask) { var (r, p) = await OrderCancelSvc.PreviewAsync(ctx, v, ctx.EmployeeId, DateTime.UtcNow, ct); return await CancelAskAsync(ctx, r, p, ct); }
				return Result(await OrderCancelSvc.CancelAsync(ctx, v, reason, ctx.EmployeeId, CallerIp, DateTime.UtcNow, ct));
			}
			if (behind.Stay is int s)
			{
				if (ask) { var (r, p) = await InpatientOrderSvc.PreviewCancelAsync(ctx, s, ctx.EmployeeId, ct); return await CancelAskAsync(ctx, r, p, ct); }
				return Result(await InpatientOrderSvc.CancelAsync(ctx, s, reason, ctx.EmployeeId, DateTime.UtcNow, ct, CallerIp));
			}
			return NotFound(new { ok = false, code = "not_found" });
		}

		// ---------------- the laboratory's worklist ----------------

		[HttpGet("Lab/{id:int}/Cancel")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.LabOrder, "id")]
		public async Task<IActionResult> LabCancelAsk(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, await OrderCancelSvc.BehindLabAsync(ctx, id, ct), null, true, ct);
		}

		[HttpPost("Lab/{id:int}/Cancel"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.LabOrder, "id")]
		public async Task<IActionResult> LabCancel(int id, [FromBody] HospitalOrderCancelInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, await OrderCancelSvc.BehindLabAsync(ctx, id, ct), input.Reason, false, ct);
		}

		// ---------------- radiology's worklist ----------------

		[HttpGet("Radiology/{id:int}/Cancel")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadCancelAsk(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, await OrderCancelSvc.BehindRadAsync(ctx, id, ct), null, true, ct);
		}

		[HttpPost("Radiology/{id:int}/Cancel"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadCancel(int id, [FromBody] HospitalOrderCancelInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, await OrderCancelSvc.BehindRadAsync(ctx, id, ct), input.Reason, false, ct);
		}

		// ---------------- a visit's note ----------------

		[HttpGet("Consult/{id:int}/Orders/{orderId:int}/Cancel")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultOrderCancelAsk(int id, int orderId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || await OrderCancelSvc.EncounterOfAsync(ctx, orderId, ct) != id) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, (orderId, null), null, true, ct);
		}

		[HttpPost("Consult/{id:int}/Orders/{orderId:int}/Cancel"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultOrderCancel(int id, int orderId, [FromBody] HospitalOrderCancelInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null || await OrderCancelSvc.EncounterOfAsync(ctx, orderId, ct) != id) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, (orderId, null), input.Reason, false, ct);
		}

		// ---------------- a stay's order (H75): the confirm's sentence ----------------

		[HttpGet("Admissions/Diagnostics/{orderId:int}/Cancel")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.InpatientOrder, "orderId")]
		public async Task<IActionResult> CancelDiagnosticAsk(int orderId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return await CancelBehindAsync(ctx, (null, orderId), null, true, ct);
		}
	}
}
