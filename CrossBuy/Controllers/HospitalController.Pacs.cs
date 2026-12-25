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
		public sealed class HospitalPacsInput
		{
			public string? ViewerUrl { get; set; } public string? ReceivingApp { get; set; } public string? PriorRepeatDays { get; set; }
			public bool? MppsStartsScan { get; set; } public bool? MppsDiscontinuedReturns { get; set; }   // p114 B2
			public string? DoseAlertMsv { get; set; } public string? DoseWindowDays { get; set; }   // p117 B2
			public bool? WorklistSendsPregnancy { get; set; }   // p120 B2
			public bool? WorklistSendsSafety { get; set; } public string? WorklistVitalsDays { get; set; }   // p121 B2
		}

		private HospitalPacsService? _pacsSvc;
		private HospitalPacsService PacsSvc => _pacsSvc ??= ActivatorUtilities.CreateInstance<HospitalPacsService>(HttpContext.RequestServices);

		[HttpPost("RadiologySetup/Pacs"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> RadiologyPacsSave([FromBody] HospitalPacsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await PacsSvc.SaveAsync(ctx, input.ViewerUrl, input.ReceivingApp, ctx.EmployeeId, DateTime.UtcNow, ct, input.PriorRepeatDays, input.MppsStartsScan, input.MppsDiscontinuedReturns, input.DoseAlertMsv, input.DoseWindowDays, input.WorklistSendsPregnancy,
				input.WorklistSendsSafety, input.WorklistVitalsDays));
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
			// p108: the record number leaves the system for the archive: a line in the patient's access log first
			if (o != null) await HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, ctx.EmployeeId, CrossBuy.Models.Context.Hospital.HospitalAccessArea.Pacs, v.Patient.ID, DateTime.UtcNow, ct);
			var answer = o == null ? HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NotConfigured) : await HospitalDicomQueryClient.FindAsync(o, v.Patient.Mrn, ct);
			if (!answer.Ok) return Json(new { ok = false, error = _t[answer.Error!, answer.Args].Value, key = answer.Error });
			var viewer = (await PacsSvc.GetAsync(ctx, ct)).ViewerUrl;
			var shown = HospitalDicomQueryRules.Shown(answer.Studies, v.Order.AccessionNo);
			// p103 B2: what has been brought already, and whether this reader may bring one (the POST's own guard)
			var brought = (await PriorSvc.OfPatientAsync(ctx, v.Patient.ID, ct)).ToDictionary(b => b.Study.StudyUid);
			bool canBring = v.Order.Status != CrossBuy.Models.Context.Hospital.HospitalRadStatus.Signed && await _access.CanAsync(ctx, HospitalActions.Rad, null, ct)
				&& HospitalDicomStoreRules.Read(HttpContext.RequestServices.GetService<IConfiguration>()).Ok != null;
			var day = HospitalNursingService.UtcToWard(v.Order.OrderedAt);
			int days = HospitalDicomRetrieveRules.RepeatDays(await PacsSvc.PriorRepeatDaysAsync(ctx, ct), o!.RepeatDays);   // p103: the hospital's setting first
			return Json(new
			{
				ok = true, days, canBring,
				studies = shown.Select(s => new
				{
					date = s.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), modalities = string.Join(", ", s.Modalities),
					description = s.Description, accession = s.Accession, images = s.Images,
					link = s.Accession == null ? null : HospitalPacsRules.ViewerLink(viewer, s.Accession, v.Patient.Mrn),
					repeat = HospitalDicomQueryRules.Repeat(s, v.Order.Modality, day, days),
					uid = s.StudyUid, brought = brought.TryGetValue(s.StudyUid, out var b) ? Brought(b) : null,
				}),
			});
		}

		private HospitalRadPriorService? _priorSvc;
		private HospitalRadPriorService PriorSvc => _priorSvc ??= ActivatorUtilities.CreateInstance<HospitalRadPriorService>(HttpContext.RequestServices);

		/// A brought study for the card: its state, its reason in the reader's language, its pictures for the viewer.
		private object Brought(HospitalBroughtStudy b)
		{
			var config = HttpContext.RequestServices.GetService<IConfiguration>();
			int minutes = HospitalDicomRetrieveRules.Minutes(config?.GetValue<int?>(HospitalDicomQueryRules.Section + ":RetrieveMinutes"));
			var s = b.Study;
			// p109: a try waiting: when (ward time), which try, of how many
			string? retry = s.Status == CrossBuy.Models.Context.Hospital.HospitalRadPriorStatus.Requested && s.NextTryAt is DateTime at
				? _t[HospitalDicomRetrieveRules.Retrying, "\u2066" + HospitalNursingService.UtcToWard(at).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "\u2069",   // LRI…PDI: the time never flips in Arabic
					s.Attempts + 1, HospitalDicomRetrieveRules.RetrySchedule(config?[HospitalDicomRetrieveRules.RetryKey]).Count + 1].Value
				: null;
			return new
			{
				id = s.ID, uid = s.StudyUid, status = s.Status, received = s.Received, expected = s.Expected, failed = s.FailedCount,
				error = s.Error == null ? null : _t[s.Error, minutes].Value, retry,
				// p111: when the next try is due (epoch ms, UTC), so the card keeps watching past it
				retryAtMs = s.Status == CrossBuy.Models.Context.Hospital.HospitalRadPriorStatus.Requested && s.NextTryAt is DateTime due
					? new DateTimeOffset(DateTime.SpecifyKind(due, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : (long?)null,
				pictures = b.Pictures.Select(p => new { id = p.Id, url = Url.Action("RadImage", new { id = p.Id }), name = p.FileName, type = p.ContentType, isDicom = p.ContentType == HospitalRadImageRules.Dicom }),
			};
		}

		/// p103 B2: the brought studies' state, read while one is on its way (no question to the archive).
		[HttpGet("Radiology/{id:int}/Priors/Brought"), HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadOrderPriorsBrought(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var v = await _rad.OrderAsync(ctx, id, ct);
			if (v == null) return NotFound(new { ok = false, code = "not_found" });
			return Json(new { ok = true, items = (await PriorSvc.OfPatientAsync(ctx, v.Patient.ID, ct)).Select(Brought) });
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
			return Result(await PriorSvc.RequestAsync(ctx, id, input.StudyUid, archive, store?.AeTitle, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// p115 B3: send again an answer the machine never received (it was not reachable). The address is the configured
		/// one only; who pressed it goes into the machine's interface message log.
		[HttpPost("Radiology/{id:int}/Commit/{rq:int}/Resend"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Rad)]
		[HospitalRecord(HospitalRecordKind.RadOrder, "id")]
		public async Task<IActionResult> RadOrderCommitResend(int id, int rq, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var store = HospitalDicomStoreRules.Read(HttpContext.RequestServices.GetService<IConfiguration>()).Ok;
			return Result(await ActivatorUtilities.CreateInstance<HospitalRadCommitService>(HttpContext.RequestServices).ResendAsync(ctx, id, rq, store, ctx.EmployeeId, DateTime.UtcNow, ct));
		}
	}
}
