using System.Text;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.Controllers
{
	// HOSPITAL H199 — the imaging archive (PACS): its viewer address and order address are kept on the exams & rooms
	// screen (`manage`); an imaging order is handed to the archive's worklist as an HL7 ORM^O01 file (`rad`).
	public partial class HospitalController
	{
		public sealed class HospitalPacsInput { public string? ViewerUrl { get; set; } public string? ReceivingApp { get; set; } }

		private HospitalPacsService? _pacsSvc;
		private HospitalPacsService PacsSvc => _pacsSvc ??= ActivatorUtilities.CreateInstance<HospitalPacsService>(HttpContext.RequestServices);

		[HttpPost("RadiologySetup/Pacs"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> RadiologyPacsSave([FromBody] HospitalPacsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PacsSvc.SaveAsync(ctx, input.ViewerUrl, input.ReceivingApp, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpGet("Radiology/{id:int}/Hl7"), HospitalPerm(HospitalActions.Rad)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadOrderHl7(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			var m = await PacsSvc.OrderMessageAsync(ctx, id, DateTime.UtcNow, ct);
			if (m == null) return NotFound();
			return File(new UTF8Encoding(false).GetBytes(m.Value.Message), "application/hl7-v2", "ORM-" + m.Value.Accession + ".hl7");
		}

		/// p102: the patient's earlier studies at the hospital's image archive, asked by record number only; who may
		/// read the order may read them, and opening them is a read of the order's file.
		[HttpGet("Radiology/{id:int}/Priors"), HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadOrderPriors(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var v = await _rad.OrderAsync(ctx, id, ct);
			if (v == null) return NotFound(new { ok = false, code = "not_found" });
			var (o, _) = HospitalDicomQueryRules.Read(HttpContext.RequestServices.GetService<IConfiguration>());
			var answer = o == null ? HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NotConfigured) : await HospitalDicomQueryClient.FindAsync(o, v.Patient.Mrn, ct);
			if (!answer.Ok) return Json(new { ok = false, error = _t[answer.Error!, answer.Args].Value, key = answer.Error });
			var viewer = (await PacsSvc.GetAsync(ctx, ct)).ViewerUrl;
			var shown = HospitalDicomQueryRules.Shown(answer.Studies, v.Order.AccessionNo);
			var day = HospitalNursingService.UtcToWard(v.Order.OrderedAt);
			int days = HospitalDicomRetrieveRules.RepeatDays(await PacsSvc.PriorRepeatDaysAsync(ctx, ct), o!.RepeatDays);   // p103: the hospital's setting first
			return Json(new
			{
				ok = true, days,
				studies = shown.Select(s => new
				{
					date = s.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), modalities = string.Join(", ", s.Modalities),
					description = s.Description, accession = s.Accession, images = s.Images,
					link = s.Accession == null ? null : HospitalPacsRules.ViewerLink(viewer, s.Accession, v.Patient.Mrn),
					repeat = HospitalDicomQueryRules.Repeat(s, v.Order.Modality, day, days),
				}),
			});
		}

		public sealed class HospitalPriorRetrieveInput { public string? StudyUid { get; set; } }

		/// p103: bring one of the earlier studies the archive listed. The server asks the archive again and takes only a
		/// study it holds for this patient's record number; the worker then brings it to the hospital's store port.
		[HttpPost("Radiology/{id:int}/Priors/Retrieve"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Rad)]   // a write and a C-MOVE: guarded at the door (the service asks rad or rad-report again)
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadOrderPriorRetrieve(int id, [FromBody] HospitalPriorRetrieveInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			var config = HttpContext.RequestServices.GetService<IConfiguration>();
			var (archive, _) = HospitalDicomQueryRules.Read(config);
			var store = HospitalDicomStoreRules.Read(config).Ok;
			var svc = ActivatorUtilities.CreateInstance<HospitalRadPriorService>(HttpContext.RequestServices);
			return Result(await svc.RequestAsync(ctx, id, input.StudyUid, archive, store?.AeTitle, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
