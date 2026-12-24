using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// SQL-137 — infusion pumps and ventilators: every reading they sent, placed on the patient its bed and file number
	// name, never charted. SQL-141 — the pump link both ways (IHE PIV): a medication order's infusion sent to the pump at
	// the bed, what the pump answered, and whether its next reading matches. Never a start or a stop. `admit` (the
	// ward's nursing work); the gateway of a real pump interface is `manage`.
	public partial class HospitalController
	{
		private HospitalPumpProgramService PumpSvc => ActivatorUtilities.CreateInstance<HospitalPumpProgramService>(HttpContext.RequestServices);

		[HttpGet("Wards/Pumps")]
		[HospitalPerm(HospitalActions.Admit)]
		public async Task<IActionResult> TherapyDevices(string? q, string? kind, string? status, int page = 1, string? pq = null, string? ps = null, int pp = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			const int size = 20, psize = 10;
			if (!string.IsNullOrEmpty(kind) && !HospitalTherapyDeviceKind.All.Contains(kind)) kind = null;
			if (!string.IsNullOrEmpty(status) && !HospitalTherapyReadingStatus.All.Contains(status)) status = null;
			if (!string.IsNullOrEmpty(ps) && !HospitalPumpProgramStatus.All.Contains(ps)) ps = null;
			var svc = ActivatorUtilities.CreateInstance<HospitalTherapyDeviceService>(HttpContext.RequestServices, DevVitalSvc);
			var (rows, total, ready) = await svc.ListAsync(ctx, q, kind, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Kind = kind; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.Pages = Math.Max(1, (total + size - 1) / size);
			ViewBag.Total = total; ViewBag.Ready = ready;
			var programs = await PumpSvc.ListAsync(ctx, pq, ps, pp, psize, ct);   // SQL-141
			ViewBag.Programs = programs; ViewBag.PQ = pq; ViewBag.PS = ps; ViewBag.PP = Math.Max(1, pp); ViewBag.PPages = Math.Max(1, (programs.Total + psize - 1) / psize);
			ViewBag.Pumps = ready && programs.Ready ? await PumpSvc.PumpsAsync(ctx, DateTime.UtcNow, ct) : Array.Empty<HospitalPumpChoice>();
			return View(rows);
		}

		// SQL-141: the admission's active intravenous orders, for the programme window
		[HttpGet("Wards/Pumps/Orders")]
		[HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.Admission, "admission")]
		public async Task<IActionResult> PumpOrders(int admission, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var list = await PumpSvc.OrdersAsync(ctx, admission, ct);
			var en = await HospitalDrugNames.EnglishByOrderAsync(_db, ctx.CompanyId, new[] { admission }, ct);
			return Json(new { ok = true, orders = list.Select(o => new { o.Id, Drug = HospitalDrugNames.Show(o.Drug, o.Id, en), o.Dose, o.RateMlH, why = o.Why == null ? null : _t[o.Why].Value, fromText = o.FromText, vtbi = o.VtbiMl, doseRate = o.DoseRate }) });   // SQL-148
		}

		[HttpPost("Wards/Pumps/Program"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]
		[HospitalRecord(HospitalRecordKind.MedOrder, "input.OrderId")]
		public async Task<IActionResult> PumpProgram([FromBody] HospitalPumpProgramInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var r = await PumpSvc.SendAsync(ctx, input ?? new(), ctx.EmployeeId, DateTime.UtcNow, ct);
			// the pump's own reason is shown in the reader's language when it is one we know (the simulated pump's)
			if (!r.Ok && r.Args is { Length: > 0 }) r = r with { Args = r.Args.Select(a => a is string s ? (object)_t[s].Value : a).ToArray() };
			return Result(r);
		}

		[HttpPost("Interfaces/{id:int}/PumpGateway"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a device interface")]
		public async Task<IActionResult> InterfacePumpGateway(int id, [FromBody] HospitalPumpGatewayInput? input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PumpSvc.SaveGatewayAsync(ctx, id, input?.Gateway, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}

	public sealed class HospitalPumpGatewayInput { public string? Gateway { get; set; } }
}
