using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — dental phase 1d: the root canal record of a tooth, opened from the tooth panel of the dental chart.
	// Every rule is HospitalDentalCasesService's (HospitalRootCanalRules); the screen only reads and posts.
	// ==========================================================================================
	public partial class HospitalController
	{
		public sealed class HospitalRootCanalRemoveInput { public string? Canal { get; set; } }

		[HttpGet("Dental/RootCanal")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Patient, "patientId")]
		public async Task<IActionResult> DentalRootCanal(int patientId, int tooth, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || !HospitalDentalRules.IsTooth(tooth)) return NotFound(new { ok = false, code = "not_found" });
			var rows = await CasesSvc.RootCanalsOfToothAsync(ctx, patientId, tooth, ct);
			return Json(new
			{
				ok = true,
				usual = HospitalRootCanalRules.UsualCanals(tooth),
				records = rows.Select(v => new
				{
					id = v.Record.ID, status = v.Record.Status, pulp = v.Record.PulpDiagnosis, peri = v.Record.PeriapicalDiagnosis,
					method = v.Record.ObturationMethod, sealer = v.Record.Sealer, reason = v.Record.ClosedReason, note = v.Record.Note,
					opened = v.Record.OpenedAt.ToLocalTime().ToString("yyyy-MM-dd"), filled = v.Record.ObturatedAt?.ToLocalTime().ToString("yyyy-MM-dd"),
					by = v.By == null ? null : DisplayName.Of(v.By.Name, v.By.NameEn),
					canals = v.Canals.Select(c => new { canal = c.Canal, wl = c.WorkingLength, refPoint = c.ReferencePoint, lengthBy = c.LengthBy, file = c.FileSize, taper = c.Taper,
						master = HospitalRootCanalRules.File(c.FileSize, c.Taper), filled = c.Obturated }),
				}),
			});
		}

		[HttpPost("Dental/RootCanal"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Patient, "input.PatientId", Also = new[] { HospitalRecordKind.DentalLine + ":input.PlanLineId" })]
		public async Task<IActionResult> DentalRootCanalOpen([FromBody] HospitalRootCanalOpenInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.OpenRootCanalAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/RootCanal/{id:int}/Canal"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.RootCanal, "id")]
		public async Task<IActionResult> DentalRootCanalLine(int id, [FromBody] HospitalRootCanalLineInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.SaveRootCanalLineAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/RootCanal/{id:int}/Canal/Remove"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.RootCanal, "id")]
		public async Task<IActionResult> DentalRootCanalLineRemove(int id, [FromBody] HospitalRootCanalRemoveInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input?.Canal == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.RemoveRootCanalLineAsync(ctx, id, input.Canal, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/RootCanal/{id:int}/Fill"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.RootCanal, "id")]
		public async Task<IActionResult> DentalRootCanalFill(int id, [FromBody] HospitalRootCanalCloseInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.FillRootCanalAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("Dental/RootCanal/{id:int}/Stop"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.RootCanal, "id")]
		public async Task<IActionResult> DentalRootCanalStop(int id, [FromBody] HospitalRootCanalCloseInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await CasesSvc.StopRootCanalAsync(ctx, id, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
