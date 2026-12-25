using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H31 — an imaging order's pictures. The decisions are HospitalRadImageRules' (no database).
	// H35: each picture is a DOCUMENT on the HospitalRadOrder record of the central document platform (owner ruling:
	// every image goes to the unified attachments); HospitalRadImages is the order's list of them (caption, who, the
	// signed lock). A picture attached before H35 is read from its old key until MoveLegacyAsync moves it. Staff read with `read`; the radiographer (`rad`) or the radiologist
	// (`rad-report`) attaches and removes, until the report is signed. A patient reads only the pictures of their own
	// (or their family's) orders that the doctor released to the portal.
	// ==========================================================================================

	public sealed record HospitalRadImageRow(int Id, int RadOrderId, string FileName, string? Caption, DateTime UploadedAt, string ContentType = "image/jpeg",
		string? SeriesUid = null, string? Series = null, string? Modality = null, int? Instance = null)
	{
		/// GAP-1: a DICOM file is read by the built-in viewer, never by an <img>.
		public bool IsDicom => ContentType == HospitalRadImageRules.Dicom;
		/// Dental P2c: an intraoral surface scan (STL) is read by the built-in 3D viewer, never by an <img>.
		public bool IsStl => ContentType == HospitalRadImageRules.Stl;
	}

	/// GAP-1b: what the order shows as one tile - a DICOM series (all its files, in their order), or one picture.
	public sealed record HospitalRadImageGroup(string Key, string Title, string? Modality, IReadOnlyList<HospitalRadImageRow> Files)
	{
		public HospitalRadImageRow First => Files[0];
		/// The file whose picture stands for the series: the middle one, as a radiologist would pick.
		public HospitalRadImageRow Middle => Files[Files.Count / 2];
		public bool IsDicom => First.IsDicom;
		public bool IsStl => First.IsStl;
	}

	/// GAP-1b: the header facts a DICOM file is filed by. Frames > 1 is a multi-frame file (a cine, a tomosynthesis).
	public sealed record HospitalDicomHeader(string? SeriesUid, string? Series, string? Modality, int? Instance, int Frames, string? SopInstanceUid = null, string? SopClassUid = null);

	public static class HospitalRadImageRules
	{
		public const int MaxBytes = 15 * 1024 * 1024;
		/// GAP-1: a DICOM file (one image, or a multi-frame study) is larger than a picture: up to 60 MB.
		public const int DicomMaxBytes = 60 * 1024 * 1024;
		public const string Dicom = "application/dicom";
		/// Dental P2c: an intraoral surface scan (D0801-D0804), as every intraoral scanner exports it; up to 60 MB.
		public const string Stl = "model/stl";
		/// SQL-146: a picture (its SOP Instance UID) already filed on another order of the company is not filed again.
		public const string FiledElsewhere = "This picture is already filed on another imaging order";
		public const int StlMaxBytes = 60 * 1024 * 1024;
		public static readonly IReadOnlyList<string> Types = new[] { "image/jpeg", "image/png", "image/webp", Dicom, Stl };

		/// Dental P2c: an STL file has no magic number, so the WHOLE file is read: binary STL is an 80-byte header, a
		/// triangle count, then exactly 50 bytes a triangle (its length proves it); ASCII STL opens with "solid", carries
		/// "facet" and "vertex" lines, and closes with "endsolid". Anything else is not a scan, whatever its name says.
		public static string? SniffStl(ReadOnlySpan<byte> all)
		{
			if (all.Length >= 84)
			{
				long n = BitConverter.ToUInt32(all.Slice(80, 4));
				if (n > 0 && all.Length == 84 + 50 * n) return Stl;
			}
			int i = 0;
			while (i < all.Length && all[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
			if (all.Length - i < 5 || !all.Slice(i, 5).SequenceEqual("solid"u8)) return null;
			var head = all.Slice(i, Math.Min(4096, all.Length - i));
			foreach (var b in head) if (b is < 9 or > 126 || b is > 13 and < 32) return null;   // ASCII text only
			if (head.IndexOf("facet"u8) < 0 || head.IndexOf("vertex"u8) < 0) return null;
			var tail = all.Slice(Math.Max(0, all.Length - 1024));
			return tail.IndexOf("endsolid"u8) >= 0 ? Stl : null;
		}

		/// The type the bytes really are (their signature), or null — never the browser's word for it.
		public static string? Sniff(ReadOnlySpan<byte> head)
		{
			if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return "image/jpeg";
			if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47 && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A) return "image/png";
			if (head.Length >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P') return "image/webp";
			// GAP-1: a DICOM Part 10 file - a 128-byte preamble, then "DICM"
			if (head.Length >= 132 && head[128] == 'D' && head[129] == 'I' && head[130] == 'C' && head[131] == 'M') return Dicom;
			return null;
		}

		/// Why this picture cannot be attached, or null: an order still open (a signed report's pictures are its
		/// record), a real image, at most 15 MB.
		public static string? UploadRefusal(string orderStatus, long size, string? sniffed)
		{
			if (orderStatus == HospitalRadStatus.Signed) return "A signed report's images are locked";
			if (sniffed == null) return "Only JPEG, PNG, WebP, DICOM or STL files are attached";
			if (sniffed == Stl) return size <= 0 || size > StlMaxBytes ? "An STL scan is up to 60 MB" : null;
			if (sniffed == Dicom ? size <= 0 || size > DicomMaxBytes : size <= 0 || size > MaxBytes)
				return sniffed == Dicom ? "A DICOM file is up to 60 MB" : "An image is up to 15 MB";
			return null;
		}

		public static string? RemoveRefusal(string orderStatus) => orderStatus == HospitalRadStatus.Signed ? "A signed report's images are locked" : null;

		/// GAP-1b: the header of a DICOM Part 10 file (read through fo-dicom, the pixels skipped), or null when it
		/// is not one. A field longer than its column is cut, never refused: the series is still the series.
		/// p115 (SQL-166): lowercase hex SHA-256, the form HospitalRadImages.Sha256 keeps (its check allows only that).
		public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

		public static HospitalDicomHeader? ReadHeader(Stream content)
		{
			try
			{
				var f = FellowOakDicom.DicomFile.Open(content, FellowOakDicom.FileReadOption.SkipLargeTags);
				var ds = f.Dataset;
				if (!ds.Contains(FellowOakDicom.DicomTag.SOPClassUID)) return null;   // every real DICOM object names its class; a mark with nothing after it is not one
				static string? Cut(string? v, int n) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(n, v.Trim().Length)];
				return new HospitalDicomHeader(
					Cut(ds.GetSingleValueOrDefault<string?>(FellowOakDicom.DicomTag.SeriesInstanceUID, null), 64),
					Cut(ds.GetSingleValueOrDefault<string?>(FellowOakDicom.DicomTag.SeriesDescription, null), 120),
					Cut(ds.GetSingleValueOrDefault<string?>(FellowOakDicom.DicomTag.Modality, null), 16),
					ds.TryGetSingleValue<int>(FellowOakDicom.DicomTag.InstanceNumber, out var n) ? n : null,
					ds.TryGetSingleValue<int>(FellowOakDicom.DicomTag.NumberOfFrames, out var fr) && fr > 0 ? fr : 1,
					Cut(ds.GetSingleValueOrDefault<string?>(FellowOakDicom.DicomTag.SOPInstanceUID, null), 64),
					Cut(ds.GetSingleValueOrDefault<string?>(FellowOakDicom.DicomTag.SOPClassUID, null), 64));   // p115: a machine's Storage Commitment names the class too
			}
			catch (Exception) { return null; }   // fo-dicom throws its own types for a broken file; every one means "not a DICOM image"
		}

		/// GAP-1b: the order's tiles - the DICOM files of one series together, in their place (instance number, then
		/// the order they were attached); a picture, or a DICOM file with no series, alone. Tiles keep the order in
		/// which their first file was attached.
		public static IReadOnlyList<HospitalRadImageGroup> Groups(IReadOnlyList<HospitalRadImageRow> rows)
			=> rows.GroupBy(r => r.IsDicom && r.SeriesUid != null ? "s:" + r.SeriesUid : "f:" + r.Id)
				.Select(g =>
				{
					var files = g.OrderBy(r => r.Instance ?? int.MaxValue).ThenBy(r => r.Id).ToList();
					var first = files[0];
					return new HospitalRadImageGroup(g.Key, first.Series ?? first.Caption ?? first.FileName, first.Modality, files);
				})
				.OrderBy(g => g.Files.Min(f => f.Id)).ToList();
	}

	/// H35: who may do what to an imaging order's documents — read to view, `rad` (which every radiologist also
	/// holds) to attach; the signed-report lock is the hospital service's, checked before the platform is asked.
	public sealed class HospitalRadOrderDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.HospitalRadOrder;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.HospitalRadOrders.AsNoTracking().Where(o => o.ID == entityId && entityId > 0).Select(o => (int?)o.CompanyId).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForEntity(EntityRegistry.HospitalRadOrder, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.View or DocumentAction.Download => HospitalActions.Read,
			DocumentAction.Upload or DocumentAction.Replace or DocumentAction.Delete => HospitalActions.Rad,
			DocumentAction.Manage => HospitalActions.Manage,
			_ => "hospital-document-unsupported",
		};
	}

	public sealed class HospitalRadImageService
	{
		public const string Metadata = "{\"hospital\":\"rad-image\"}";   // the platform takes a JSON object
		public const string NoTables = "The imaging pictures table is not created yet (hospital_h31_rad_images.sql)";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IDocumentStorage _storage;
		private readonly IPlatformDocumentService _docs;

		public HospitalRadImageService(CrossDbContext db, IHospitalAccessService access, IDocumentStorage storage, IPlatformDocumentService docs)
		{ _db = db; _access = access; _storage = storage; _docs = docs; }

		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalRadImage> Images(BusinessContext ctx) => _db.Set<HospitalRadImage>().Where(i => i.CompanyId == ctx.CompanyId);
		/// p103: the order's own pictures - an earlier study brought from the archive (PriorStudyId) is never one of them.
		private IQueryable<HospitalRadImage> OwnImages(BusinessContext ctx) => Images(ctx).Where(i => i.PriorStudyId == null);

		/// The pictures of these orders, in the order they were attached. Empty when the table is not there yet.
		public async Task<Dictionary<int, IReadOnlyList<HospitalRadImageRow>>> OfOrdersAsync(BusinessContext ctx, IReadOnlyCollection<int> orderIds, CancellationToken ct = default)
		{
			if (orderIds.Count == 0) return new();
			try
			{
				List<HospitalRadImageRow> rows;
				try
				{
					rows = await OwnImages(ctx).AsNoTracking().Where(i => orderIds.Contains(i.RadOrderId)).OrderBy(i => i.ID)
						.Select(i => new HospitalRadImageRow(i.ID, i.RadOrderId, i.FileName, i.Caption, i.UploadedAt, i.ContentType, i.DicomSeriesUid, i.DicomSeries, i.DicomModality, i.DicomInstance)).ToListAsync(ct);
				}
				catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207)
				{
					// GAP-1b's columns are not there yet: every file is its own tile, as before (p103's column, newer still,
					// is not there either - so no picture of an earlier study can be)
					rows = await Images(ctx).AsNoTracking().Where(i => orderIds.Contains(i.RadOrderId)).OrderBy(i => i.ID)
						.Select(i => new HospitalRadImageRow(i.ID, i.RadOrderId, i.FileName, i.Caption, i.UploadedAt, i.ContentType, null, null, null, null)).ToListAsync(ct);
				}
				return rows.GroupBy(i => i.RadOrderId).ToDictionary(g => g.Key, g => (IReadOnlyList<HospitalRadImageRow>)g.ToList());
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return new(); }
		}

		public async Task<HospitalResult> UploadAsync(BusinessContext ctx, int orderId, Stream content, long size, string? fileName, string? caption, int? employeeId, DateTime nowUtc, CancellationToken ct = default, int? priorStudyId = null)
		{
			if (!await Can(ctx, HospitalActions.Rad, ct) && !await Can(ctx, HospitalActions.RadReport, ct)) return HospitalResult.Fail("forbidden");
			var status = await _db.HospitalRadOrders.AsNoTracking().Where(o => o.ID == orderId && o.CompanyId == ctx.CompanyId).Select(o => o.Status).FirstOrDefaultAsync(ct);
			if (status == null) return HospitalResult.Fail("not_found");
			// read the head to know what the bytes are; the whole file is buffered (≤ 15 MB) so nothing half-written is kept
			if (size is <= 0 or > HospitalRadImageRules.DicomMaxBytes) return HospitalResult.Fail(HospitalRadImageRules.UploadRefusal(status, size, HospitalRadImageRules.Dicom)!);
			var buffer = new MemoryStream();
			await content.CopyToAsync(buffer, ct);
			var type = HospitalRadImageRules.Sniff(buffer.GetBuffer().AsSpan(0, (int)Math.Min(132, buffer.Length)))
				?? HospitalRadImageRules.SniffStl(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));   // dental P2c
			if (HospitalRadImageRules.UploadRefusal(status, buffer.Length, type) is string why) return HospitalResult.Fail(why);
			HospitalDicomHeader? head = null;
			if (type == HospitalRadImageRules.Dicom)
			{
				buffer.Position = 0;
				head = HospitalRadImageRules.ReadHeader(buffer);
				if (head == null) return HospitalResult.Fail("This file could not be read as a DICOM image");
				// SQL-146: the same picture sent again (a scanner's resend, a device posting twice) is answered as filed, once
				if (head.SopInstanceUid != null && await FiledAsync(ctx, head.SopInstanceUid, ct) is { } before)
					return before.OrderId == orderId ? HospitalResult.Success(before.Id) : HospitalResult.Fail(HospitalRadImageRules.FiledElsewhere);
			}
			buffer.Position = 0;
			// p115 (SQL-166): the hash of exactly the bytes handed to the File Manager below, from this same buffer - never a second read
			var sha256 = HospitalRadImageRules.Sha256(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
			var name = Path.GetFileName(fileName ?? "");
			name = string.IsNullOrWhiteSpace(name) ? "image" : name[..Math.Min(200, name.Length)];
			var doc = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalRadOrder, EntityId = orderId, FileName = name, ContentType = type!, Metadata = Metadata, Reason = "Imaging picture",
			}, buffer, ct);   // the platform authorises `rad` on this order and keeps the bytes
			if (!doc.Ok) return HospitalResult.Fail(doc.ReasonCode is "store_failed" ? "The change could not be saved" : "forbidden");
			var row = new HospitalRadImage
			{
				CompanyId = ctx.CompanyId, RadOrderId = orderId, StorageKey = null, DocumentId = doc.DocumentId, FileName = name,
				ContentType = type!, SizeBytes = (int)buffer.Length, Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim()[..Math.Min(200, caption.Trim().Length)],
				UploadedAt = nowUtc, UploadedByEmployeeId = employeeId,
				DicomSeriesUid = head?.SeriesUid, DicomSeries = head?.Series, DicomModality = head?.Modality, DicomInstance = head?.Instance,
				DicomSopInstanceUid = head?.SopInstanceUid, PriorStudyId = priorStudyId, Sha256 = sha256,
			};
			try
			{
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 208 or 207) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoTables); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } && head?.SopInstanceUid != null)
			{
				// two sends of one picture at the same moment both passed the read above; the unique index let one in, and
				// this one is answered as filed (its copy stays in the File Manager as the order's history: the platform has no delete)
				_db.ChangeTracker.Clear();
				var won = await FiledAsync(ctx, head.SopInstanceUid, ct);
				if (won == null) throw;
				return won.Value.OrderId == orderId ? HospitalResult.Success(won.Value.Id) : HospitalResult.Fail(HospitalRadImageRules.FiledElsewhere);
			}
			return HospitalResult.Success(row.ID);
		}

		/// SQL-146: the picture already filed with this SOP Instance UID in the company, and its order (null: none).
		private async Task<(int Id, int OrderId)?> FiledAsync(BusinessContext ctx, string sopInstanceUid, CancellationToken ct)
		{
			try
			{
				var f = await _db.Set<HospitalRadImage>().AsNoTracking().Where(i => i.CompanyId == ctx.CompanyId && i.DicomSopInstanceUid == sopInstanceUid)
					.Select(i => new { i.ID, i.RadOrderId }).FirstOrDefaultAsync(ct);
				return f == null ? null : (f.ID, f.RadOrderId);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207) { return null; }   // SQL-146 not applied yet: no dedupe, as before
		}

		public async Task<HospitalResult> RemoveAsync(BusinessContext ctx, int imageId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Rad, ct) && !await Can(ctx, HospitalActions.RadReport, ct)) return HospitalResult.Fail("forbidden");
			var img = await Images(ctx).AsNoTracking().FirstOrDefaultAsync(i => i.ID == imageId, ct);
			if (img == null) return HospitalResult.Fail("not_found");
			var status = await _db.HospitalRadOrders.AsNoTracking().Where(o => o.ID == img.RadOrderId && o.CompanyId == ctx.CompanyId).Select(o => o.Status).FirstAsync(ct);
			if (HospitalRadImageRules.RemoveRefusal(status) is string why) return HospitalResult.Fail(why);
			await Images(ctx).Where(i => i.ID == imageId).ExecuteDeleteAsync(ct);
			// a picture on the platform stays there as the order's history (the platform has no delete); a picture not
			// yet moved takes its private bytes with it
			if (img.DocumentId == null && StorageKey.TryParse(img.StorageKey, out var key)) await _storage.DeleteAsync(key, ct);
			return HospitalResult.Success(imageId);
		}

		/// A picture's bytes for staff (`read`), or null — a missing one and a refused one look the same.
		public async Task<(Stream Content, string Type)?> OpenAsync(BusinessContext ctx, int imageId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Read, ct)) return null;
			var img = await Images(ctx).AsNoTracking().FirstOrDefaultAsync(i => i.ID == imageId, ct);
			if (img == null) return null;
			if (img.DocumentId is long d)
			{
				var f = await _docs.OpenCurrentAsync(d, ct);   // the platform authorises the reader on this order
				return f == null ? null : (f.Content, img.ContentType);
			}
			return await ReadAsync(img, ct);
		}

		/// A picture's bytes for a patient: only of an order of one of these patients that the doctor released.
		public async Task<(Stream Content, string Type)?> OpenForPatientAsync(BusinessContext ctx, int imageId, IReadOnlyCollection<int> patientIds, CancellationToken ct = default)
		{
			var img = await (from i in OwnImages(ctx).AsNoTracking()
							 join o in _db.HospitalRadOrders.AsNoTracking() on i.RadOrderId equals o.ID
							 where i.ID == imageId && o.CompanyId == ctx.CompanyId && patientIds.Contains(o.PatientId)
							 select i).FirstOrDefaultAsync(ct);
			if (img == null) return null;
			bool released;
			try { released = await _db.Set<HospitalPortalRelease>().AnyAsync(r => r.CompanyId == ctx.CompanyId && r.Source == HospitalPortalResultSource.Radiology && r.OrderId == img.RadOrderId, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { released = false; }
			return released ? await ReadAsync(img, ct) : null;
		}

		/// H35: moves the pictures attached before H35 onto the platform, keeping their caption, author and time, then
		/// drops their old private bytes. A picture whose move fails stays exactly as it was.
		public async Task<IReadOnlyList<(int ImageId, bool Ok, string? Why)>> MoveLegacyAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var done = new List<(int, bool, string?)>();
			var old = await Images(ctx).AsNoTracking().Where(i => i.DocumentId == null && i.StorageKey != null).OrderBy(i => i.ID).ToListAsync(ct);
			foreach (var img in old)
			{
				if (!StorageKey.TryParse(img.StorageKey, out var key)) { done.Add((img.ID, false, "bad key")); continue; }
				using var buffer = new MemoryStream();
				await using (var s = await _storage.OpenReadAsync(key, ct))
				{
					if (s == null) { done.Add((img.ID, false, "bytes missing")); continue; }
					await s.CopyToAsync(buffer, ct);
				}
				buffer.Position = 0;
				var doc = await _docs.UploadAsync(new DocumentUploadRequest
				{
					EntityType = EntityRegistry.HospitalRadOrder, EntityId = img.RadOrderId, FileName = img.FileName, ContentType = img.ContentType, Metadata = Metadata,
					Reason = "Imaging picture (moved from H31)",
				}, buffer, ct);
				if (!doc.Ok) { done.Add((img.ID, false, doc.ReasonCode)); continue; }
				await Images(ctx).Where(i => i.ID == img.ID).ExecuteUpdateAsync(u => u.SetProperty(i => i.DocumentId, doc.DocumentId).SetProperty(i => i.StorageKey, (string?)null), ct);
				await _storage.DeleteAsync(key, ct);
				done.Add((img.ID, true, null));
			}
			return done;
		}

		/// The orders among these that the doctor released to the portal (whose pictures a patient may see).
		public async Task<HashSet<int>> ReleasedAsync(BusinessContext ctx, IReadOnlyCollection<int> orderIds, CancellationToken ct = default)
		{
			try { return (await _db.Set<HospitalPortalRelease>().AsNoTracking().Where(r => r.CompanyId == ctx.CompanyId && r.Source == HospitalPortalResultSource.Radiology && orderIds.Contains(r.OrderId)).Select(r => r.OrderId).ToListAsync(ct)).ToHashSet(); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return new(); }
		}

		/// The bytes by key — the portal's path (it has no employee context, which the platform needs; the caller has
		/// already checked the order is the patient's own and released) and a picture not yet moved.
		private async Task<(Stream Content, string Type)?> ReadAsync(HospitalRadImage img, CancellationToken ct)
		{
			if (await StoredAsync(_db, img, ct) is not { } f) return null;
			var s = await _storage.OpenReadAsync(f.Key, ct);
			return s == null ? null : (s, img.ContentType);
		}

		/// Where a picture's bytes are kept: the current version of its File Manager document - of the picture's own company,
		/// on its own imaging order - with the size that version was stored at; or, for a picture not yet moved, its own key
		/// (no recorded size). Null: nothing names it. Shared by the portal's read and p115's Storage Commitment proof.
		public static async Task<(StorageKey Key, long? Size)?> StoredAsync(CrossDbContext db, HospitalRadImage img, CancellationToken ct)
		{
			string? raw = img.StorageKey; long? size = null;
			if (img.DocumentId is long d)
			{
				var v = await (from doc in db.Set<PlatformDocument>().AsNoTracking()
							   join ver in db.Set<PlatformDocumentVersion>().AsNoTracking() on doc.CurrentVersionId equals ver.Id
							   where doc.Id == d && doc.CompanyID == img.CompanyId && doc.EntityType == EntityRegistry.HospitalRadOrder && doc.EntityId == img.RadOrderId
								   && ver.CompanyID == img.CompanyId
							   select new { ver.StorageKey, ver.SizeBytes }).FirstOrDefaultAsync(ct);
				raw = v?.StorageKey; size = v?.SizeBytes;
			}
			return StorageKey.TryParse(raw, out var key) ? (key, size) : null;
		}
	}
}
