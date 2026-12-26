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
	// HOSPITAL sg108 — the restore-drill log (Wards › Downtime copies). A drill is written once, with its evidence on the
	// File Manager; nobody edits or deletes it. The screen says how long ago the last drill was and, past the company's
	// interval (a setting), says so in red. Times are entered and shown in the hospital's local time and kept in UTC.
	// ==========================================================================================
	public sealed class HospitalRestoreDrillInput
	{
		public DateTime? DrilledAt { get; set; }        // local
		public DateTime? BackupTakenAt { get; set; }    // local
		public int? RestoreMinutes { get; set; }
		public int? DataLossMinutes { get; set; }
		public string? Outcome { get; set; }
		public string? Note { get; set; }
	}

	public sealed record HospitalRestoreDrillRow(int Id, DateTime DrilledAt, DateTime BackupTakenAt, int RestoreMinutes, int DataLossMinutes,
		string Outcome, string? Note, bool HasEvidence, string? By, string? ByEn);

	/// The screen's line: the last drill (local time) or none, the days since, the interval and whether it has passed.
	public sealed record HospitalRestoreDrillState(DateTime? LastDrill, int? DaysSince, int IntervalDays, bool Overdue);

	public static class HospitalRestoreDrillRules
	{
		public const int DefaultIntervalDays = 90, MinIntervalDays = 7, MaxIntervalDays = 366;
		public const int MaxRestoreMinutes = 10080, MaxDataLossMinutes = 525600, NoteMax = 1000;
		public const long MaxBytes = 10 * 1024 * 1024;
		public const string Metadata = "{\"hospital\":\"restore-drill\"}";

		public const string NeedDrilledAt = "Enter when the restore was tested";
		public const string DrillInFuture = "The drill cannot be in the future";
		public const string NeedBackupAt = "Enter the time of the backup that was restored";
		public const string BackupAfterDrill = "The backup must be taken before the drill";
		public const string NeedRestoreMinutes = "Enter how many minutes the restore took";
		public const string RestoreMinutesRange = "The restore takes between 0 and {0} minutes";
		public const string NeedDataLoss = "Enter how many minutes of work the backup would have lost";
		public const string DataLossRange = "The work lost is between 0 and {0} minutes";
		public const string NeedOutcome = "Choose how the drill ended";
		public const string NeedNote = "Write what was missing or why the restore failed";
		public const string NoteTooLong = "The note is at most {0} characters";
		public const string NeedEvidence = "Attach the drill's evidence: a screenshot or the restore log";
		public const string EvidenceType = "The evidence must be a picture, a PDF or a text file";
		public const string EvidenceTooLarge = "The evidence is at most 10 MB";
		public const string IntervalRange = "The interval is between {0} and {1} days";
		public const string NoTable = "The restore-drill log is not set up on this database yet";

		/// The outcome's label key (HospitalResources), shown in the reader's language.
		public static string Label(string? outcome) => outcome switch
		{
			HospitalRestoreDrillOutcome.Passed => "Restored and read back",
			HospitalRestoreDrillOutcome.Partial => "Restored with gaps",
			HospitalRestoreDrillOutcome.Failed => "Not restored",
			_ => "—",
		};

		/// The first refusal, under its field. drilledUtc/backupUtc are the input's times in UTC.
		public static HospitalResult? Refusal(HospitalRestoreDrillInput i, DateTime? drilledUtc, DateTime? backupUtc, DateTime nowUtc)
		{
			if (drilledUtc == null) return HospitalResult.FailAt("drilledAt", NeedDrilledAt);
			if (drilledUtc > nowUtc.AddMinutes(5)) return HospitalResult.FailAt("drilledAt", DrillInFuture);
			if (backupUtc == null) return HospitalResult.FailAt("backupTakenAt", NeedBackupAt);
			if (backupUtc > drilledUtc) return HospitalResult.FailAt("backupTakenAt", BackupAfterDrill);
			if (i.RestoreMinutes == null) return HospitalResult.FailAt("restoreMinutes", NeedRestoreMinutes);
			if (i.RestoreMinutes is < 0 or > MaxRestoreMinutes) return HospitalResult.FailAt("restoreMinutes", RestoreMinutesRange, MaxRestoreMinutes);
			if (i.DataLossMinutes == null) return HospitalResult.FailAt("dataLossMinutes", NeedDataLoss);
			if (i.DataLossMinutes is < 0 or > MaxDataLossMinutes) return HospitalResult.FailAt("dataLossMinutes", DataLossRange, MaxDataLossMinutes);
			if (string.IsNullOrWhiteSpace(i.Outcome) || !HospitalRestoreDrillOutcome.All.Contains(i.Outcome)) return HospitalResult.FailAt("outcome", NeedOutcome);
			var note = i.Note?.Trim();
			if (i.Outcome != HospitalRestoreDrillOutcome.Passed && string.IsNullOrEmpty(note)) return HospitalResult.FailAt("note", NeedNote);
			if (note?.Length > NoteMax) return HospitalResult.FailAt("note", NoteTooLong, NoteMax);
			return null;
		}

		/// The evidence file's refusal: chosen, an accepted picture, PDF or text type, within 10 MB.
		public static HospitalResult? EvidenceRefusal(string? fileName, string? contentType, long length)
		{
			if (length <= 0 || string.IsNullOrWhiteSpace(fileName)) return HospitalResult.FailAt("file", NeedEvidence);
			var ext = Path.GetExtension(fileName).ToLowerInvariant();
			if (ext is not (".png" or ".jpg" or ".jpeg" or ".pdf" or ".txt" or ".log") || !UploadTypePolicy.IsAcceptedType(ext == ".log" ? ".txt" : ext, contentType))
				return HospitalResult.FailAt("file", EvidenceType);
			if (length > MaxBytes) return HospitalResult.FailAt("file", EvidenceTooLarge);
			return null;
		}

		public static HospitalResult? IntervalRefusal(int? days) =>
			days is >= MinIntervalDays and <= MaxIntervalDays ? null : HospitalResult.FailAt("intervalDays", IntervalRange, MinIntervalDays, MaxIntervalDays);

		/// Whole days since the last drill; overdue when there is none or the interval has passed.
		public static HospitalRestoreDrillState State(DateTime? lastUtc, int intervalDays, DateTime nowUtc)
		{
			if (lastUtc == null) return new(null, null, intervalDays, true);
			int days = Math.Max(0, (int)Math.Floor((nowUtc - lastUtc.Value).TotalDays));
			return new(HospitalNursingService.UtcToWard(lastUtc.Value), days, intervalDays, days > intervalDays);
		}
	}

	public sealed class HospitalRestoreDrillService
	{
		private readonly CrossDbContext _db;
		private readonly IPlatformDocumentService? _docs;   // null for a read only (the report source): recording and evidence need it
		public HospitalRestoreDrillService(CrossDbContext db, IPlatformDocumentService? docs = null) { _db = db; _docs = docs; }
		private IPlatformDocumentService Docs => _docs ?? throw new InvalidOperationException("The restore-drill service records and reads evidence only with the document platform.");

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalRestoreDrill> Drills(int co) => _db.Set<HospitalRestoreDrill>().Where(x => x.CompanyId == co);

		public async Task<int> IntervalAsync(int companyId, CancellationToken ct = default)
		{
			try
			{
				return await _db.Set<HospitalRestoreDrillSettings>().AsNoTracking().Where(s => s.CompanyId == companyId)
					.Select(s => (int?)s.IntervalDays).FirstOrDefaultAsync(ct) ?? HospitalRestoreDrillRules.DefaultIntervalDays;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalRestoreDrillRules.DefaultIntervalDays; }
		}

		/// The last drill (with its evidence) against the company's interval. No table yet = no drill, overdue.
		public async Task<HospitalRestoreDrillState> StateAsync(int companyId, DateTime nowUtc, CancellationToken ct = default)
		{
			int interval = await IntervalAsync(companyId, ct);
			DateTime? last;
			try { last = await Drills(companyId).AsNoTracking().Where(x => x.DocumentId != null).MaxAsync(x => (DateTime?)x.DrilledAt, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { last = null; }
			return HospitalRestoreDrillRules.State(last, interval, nowUtc);
		}

		/// The latest drills first, in local time, with who recorded them.
		public async Task<(List<HospitalRestoreDrillRow> Rows, int Total)> ListAsync(int companyId, int page, int size, CancellationToken ct = default)
		{
			var q = Drills(companyId).AsNoTracking().Where(x => x.DocumentId != null);
			int total;
			try { total = await q.CountAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (new(), 0); }
			return (await RowsAsync(q, (Math.Max(1, page) - 1) * size, size, ct), total);
		}

		/// The drills of a period (local [from, toExclusive)), newest first: the report's rows.
		public async Task<List<HospitalRestoreDrillRow>> InWindowAsync(int companyId, DateTime fromLocal, DateTime toExLocal, CancellationToken ct = default)
		{
			DateTime f = HospitalNursingService.WardToUtc(fromLocal), t = HospitalNursingService.WardToUtc(toExLocal);
			return await RowsAsync(Drills(companyId).AsNoTracking().Where(x => x.DocumentId != null && x.DrilledAt >= f && x.DrilledAt < t), 0, int.MaxValue, ct);
		}

		private async Task<List<HospitalRestoreDrillRow>> RowsAsync(IQueryable<HospitalRestoreDrill> q, int skip, int take, CancellationToken ct)
		{
			try
			{
				var rows = await (from d in q
								  join e in _db.Employee.AsNoTracking() on d.CreatedByEmployeeId equals e.ID into ee
								  from e in ee.DefaultIfEmpty()
								  orderby d.DrilledAt descending, d.ID descending
								  select new { d, e.FullName, e.FullNameEn })
					.Skip(skip).Take(take).ToListAsync(ct);
				return rows.Select(r => new HospitalRestoreDrillRow(r.d.ID, HospitalNursingService.UtcToWard(r.d.DrilledAt), HospitalNursingService.UtcToWard(r.d.BackupTakenAt),
					r.d.RestoreMinutes, r.d.DataLossMinutes, r.d.Outcome, r.d.Note, r.d.DocumentId != null, r.FullName, r.FullNameEn)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		/// Records a drill with its evidence. The row is saved, then the file is filed on it; if the file cannot be filed
		/// the row is removed, so a drill never stands without its evidence.
		public async Task<HospitalResult> RecordAsync(BusinessContext ctx, HospitalRestoreDrillInput input, string? fileName, string? contentType, Stream? content,
			long length, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			DateTime? drilledUtc = input.DrilledAt is DateTime d ? HospitalNursingService.WardToUtc(d) : null;
			DateTime? backupUtc = input.BackupTakenAt is DateTime b ? HospitalNursingService.WardToUtc(b) : null;
			if (HospitalRestoreDrillRules.Refusal(input, drilledUtc, backupUtc, nowUtc) is { } bad) return bad;
			if (HospitalRestoreDrillRules.EvidenceRefusal(fileName, contentType, content == null ? 0 : length) is { } badFile) return badFile;
			byte[] bytes;
			using (var ms = new MemoryStream()) { await content!.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
			if (bytes.Length > HospitalRestoreDrillRules.MaxBytes) return HospitalResult.FailAt("file", HospitalRestoreDrillRules.EvidenceTooLarge);
			var name = Path.GetFileName(fileName!).Trim();
			if (name.Length > 200) name = name[^200..];
			var note = input.Note?.Trim();
			HospitalRestoreDrill row;
			try
			{
				row = new HospitalRestoreDrill
				{
					CompanyId = ctx.CompanyId, DrilledAt = drilledUtc!.Value, BackupTakenAt = backupUtc!.Value, RestoreMinutes = input.RestoreMinutes!.Value,
					DataLossMinutes = input.DataLossMinutes!.Value, Outcome = input.Outcome!, Note = string.IsNullOrEmpty(note) ? null : note,
					CreatedAt = nowUtc, CreatedByEmployeeId = employeeId,
				};
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalRestoreDrillRules.NoTable); }
			using var file = new MemoryStream(bytes);
			var doc = await Docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalRestoreDrill, EntityId = row.ID, FileName = name, ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
				Metadata = HospitalRestoreDrillRules.Metadata, Reason = "Restore drill evidence",
			}, file, ct);
			if (!doc.Ok)
			{
				_db.Remove(row);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.FailAt("file", doc.ReasonCode is "store_failed" ? "The change could not be saved" : "forbidden");
			}
			row.DocumentId = doc.DocumentId;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// A drill's evidence, read back THROUGH THE PLATFORM (its own download authorization) after the check that the
		/// document is this company's and this drill's.
		public async Task<DocumentContent?> EvidenceAsync(int companyId, int drillId, CancellationToken ct = default)
		{
			long? docId;
			try { docId = await Drills(companyId).AsNoTracking().Where(x => x.ID == drillId).Select(x => x.DocumentId).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return null; }
			if (docId is not long id) return null;
			bool ours = await _db.Set<PlatformDocument>().AsNoTracking()
				.AnyAsync(x => x.Id == id && x.CompanyID == companyId && x.EntityType == EntityRegistry.HospitalRestoreDrill && x.EntityId == drillId, ct);
			return ours ? await Docs.OpenCurrentAsync(id, ct) : null;
		}

		public async Task<HospitalResult> SaveIntervalAsync(BusinessContext ctx, int? days, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (HospitalRestoreDrillRules.IntervalRefusal(days) is { } bad) return bad;
			try
			{
				var row = await _db.Set<HospitalRestoreDrillSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
				if (row == null) { row = new HospitalRestoreDrillSettings { CompanyId = ctx.CompanyId }; _db.Add(row); }
				row.IntervalDays = days!.Value; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalRestoreDrillRules.NoTable); }
		}
	}

	/// <summary>
	/// sg108: the owner of a restore drill's evidence on the document platform. The hospital's manage permission (the
	/// screen's gate to record a drill) uploads, views and downloads it; nobody replaces or deletes it, because the file
	/// is the evidence that the backup was restored.
	/// </summary>
	public sealed class HospitalRestoreDrillDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.HospitalRestoreDrill;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.Set<HospitalRestoreDrill>().AsNoTracking().Where(x => x.ID == entityId && entityId > 0)
				.Select(x => (int?)x.CompanyId).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForEntity(EntityRegistry.HospitalRestoreDrill, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.Upload or DocumentAction.View or DocumentAction.Download => HospitalActions.Manage,
			_ => "hospital-document-unsupported",   // replace, delete, manage: the drill's evidence is never changed
		};
	}
}
