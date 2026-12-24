using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// 10a: the chart summary — one page of the file, read from the record as it stands. It is the file, so it opens
	// behind the file's own gate: the clinical read, the restricted-file check with its break-glass (H64), and the open is
	// recorded as an open of the file. The printed paper is the Report Studio document Hospital.ChartSummary, built by
	// the same HospitalChartSummaryService.
	public partial class HospitalController
	{
		[HttpGet("Patient/{id:int}/Summary")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.Patient, "id", Inline = true)]
		public async Task<IActionResult> ChartSummary(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			var (fileAccess, _) = await RestrictedSvc.AccessAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct);
			if (!HospitalFileAccess.Allows(fileAccess))
			{
				var gated = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct);
				if (gated == null) return NotFound();
				Chrome();
				return View("BreakGlassGate", gated);
			}
			var opened = await _patients.OpenAsync(ctx, id, ctx.EmployeeId, ct);   // records the open, as the file does
			if (opened == null) return NotFound();
			var summary = await new HospitalChartSummaryService(_db).BuildAsync(ctx, id, DateTime.UtcNow, ct);
			if (summary == null) return NotFound();
			Chrome();
			return View(summary);
		}
	}
}
