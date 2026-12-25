using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed class HospitalCephInput
	{
		public int RadImageId { get; set; }
		public string Stage { get; set; } = HospitalCephStage.Initial;
		public DateTime? TakenOn { get; set; }
		public string? Note { get; set; }
	}

	/// A picture of the patient a tracing can be drawn on: a still image (not a DICOM file) attached to an imaging order.
	public sealed record HospitalCephPicture(int Id, string AccessionNo, string OrderName, string OrderNameEn, string FileName, string? Caption, DateTime UploadedAt);

	/// One tracing with what it says.
	public sealed record HospitalCephView(HospitalOrthoCeph Ceph, HospitalCephAnalysis Analysis, HospitalCephPicture? Picture);

	/// An orthodontic case's tracings, the pictures a new one can be drawn on, and the first tracing against the latest.
	public sealed record HospitalCephPage(HospitalOrthoCase Case, HospitalPatient Patient, IReadOnlyList<HospitalCephView> Tracings,
		IReadOnlyList<HospitalCephPicture> Pictures, HospitalCephView? Baseline, HospitalCephView? Latest);

	/// Dental phase 1 — ortho ceph (SQL-101). A tracing is drawn on a still picture of the case's own patient; its
	/// landmarks are saved as placed; the angles are HospitalCephRules' and are computed on every read. A tracing is voided
	/// with a reason, never deleted; a voided one is no longer edited and leaves the comparison.
	public sealed partial class HospitalDentalCasesService
	{
		public const string CephPictureOnly = "Choose a picture of this patient's X-rays (a JPEG or PNG, not a DICOM file)";

		private IQueryable<HospitalOrthoCeph> Cephs(BusinessContext ctx) => _db.Set<HospitalOrthoCeph>().Where(x => x.CompanyId == ctx.CompanyId);

		/// The still pictures attached to the patient's imaging orders, the latest first.
		private async Task<List<HospitalCephPicture>> CephPicturesAsync(BusinessContext ctx, int patientId, CancellationToken ct) =>
			await (from i in _db.Set<HospitalRadImage>().AsNoTracking()
				   join o in _db.Set<HospitalRadOrder>().AsNoTracking() on i.RadOrderId equals o.ID
				   where i.CompanyId == ctx.CompanyId && o.CompanyId == ctx.CompanyId && o.PatientId == patientId && i.PriorStudyId == null
						 && (i.ContentType == "image/jpeg" || i.ContentType == "image/png")
				   orderby i.UploadedAt descending, i.ID descending
				   select new HospitalCephPicture(i.ID, o.AccessionNo, o.Name, o.NameEn == "" ? o.Name : o.NameEn, i.FileName, i.Caption, i.UploadedAt)).ToListAsync(ct);

		public async Task<HospitalCephPage?> CephPageAsync(BusinessContext ctx, int caseId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.ClinicalRead, ct)) return null;   // an X-ray and its angles are clinical: never the desk
			var c = await Cases(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == caseId, ct);
			if (c == null) return null;
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == c.PatientId && p.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return null;
			var pictures = await CephPicturesAsync(ctx, c.PatientId, ct);
			var rows = await Cephs(ctx).AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.TakenOn).ThenBy(x => x.ID).ToListAsync(ct);
			var byId = pictures.ToDictionary(p => p.Id);
			var views = rows.Select(r => new HospitalCephView(r, HospitalCephRules.Analyse(HospitalCephRules.Read(r.Points) ?? new()),
				byId.TryGetValue(r.RadImageId, out var p) ? p : null)).ToList();
			var live = views.Where(v => v.Ceph.VoidedAt == null).ToList();
			// the comparison: the first live tracing against the last, when there are two
			return new HospitalCephPage(c, patient, views, pictures, live.Count >= 2 ? live[0] : null, live.Count >= 2 ? live[^1] : null);
		}

		public async Task<HospitalResult> AddCephAsync(BusinessContext ctx, int caseId, HospitalCephInput input, int? employeeId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var c = await Cases(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == caseId, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			if (!HospitalCephStage.All.Contains(input.Stage)) return HospitalResult.Fail("Choose the stage of the case");
			if (input.TakenOn is not DateTime on) return HospitalResult.Fail("Enter the day the X-ray was taken");
			if (on.Date > today) return HospitalResult.Fail("The X-ray cannot be taken in the future");
			if (!(await CephPicturesAsync(ctx, c.PatientId, ct)).Any(p => p.Id == input.RadImageId)) return HospitalResult.Fail(CephPictureOnly);
			var row = new HospitalOrthoCeph
			{
				CompanyId = ctx.CompanyId, CaseId = caseId, RadImageId = input.RadImageId, Stage = input.Stage, TakenOn = on.Date, Points = "{}",
				Note = Clip(input.Note, 500), CreatedAt = nowUtc, CreatedByEmployeeId = by,
			};
			_db.Add(row);
			var r = await SaveAsync(ct);
			return r.Ok ? HospitalResult.Success(row.ID) : r;
		}

		/// The landmarks as placed (the whole set each time: a landmark left out is taken off).
		public async Task<HospitalResult> SaveCephPointsAsync(BusinessContext ctx, int id, string? points, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var row = await Cephs(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (row == null) return HospitalResult.Fail("not_found");
			if (row.VoidedAt != null) return HospitalResult.Fail("This tracing was voided");
			var p = HospitalCephRules.Read(points);
			if (p == null) return HospitalResult.Fail("The landmarks could not be read: place them again");
			row.Points = HospitalCephRules.Write(p); row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = by;
			var r = await SaveAsync(ct);
			return r.Ok ? HospitalResult.Success(row.ID) : r;
		}

		public async Task<HospitalResult> VoidCephAsync(BusinessContext ctx, int id, string? reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var row = await Cephs(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (row == null) return HospitalResult.Fail("not_found");
			if (row.VoidedAt != null) return HospitalResult.Fail("This tracing was voided");
			if (Clip(reason, 300) is not string why) return HospitalResult.Fail("Write why the tracing is voided");
			row.VoidedAt = nowUtc; row.VoidedByEmployeeId = by; row.VoidReason = why;
			var r = await SaveAsync(ct);
			return r.Ok ? HospitalResult.Success(row.ID) : r;
		}
	}
}
