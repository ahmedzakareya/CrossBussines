using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	public partial class HospitalController
	{
		// DENTAL PHASE 2b — the tooth panel's images: every imaging order of the patient tagged with the tooth, with its files
		// (pictures and DICOM), as the built-in viewer (GAP-1) reads them. On a past day (asOf) only what was ordered by then.
		[HttpGet("Dental/Chart/{patientId:int}/Tooth/{tooth:int}/Images")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		[HospitalRecord(HospitalRecordKind.Patient, "patientId")]
		public async Task<IActionResult> DentalToothImages(int patientId, int tooth, DateTime? asOf, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false });
			DateTime? asOfUtc = asOf is DateTime d && d.Date < HospitalNursingService.UtcToWard(DateTime.UtcNow).Date ? HospitalNursingService.WardToUtc(d.Date.AddDays(1)).AddTicks(-1) : null;
			var svc = ActivatorUtilities.CreateInstance<HospitalDentalToothImagesService>(HttpContext.RequestServices, RadImageSvc);
			var rows = await svc.ForToothAsync(ctx, patientId, tooth, asOfUtc, ct);
			if (rows == null) return StatusCode(403, new { ok = false });
			var kinds = await HospitalDentalImageKind.OfOrdersAsync(_db, ctx.CompanyId, rows.Select(r => r.Id).ToList(), ct);   // dental phase 2a
			return Json(new
			{
				ok = true,
				orders = rows.Select(o => new
				{
					id = o.Id, accession = o.AccessionNo, name = DisplayName.Of(o.Name, o.NameEn), modality = o.Modality, kind = kinds.GetValueOrDefault(o.Id), status = o.Status,
					day = o.At.ToLocalTime().ToString("yyyy-MM-dd"), link = Url.Action("RadOrder", new { id = o.Id }),
					groups = HospitalRadImageRules.Groups(o.Files).Select(g => new
					{
						key = o.Id + ":" + g.Key, title = g.Title, modality = g.Modality, isDicom = g.IsDicom, isStl = g.IsStl, mid = g.Middle.Id,
						items = g.Files.Select(f => new { id = f.Id, url = Url.Action("RadImage", new { id = f.Id }), name = f.Caption ?? f.FileName, type = f.ContentType, isDicom = f.IsDicom })
					})
				})
			});
		}
	}
}
