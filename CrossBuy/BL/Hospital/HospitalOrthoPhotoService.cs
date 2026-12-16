using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// The photos of an orthodontic case are documents of the case: seen by whoever reads the clinical record (clinical-read,
	/// so never the reception desk or the cashier), attached by whoever records a consultation.
	public sealed class HospitalOrthoCaseDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.HospitalOrthoCase;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.Set<HospitalOrthoCase>().AsNoTracking().Where(c => c.ID == entityId && entityId > 0).Select(c => (int?)c.CompanyId).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForEntity(EntityRegistry.HospitalOrthoCase, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.View or DocumentAction.Download => HospitalActions.ClinicalRead,   // the patient's face and teeth: never the desk
			DocumentAction.Upload or DocumentAction.Replace or DocumentAction.Delete => HospitalActions.Consult,
			DocumentAction.Manage => HospitalActions.Manage,
			_ => "hospital-document-unsupported",
		};
	}

	/// An orthodontic case's photos: every photo (voided ones too, for the record), the live ones by session, and the
	/// two sessions compared.
	public sealed record HospitalOrthoPhotoPage(HospitalOrthoCase Case, HospitalPatient Patient, IReadOnlyList<HospitalOrthoPhoto> All,
		IReadOnlyList<HospitalOrthoPhotoSession> Sessions, HospitalOrthoPhotoSession? Before, HospitalOrthoPhotoSession? After);

	/// Dental phase 1 — ortho progress photos (SQL-102). The bytes go to the document platform as a document of the case
	/// (the platform authorises `consult` on this case and keeps them); the row records the view, the stage and the day.
	/// A photo is voided with a reason, never deleted.
	public sealed class HospitalOrthoPhotoService
	{
		public const string Metadata = "{\"hospital\":\"ortho-photo\"}";   // the platform takes a JSON object
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IPlatformDocumentService _docs;

		public HospitalOrthoPhotoService(CrossDbContext db, IHospitalAccessService access, IPlatformDocumentService docs) { _db = db; _access = access; _docs = docs; }

		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalOrthoPhoto> Photos(BusinessContext ctx) => _db.Set<HospitalOrthoPhoto>().Where(x => x.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];

		public async Task<HospitalOrthoPhotoPage?> PageAsync(BusinessContext ctx, int caseId, string? before, string? after, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.ClinicalRead, ct)) return null;   // clinical photos: never the desk
			var c = await _db.Set<HospitalOrthoCase>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == caseId && x.CompanyId == ctx.CompanyId, ct);
			if (c == null) return null;
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == c.PatientId && p.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return null;
			var all = await Photos(ctx).AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.TakenOn).ThenBy(x => x.ID).ToListAsync(ct);
			var sessions = HospitalOrthoPhotoRules.Sessions(all.Where(x => x.VoidedAt == null)
				.Select(x => new HospitalOrthoPhotoRow(x.ID, x.View, x.Stage, x.TakenOn, x.FileName, x.Caption, x.CreatedAt)));
			var pair = HospitalOrthoPhotoRules.Compare(sessions, before, after);
			return new HospitalOrthoPhotoPage(c, patient, all, sessions, pair?.Before, pair?.After);
		}

		public async Task<HospitalResult> UploadAsync(BusinessContext ctx, int caseId, Stream content, long size, string? fileName, string? view, string? stage,
			DateTime? takenOn, string? caption, int? employeeId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var c = await _db.Set<HospitalOrthoCase>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == caseId && x.CompanyId == ctx.CompanyId, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			// read at most one byte past the limit: enough to refuse a larger file without holding it
			var buffer = new MemoryStream();
			if (size > 0 && size <= HospitalOrthoPhotoRules.MaxBytes)
			{
				var chunk = new byte[81920]; int n;
				while ((n = await content.ReadAsync(chunk, ct)) > 0) { buffer.Write(chunk, 0, n); if (buffer.Length > HospitalOrthoPhotoRules.MaxBytes) break; }
			}
			var type = HospitalOrthoPhotoRules.Sniff(buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, 16)));
			var why = HospitalOrthoPhotoRules.UploadRefusal(view, stage, takenOn, today, size <= HospitalOrthoPhotoRules.MaxBytes ? buffer.Length : size, size > HospitalOrthoPhotoRules.MaxBytes ? "big" : type);
			if (why != null) return HospitalResult.Fail(why);
			buffer.Position = 0;
			var name = Path.GetFileName(fileName ?? "");
			if (string.IsNullOrWhiteSpace(name)) name = view + (type == "image/png" ? ".png" : type == "image/webp" ? ".webp" : ".jpg");
			name = name[..Math.Min(200, name.Length)];
			var doc = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalOrthoCase, EntityId = caseId, FileName = name, ContentType = type!, Metadata = Metadata, Reason = "Orthodontic photo",
			}, buffer, ct);   // the platform authorises `consult` on this case and keeps the bytes
			if (!doc.Ok) return HospitalResult.Fail(doc.ReasonCode is "store_failed" ? "The change could not be saved" : "forbidden");
			var row = new HospitalOrthoPhoto
			{
				CompanyId = ctx.CompanyId, CaseId = caseId, DocumentId = doc.DocumentId, View = view!, Stage = stage!, TakenOn = takenOn!.Value.Date,
				FileName = name, ContentType = type!, SizeBytes = (int)buffer.Length, Caption = Clip(caption, 200), CreatedAt = nowUtc, CreatedByEmployeeId = by,
			};
			_db.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
			return HospitalResult.Success(row.ID);
		}

		/// A photo's bytes, through the platform (which authorises the reader on the case).
		public async Task<(Stream Content, string Type)?> OpenAsync(BusinessContext ctx, int photoId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.ClinicalRead, ct)) return null;   // clinical photos: never the desk
			var p = await Photos(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == photoId, ct);
			if (p == null) return null;
			// the document must be this company's and a document of this very case: the row's DocumentId alone is not trusted
			// (the database key on it is single-column until PlatformDocuments carries a (CompanyID, Id) key)
			if (!await _db.Set<PlatformDocument>().AsNoTracking().AnyAsync(d => d.Id == p.DocumentId && d.CompanyID == ctx.CompanyId
					&& d.EntityType == EntityRegistry.HospitalOrthoCase && d.EntityId == p.CaseId, ct)) return null;
			var f = await _docs.OpenCurrentAsync(p.DocumentId, ct);
			return f == null ? null : (f.Content, p.ContentType);
		}

		public async Task<HospitalResult> VoidAsync(BusinessContext ctx, int photoId, string? reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var p = await Photos(ctx).FirstOrDefaultAsync(x => x.ID == photoId, ct);
			if (p == null) return HospitalResult.Fail("not_found");
			if (p.VoidedAt != null) return HospitalResult.Fail("This photo was voided");
			if (Clip(reason, 300) is not string why) return HospitalResult.Fail("Write why the photo is voided");
			p.VoidedAt = nowUtc; p.VoidedByEmployeeId = by; p.VoidReason = why;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
			return HospitalResult.Success(p.ID);
		}
	}
}
