using System.Globalization;
using System.Text.Json;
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
	// HOSPITAL SQL-136 — SNAPSHOTS OF THE REMOTE EXAM (phase 2 of linking the hospital to its devices). A still of a
	// device's picture, kept on the patient's record (the File Manager) while the exam is live:
	//   · Only a DEVICE's picture: its computer's screen or its video output. The room camera shows the patient — a photo
	//     of the patient needs the patient's photo consent and its own path (the drawings' lesion photos), not this one.
	//   · Always taken on the HOSPITAL side, from the source itself at its full size — never the compressed picture the
	//     consultant receives. The consultant ASKS (a «snap» message); the doctor decides with one confirmation.
	//   · Kept as a document on the patient (EntityType HospitalPatient), tagged with the session and the source; the
	//     platform authorises the upload as for any document of the patient.
	//   · Both sides list the session's snapshots in the room; the consultant opens them only while the access is live.
	// ==========================================================================================
	public sealed record HospitalExamSnapshot(long DocumentId, string Source, DateTime At);

	public static class HospitalExamSnapshotRules
	{
		public const long MaxBytes = 5 * 1024 * 1024;
		public const int MaxPerSession = 60;
		public static readonly IReadOnlyList<string> Sources = new[] { HospitalExamSource.Screen, HospitalExamSource.Device };
		public const string NotADevice = "Only the device's screen or its video can be kept as a snapshot";
		public const string BadImage = "The snapshot must be an image of up to 5 MB";
		public const string TooMany = "This exam already keeps as many snapshots as it can";

		/// The document's tag (the platform takes a JSON object); the session's own prefix finds its snapshots.
		public const string Prefix = "{\"hospital\":\"exam-snapshot\"";
		public static string SessionPrefix(int sessionId) => Prefix + ",\"session\":" + sessionId.ToString(CultureInfo.InvariantCulture) + ",";
		public static string Metadata(int sessionId, string source) => SessionPrefix(sessionId) + "\"source\":\"" + source + "\"}";
		public static string? SourceOf(string? metadata) =>
			metadata == null ? null : Sources.FirstOrDefault(s => metadata.EndsWith(",\"source\":\"" + s + "\"}", StringComparison.Ordinal));

		public static string FileName(int sessionId, string source, DateTime nowUtc, string ext) =>
			"exam-" + sessionId.ToString(CultureInfo.InvariantCulture) + "-" + source + "-" + nowUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ext;

		/// The consultant's ask: {"source":"screen|device"}; null when it names anything else.
		public static string? SourceOfAsk(string? payload)
		{
			if (string.IsNullOrWhiteSpace(payload)) return null;
			try
			{
				using var doc = JsonDocument.Parse(payload);
				if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("source", out var s) || s.ValueKind != JsonValueKind.String) return null;
				var v = s.GetString();
				return Sources.Contains(v) ? v : null;
			}
			catch (JsonException) { return null; }
		}

		public static string? TakeRefusal(HospitalConsultSession s, HospitalConsultGrant g, string? source, long length, int kept, DateTime nowUtc) =>
			HospitalConsultSessionRules.JoinRefusal(s, g, nowUtc) is string why ? why
			: !Sources.Contains(source) ? NotADevice
			: length <= 0 || length > MaxBytes ? BadImage
			: kept >= MaxPerSession ? TooMany
			: null;
	}

	public sealed class HospitalExamSnapshotService
	{
		private readonly CrossDbContext _db;
		private readonly IPlatformDocumentService _docs;
		private readonly IDocumentStorage _storage;

		public HospitalExamSnapshotService(CrossDbContext db, IPlatformDocumentService docs, IDocumentStorage storage)
		{ _db = db; _docs = docs; _storage = storage; }

		private IQueryable<PlatformDocument> Of(HospitalExamRoom room)
		{
			int co = room.Session.CompanyId, pid = room.Grant.PatientId;
			string prefix = HospitalExamSnapshotRules.SessionPrefix(room.Session.ID);
			return _db.Set<PlatformDocument>().AsNoTracking()
				.Where(d => d.CompanyID == co && d.EntityType == EntityRegistry.HospitalPatient && d.EntityId == pid && d.Status == "Active" && d.Metadata != null && d.Metadata.StartsWith(prefix));
		}

		/// A still of the device's screen or video, onto the patient's record — while the exam is live.
		public async Task<HospitalResult> TakeAsync(HospitalExamRoom room, string? source, Stream content, long length, DateTime nowUtc, CancellationToken ct = default)
		{
			int kept = await Of(room).CountAsync(ct);
			if (HospitalExamSnapshotRules.TakeRefusal(room.Session, room.Grant, source, length, kept, nowUtc) is string why) return HospitalResult.Fail(why);
			using var buffer = new MemoryStream();
			await content.CopyToAsync(buffer, ct);
			if (buffer.Length > HospitalExamSnapshotRules.MaxBytes) return HospitalResult.Fail(HospitalExamSnapshotRules.BadImage);
			var kind = HospitalPatientPhotoRules.Sniff(buffer.GetBuffer().AsSpan(0, (int)Math.Min(12, buffer.Length)));
			if (kind is not { } k) return HospitalResult.Fail(HospitalExamSnapshotRules.BadImage);
			buffer.Position = 0;
			var r = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalPatient, EntityId = room.Grant.PatientId,
				FileName = HospitalExamSnapshotRules.FileName(room.Session.ID, source!, nowUtc, k.Ext), ContentType = k.ContentType,
				Metadata = HospitalExamSnapshotRules.Metadata(room.Session.ID, source!), Reason = "Remote exam snapshot: " + source,
			}, buffer, ct);
			if (!r.Ok) return HospitalResult.Fail(r.ReasonCode == DocumentAccessReasons.Allowed ? "The change could not be saved" : "forbidden");
			return HospitalResult.Success((int)r.DocumentId);
		}

		/// The session's snapshots, newest first.
		public async Task<IReadOnlyList<HospitalExamSnapshot>> ListAsync(HospitalExamRoom room, CancellationToken ct = default)
		{
			var rows = await Of(room).OrderByDescending(d => d.Id).Take(HospitalExamSnapshotRules.MaxPerSession)
				.Select(d => new { d.Id, d.Metadata, d.CreatedAt }).ToListAsync(ct);
			return rows.Select(d => new HospitalExamSnapshot(d.Id, HospitalExamSnapshotRules.SourceOf(d.Metadata) ?? HospitalExamSource.Screen, d.CreatedAt)).ToList();
		}

		/// A snapshot's bytes — only when the document is one of THIS session's (an id in a URL never reaches another file).
		public async Task<(Stream Content, string ContentType)?> OpenAsync(HospitalExamRoom room, long documentId, CancellationToken ct = default)
		{
			var doc = await Of(room).Where(d => d.Id == documentId).Select(d => new { d.Id, d.CurrentVersionId }).FirstOrDefaultAsync(ct);
			if (doc?.CurrentVersionId is not long vid) return null;
			var v = await _db.Set<PlatformDocumentVersion>().AsNoTracking().Where(x => x.Id == vid && x.CompanyID == room.Session.CompanyId && x.DocumentId == doc.Id)
				.Select(x => new { x.StorageKey, x.ContentType }).FirstOrDefaultAsync(ct);
			if (v == null || !StorageKey.TryParse(v.StorageKey, out var key)) return null;
			var s = await _storage.OpenReadAsync(key, ct);
			return s == null ? null : (s, v.ContentType);
		}
	}
}
