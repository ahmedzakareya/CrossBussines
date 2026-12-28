using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// HOSPITAL H211 — downtime continuity: every ward with the patients in its beds and the active medicines, and its
	// paper summary (Report Studio, Hospital.WardDowntime) to print or save before a planned outage, or each shift.
	public partial class HospitalController
	{
		public sealed record HospitalDowntimeWard(int Id, string Code, string Name, string? NameEn, int Patients, int Medicines, int Isolated);

		[HttpGet("Wards/Downtime")]
		[HospitalPerm(HospitalActions.ClinicalRead)]
		public async Task<IActionResult> Downtime(string? q, int page = 1, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			int c = ctx.CompanyId;
			var wards = await _db.HospitalWards.AsNoTracking().Where(w => w.CompanyId == c && w.IsActive).OrderBy(w => w.Code).Select(w => new { w.ID, w.Code, w.Name, w.NameEn }).ToListAsync(ct);
			if (!string.IsNullOrWhiteSpace(q)) { var s = q.Trim(); wards = wards.Where(w => w.Code.Contains(s, StringComparison.OrdinalIgnoreCase) || w.Name.Contains(s) || (w.NameEn ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)).ToList(); }
			var stays = await (from st in _db.HospitalBedStays.AsNoTracking()
							   join r in _db.HospitalRooms.AsNoTracking() on st.RoomId equals r.ID
							   join a in _db.HospitalAdmissions.AsNoTracking() on st.AdmissionId equals a.ID
							   where st.CompanyId == c && st.EndedAt == null && a.Status == HospitalAdmissionStatus.Active
							   select new { r.WardId, st.AdmissionId, st.PatientId }).ToListAsync(ct);
			var adm = stays.Select(x => x.AdmissionId).ToList();
			var meds = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.AdmissionId != null && adm.Contains(o.AdmissionId.Value) && o.Status == HospitalMedOrderStatus.Active)   // sg93: ward orders only, never a null group
				.GroupBy(o => o.AdmissionId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
			var pats = stays.Select(x => x.PatientId).ToList();
			var iso = (await _db.Set<HospitalIsolation>().AsNoTracking().Where(x => x.CompanyId == c && x.EndedAt == null && pats.Contains(x.PatientId)).Select(x => x.PatientId).ToListAsync(ct)).ToHashSet();
			var rows = wards.Select(w =>
			{
				var here = stays.Where(x => x.WardId == w.ID).ToList();
				return new HospitalDowntimeWard(w.ID, w.Code, w.Name, w.NameEn, here.Count, here.Sum(x => meds.GetValueOrDefault(x.AdmissionId)), here.Count(x => iso.Contains(x.PatientId)));
			}).ToList();
			const int size = 20;
			int pages = Math.Max(1, (rows.Count + size - 1) / size); page = Math.Clamp(page, 1, pages);
			ViewBag.Q = q; ViewBag.Page = page; ViewBag.Pages = pages; ViewBag.Total = rows.Count;
			ViewBag.Patients = rows.Sum(r => r.Patients); ViewBag.Medicines = rows.Sum(r => r.Medicines);
			var shown = rows.Skip((page - 1) * size).Take(size).ToList();
			// H224: each ward's shift copies, and whether the platform's schedule worker sends them by itself
			ViewBag.Schedules = await DowntimeSchedules.StateAsync(c, shown.Select(w => w.Id), ct);
			ViewBag.WorkerOn = HttpContext.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?.GetValue<bool>("Reporting:ScheduleWorker:Enabled") == true;
			ViewBag.CanManage = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			// sg108: the restore-drill log - the last drill against the company's interval, and the latest drills
			ViewBag.DrillState = await RestoreDrills.StateAsync(c, DateTime.UtcNow, ct);
			ViewBag.Drills = (await RestoreDrills.ListAsync(c, 1, 10, ct)).Rows;
			// D1: the company's code-status settings (the managers' card)
			if (ViewBag.CanManage == true) ViewBag.CodePolicy = await new HospitalCodeStatusService(_db).PolicyAsync(c, ct);
			// D2: the latest outages, each with its doses still to enter
			ViewBag.Outages = await Reentry.ListAsync(c, 10, DateTime.UtcNow, ct);
			return View(shown);
		}

		private HospitalRestoreDrillService RestoreDrills => ActivatorUtilities.CreateInstance<HospitalRestoreDrillService>(HttpContext.RequestServices);

		/// sg108: a restore drill with its evidence, written once. The evidence goes to the File Manager on the drill.
		[HttpPost("Wards/Downtime/Drills"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage), RequestSizeLimit(11 * 1024 * 1024)]
		[NotAPatientRecord("a backup restore drill")]
		public async Task<IActionResult> RestoreDrillRecord([FromForm] HospitalRestoreDrillInput input, IFormFile? file, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			await using var content = file?.OpenReadStream();
			return Result(await RestoreDrills.RecordAsync(ctx, input, file?.FileName, file?.ContentType, content, file?.Length ?? 0, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		public sealed class HospitalRestoreDrillIntervalInput { public int? IntervalDays { get; set; } }

		/// sg108: the days allowed between drills (a setting); past them the downtime screen says so in red.
		[HttpPost("Wards/Downtime/Drills/Interval"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("the company's restore-drill interval")]
		public async Task<IActionResult> RestoreDrillInterval([FromBody] HospitalRestoreDrillIntervalInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await RestoreDrills.SaveIntervalAsync(ctx, input.IntervalDays, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// sg108: a drill's evidence, read back through the document platform (its own download authorization).
		[HttpGet("Wards/Downtime/Drills/{id:int}/Evidence"), HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a backup restore drill")]
		public async Task<IActionResult> RestoreDrillEvidence(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || await RestoreDrills.EvidenceAsync(ctx.CompanyId, id, ct) is not { } doc) return NotFound();
			CrossBuy.BL.Platform.UploadTypePolicy.ApplyServingHeaders(Response.Headers, doc.FileName, doc.ContentType);
			Response.Headers["Cache-Control"] = "private, no-store";
			return File(doc.Content, doc.ContentType, CrossBuy.BL.Platform.UploadTypePolicy.ServeInline(doc.FileName, doc.ContentType) ? null : doc.FileName);
		}

		public sealed class HospitalDowntimeSendInput { public string? Emails { get; set; } public List<string>? Times { get; set; } }
		private HospitalDowntimeScheduleService DowntimeSchedules => ActivatorUtilities.CreateInstance<HospitalDowntimeScheduleService>(HttpContext.RequestServices);

		[HttpPost("Wards/Downtime/{id:int}/Schedule"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a ward's downtime schedule")]
		public async Task<IActionResult> DowntimeSchedule(int id, [FromBody] HospitalDowntimeSendInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DowntimeSchedules.SaveAsync(ctx, id, new HospitalDowntimeScheduleInput { Emails = input.Emails, Times = input.Times }, ct));
		}

		[HttpPost("Wards/Downtime/{id:int}/SendNow"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.ClinicalRead)]
		[NotAPatientRecord("a ward's downtime schedule")]
		public async Task<IActionResult> DowntimeSendNow(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, copy) = await DowntimeSchedules.SendNowWithCopyAsync(ctx, id, ct);
			if (r.Ok && copy is > 0)   // H226: no mail transport — hand the archived copy back instead
				return Json(new { ok = true, sent = false, download = Url.Content("~/Hospital/Wards/Downtime/Copy/" + copy.Value),
					note = _t["E-mail is not connected yet, so the copy was not sent. It was saved and is downloading now: print it or keep it on the ward's computer."].Value });
			return Result(r);
		}

		// H226: the archived copy of a ward's downtime summary, read through the archive (which re-checks the report's
		// permission and the company) and only when the entry IS that report — this is not a general archive reader.
		[HttpGet("Wards/Downtime/Copy/{entryId:long}"), HospitalPerm(HospitalActions.ClinicalRead)]
		[NotAPatientRecord("the ward downtime sheet archive: every patient on a ward, for care during an outage")]
		public async Task<IActionResult> DowntimeCopy(long entryId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			bool isDowntime = await _db.ReportArchiveEntries.AsNoTracking()
				.AnyAsync(a => a.Id == entryId && a.CompanyID == ctx.CompanyId && a.ReportCode == CrossBuy.BL.Reporting.HospitalDocumentDatasetCodes.WardDowntime, ct);
			if (!isDowntime) return NotFound();
			var archive = HttpContext.RequestServices.GetRequiredService<CrossBuy.BL.Reporting.IReportArchiveService>();
			var a = await archive.RetrieveAsync(entryId, ctx, ct);
			return a == null ? NotFound() : File(a.Content, a.ContentType, a.FileName);
		}
	}
}
