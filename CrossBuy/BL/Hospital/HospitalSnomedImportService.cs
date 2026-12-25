using System.Text;
using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// One line of an import file: its number in the file, the pair it holds and, when it cannot be imported, why.
	public sealed record HospitalSnomedImportLine(int Line, string? Allergen, string? Member, string? Term, string? Refusal);

	/// What a file would do to the map, or did: the lines read and the four outcomes, which add up to them.
	public sealed record HospitalSnomedImportPlan(IReadOnlyList<HospitalSnomedImportLine> Lines, int Added, int Changed, int Unchanged, int Refused)
	{
		public int Total => Added + Changed + Unchanged + Refused;
		public IEnumerable<HospitalSnomedImportLine> RefusedLines => Lines.Where(l => l.Refusal != null);
	}

	/// An import as the screen lists it. DocumentId is given only when the stored file is this company's and this import's.
	public sealed record HospitalSnomedImportRow(int Id, string FileName, int Lines, int Added, int Changed, int Unchanged, int Refused,
		DateTime CreatedAt, DateTime? AppliedAt, long? DocumentId);

	/// <summary>
	/// sg50b — the "falls under" pairs of the SNOMED CT allergen map, read from a CSV file (Primary 2026-12-25). Each line is
	/// "allergen concept id, the concept id that falls under it, term (optional)", split as the claim sheet splits (HospitalCsv);
	/// a first line with letters in its first cell is the file's headings and is skipped. Every line is checked as the map's
	/// own form checks a pair; a line that fails is refused with its number and the reason, and the rest still import.
	/// A pair already on the map is Unchanged, or Changed when the file gives it a different term (a blank term keeps the
	/// one recorded). Nothing is ever removed by an import.
	/// </summary>
	public static class HospitalSnomedImportRules
	{
		public const int MaxBytes = 2_000_000;
		public const int MaxLines = 20_000;
		public const string ChooseFile = "Choose a CSV file of SNOMED CT pairs";
		public const string NotCsv = "The file must be a CSV file (.csv or .txt)";
		public const string TooLarge = "The file is larger than 2 MB";
		public const string TooManyLines = "The file has more than 20,000 lines";
		public const string NoLines = "The file has no pair to import";
		public const string TwoCodes = "The line needs two concept ids: the allergen, then what falls under it";
		public const string Unclosed = "A quote on this line is never closed";
		public const string Twice = "This pair is already on an earlier line of the file";
		public const string AlreadyApplied = "This import has already been applied";
		public const string FileGone = "The imported file could not be opened";
		public const string NoTable = "The SNOMED CT import table is not created yet (SQL-162)";

		public static bool IsCsvName(string? fileName) => Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".csv" or ".txt";

		/// The file's pair lines. TooMany: more than MaxLines of them (nothing is returned then).
		public static IReadOnlyList<HospitalSnomedImportLine> Parse(string text, out bool tooMany)
		{
			var outp = new List<HospitalSnomedImportLine>();
			var seen = new HashSet<(string, string)>();
			var lines = HospitalCsv.Lines(text ?? "");
			char? sep = null; bool first = true; tooMany = false;
			for (int i = 0; i < lines.Length; i++)
			{
				var raw = lines[i];
				if (raw.Trim().Length == 0) continue;
				sep ??= HospitalCsv.SeparatorOf(raw).Separator;   // the file's first line decides, as the claim sheet's heading row does
				var cells = HospitalCsv.Cells(raw, sep.Value, out var unclosed);
				if (first) { first = false; if (cells[0].Any(char.IsLetter)) continue; }
				if (outp.Count == MaxLines) { tooMany = true; return Array.Empty<HospitalSnomedImportLine>(); }
				outp.Add(Check(i + 1, cells, unclosed, seen));
			}
			return outp;
		}

		private static HospitalSnomedImportLine Check(int no, List<string> cells, bool unclosed, HashSet<(string, string)> seen)
		{
			var a = HospitalSnomed.Clean(cells[0]);
			var m = cells.Count > 1 ? HospitalSnomed.Clean(cells[1]) : null;
			var term = cells.Count > 2 ? cells[2].Trim() : null;
			if (string.IsNullOrEmpty(term)) term = null;
			HospitalSnomedImportLine No(string why) => new(no, a, m, term, why);
			if (unclosed) return No(Unclosed);
			if (a == null || m == null) return No(TwoCodes);
			if (HospitalSnomed.Refusal(a) is string ba) return No(ba);
			if (HospitalSnomed.Refusal(m) is string bm) return No(bm);
			if (a == m) return No(HospitalSnomedMapService.SamePair);
			if (term?.Length > 200) return No(HospitalSnomedMapService.TermTooLong);
			if (!seen.Add((a, m))) return No(Twice);
			return new(no, a, m, term, null);
		}

		/// The four outcomes against the map as it stands (each pair's recorded term).
		public static HospitalSnomedImportPlan Classify(IReadOnlyList<HospitalSnomedImportLine> lines, IReadOnlyDictionary<(string, string), string?> map)
		{
			int added = 0, changed = 0, unchanged = 0, refused = 0;
			foreach (var l in lines)
			{
				if (l.Refusal != null) refused++;
				else if (!map.TryGetValue((l.Allergen!, l.Member!), out var had)) added++;
				else if (l.Term != null && l.Term != had) changed++;
				else unchanged++;
			}
			return new HospitalSnomedImportPlan(lines, added, changed, unchanged, refused);
		}
	}

	/// <summary>
	/// sg50b — the import itself. Upload: the file is checked, its preview counted, an import row written (SQL-162) and the
	/// file stored on the document platform under that row (EntityRegistry.HospitalSnomedImport, the pharmacy's permission,
	/// HospitalSnomedImportDocumentOwnerResolver). Apply: the stored file is read back THROUGH THE PLATFORM (its own
	/// authorization), counted again against the map as it is now, and written; the row is marked applied by a conditional
	/// update (AppliedAt still null), in the same transaction, so an import is applied once however often it is sent.
	/// The key to PlatformDocuments is on Id alone (SQL-162): every read first checks the document is this company's and this
	/// import's (Primary 2026-12-25), and a mismatch reads as "could not be opened".
	/// </summary>
	public sealed class HospitalSnomedImportService
	{
		public const string Metadata = "{\"hospital\":\"snomed-import\"}";   // the platform takes a JSON object
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IPlatformDocumentService _docs;

		public HospitalSnomedImportService(CrossDbContext db, IHospitalAccessService access, IPlatformDocumentService docs) { _db = db; _access = access; _docs = docs; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalSnomedImport> Imports(int companyId) => _db.Set<HospitalSnomedImport>().Where(x => x.CompanyId == companyId);
		private Task<bool> MayAsync(BusinessContext ctx, CancellationToken ct) => _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct);

		/// The document is this company's and stored on this import: the check the Id-only key cannot make.
		private Task<bool> IsTheImportsDocumentAsync(int companyId, int importId, long documentId, CancellationToken ct)
			=> _db.Set<PlatformDocument>().AsNoTracking().AnyAsync(d => d.Id == documentId && d.CompanyID == companyId
				&& d.EntityType == EntityRegistry.HospitalSnomedImport && d.EntityId == importId, ct);

		private async Task<Dictionary<(string, string), string?>> MapAsync(int companyId, CancellationToken ct)
			=> (await _db.Set<HospitalSnomedAllergenMember>().AsNoTracking().Where(m => m.CompanyId == companyId)
				.Select(m => new { m.AllergenCode, m.MemberCode, m.Term }).ToListAsync(ct)).ToDictionary(m => (m.AllergenCode, m.MemberCode), m => m.Term);

		private static string Read(byte[] bytes) { using var rd = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true); return rd.ReadToEnd(); }

		/// The file is checked and counted, then kept: an import row and its document. Nothing on the map changes yet.
		public async Task<(HospitalResult Result, HospitalSnomedImportPlan? Plan)> PreviewAsync(BusinessContext ctx, string? fileName, Stream? content, long length,
			int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			if (!await MayAsync(ctx, ct)) return (HospitalResult.Fail("forbidden"), null);
			if (content == null || length <= 0) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.ChooseFile), null);
			var name = Path.GetFileName(fileName ?? "").Trim();
			if (!HospitalSnomedImportRules.IsCsvName(name)) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.NotCsv), null);
			if (length > HospitalSnomedImportRules.MaxBytes) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooLarge), null);
			if (name.Length > 200) name = name[^200..];
			using var ms = new MemoryStream();
			await content.CopyToAsync(ms, ct);
			if (ms.Length > HospitalSnomedImportRules.MaxBytes) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooLarge), null);
			var lines = HospitalSnomedImportRules.Parse(Read(ms.ToArray()), out var tooMany);
			if (tooMany) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooManyLines), null);
			if (lines.Count == 0) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.NoLines), null);
			HospitalSnomedImport row;
			HospitalSnomedImportPlan plan;
			try
			{
				plan = HospitalSnomedImportRules.Classify(lines, await MapAsync(ctx.CompanyId, ct));
				row = new HospitalSnomedImport
				{
					CompanyId = ctx.CompanyId, FileName = name, Lines = plan.Total, Added = plan.Added, Changed = plan.Changed, Unchanged = plan.Unchanged,
					Refused = plan.Refused, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId,
				};
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return (HospitalResult.Fail(HospitalSnomedImportRules.NoTable), null); }
			ms.Position = 0;
			var doc = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalSnomedImport, EntityId = row.ID, FileName = name, ContentType = "text/csv",
				Metadata = Metadata, Reason = "SNOMED CT map import",
			}, ms, ct);
			if (!doc.Ok)
			{
				_db.Remove(row);   // no file, no import: the row never stands without its document
				await _db.SaveChangesAsync(ct);
				return (HospitalResult.Fail(doc.ReasonCode is "store_failed" ? "The change could not be saved" : "forbidden"), null);
			}
			row.DocumentId = doc.DocumentId;
			await _db.SaveChangesAsync(ct);
			return (HospitalResult.Success(row.ID), plan);
		}

		/// The stored file is written to the map, once. New pairs carry the test mark asked for; a changed pair keeps its own.
		public async Task<(HospitalResult Result, HospitalSnomedImportPlan? Plan)> ApplyAsync(BusinessContext ctx, int importId, bool isTest, int? employeeId,
			DateTime nowUtc, CancellationToken ct)
		{
			if (!await MayAsync(ctx, ct)) return (HospitalResult.Fail("forbidden"), null);
			HospitalSnomedImport? row;
			try { row = await Imports(ctx.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == importId, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (HospitalResult.Fail(HospitalSnomedImportRules.NoTable), null); }
			if (row == null) return (HospitalResult.Fail("not_found"), null);
			if (row.AppliedAt != null) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.AlreadyApplied), null);
			if (row.DocumentId is not long docId || !await IsTheImportsDocumentAsync(ctx.CompanyId, importId, docId, ct))
				return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), null);
			var content = await _docs.OpenCurrentAsync(docId, ct);   // the platform's own download authorization
			if (content == null) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), null);
			byte[] bytes;
			await using (content.Content) { using var ms = new MemoryStream(); await content.Content.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
			var lines = HospitalSnomedImportRules.Parse(Read(bytes), out var tooMany);
			if (tooMany || lines.Count == 0) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), null);

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			var won = await Imports(ctx.CompanyId).Where(x => x.ID == importId && x.AppliedAt == null && x.DocumentId == docId)
				.ExecuteUpdateAsync(s => s.SetProperty(x => x.AppliedAt, nowUtc).SetProperty(x => x.AppliedByEmployeeId, employeeId), ct);
			if (won == 0) { await tx.RollbackAsync(ct); return (HospitalResult.FailAt("import", HospitalSnomedImportRules.AlreadyApplied), null); }
			var rows = await _db.Set<HospitalSnomedAllergenMember>().Where(m => m.CompanyId == ctx.CompanyId).ToListAsync(ct);
			var byPair = rows.ToDictionary(m => (m.AllergenCode, m.MemberCode));
			var plan = HospitalSnomedImportRules.Classify(lines, byPair.ToDictionary(kv => kv.Key, kv => kv.Value.Term));
			foreach (var l in lines.Where(l => l.Refusal == null))
			{
				if (!byPair.TryGetValue((l.Allergen!, l.Member!), out var had))
					_db.Add(new HospitalSnomedAllergenMember { CompanyId = ctx.CompanyId, AllergenCode = l.Allergen!, MemberCode = l.Member!, Term = l.Term, IsTest = isTest, UpdatedAt = nowUtc, UpdatedByEmployeeId = employeeId });
				else if (l.Term != null && l.Term != had.Term) { had.Term = l.Term; had.UpdatedAt = nowUtc; had.UpdatedByEmployeeId = employeeId; }
			}
			await _db.SaveChangesAsync(ct);
			await Imports(ctx.CompanyId).Where(x => x.ID == importId).ExecuteUpdateAsync(s => s
				.SetProperty(x => x.Lines, plan.Total).SetProperty(x => x.Added, plan.Added).SetProperty(x => x.Changed, plan.Changed)
				.SetProperty(x => x.Unchanged, plan.Unchanged).SetProperty(x => x.Refused, plan.Refused), ct);   // what it did, as it stood now
			await tx.CommitAsync(ct);
			return (HospitalResult.Success(importId), plan);
		}

		/// The latest imports, newest first; a file is offered only when it is this company's and this import's.
		public async Task<IReadOnlyList<HospitalSnomedImportRow>> RecentAsync(BusinessContext ctx, int take, CancellationToken ct)
		{
			try
			{
				var list = await Imports(ctx.CompanyId).AsNoTracking().OrderByDescending(x => x.ID).Take(Math.Clamp(take, 1, 50)).ToListAsync(ct);
				var ids = list.Where(x => x.DocumentId != null).Select(x => x.DocumentId!.Value).ToList();
				var theirs = (await _db.Set<PlatformDocument>().AsNoTracking()
					.Where(d => ids.Contains(d.Id) && d.CompanyID == ctx.CompanyId && d.EntityType == EntityRegistry.HospitalSnomedImport)
					.Select(d => new { d.Id, d.EntityId }).ToListAsync(ct)).Select(d => (d.Id, d.EntityId)).ToHashSet();
				return list.Select(x => new HospitalSnomedImportRow(x.ID, x.FileName, x.Lines, x.Added, x.Changed, x.Unchanged, x.Refused, x.CreatedAt, x.AppliedAt,
					x.DocumentId is long d && theirs.Contains((d, x.ID)) ? d : null)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return Array.Empty<HospitalSnomedImportRow>(); }
		}

		/// For the assistant: imports kept but not applied yet.
		public async Task<int> WaitingAsync(BusinessContext ctx, CancellationToken ct)
		{
			try { return await Imports(ctx.CompanyId).AsNoTracking().CountAsync(x => x.AppliedAt == null && x.DocumentId != null, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return 0; }
		}
	}
}
