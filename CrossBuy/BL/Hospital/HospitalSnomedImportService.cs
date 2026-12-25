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

	/// sg53 (SQL-164): one line of a diagnosis catalogue file: the ICD-10 code, the concept the file gives it and, when it
	/// cannot be imported, why.
	public sealed record HospitalSnomedDxLine(int Line, string? Icd10, string? Snomed, string? Refusal);

	/// A code whose recorded concept the file would replace (written only when the import is applied with «replace»).
	public sealed record HospitalSnomedDxChange(int Line, string Icd10, string Recorded, string InFile);

	/// What a diagnosis file would do to the catalogue: new concepts, different ones (listed), the same, and refused lines.
	public sealed record HospitalSnomedDxPlan(IReadOnlyList<HospitalSnomedDxLine> Lines, int Added, int Changed, int Unchanged, int Refused,
		IReadOnlyList<HospitalSnomedDxChange> Changes)
	{
		public int Total => Added + Changed + Unchanged + Refused;
		public IEnumerable<HospitalSnomedDxLine> RefusedLines => Lines.Where(l => l.Refusal != null);
	}

	/// sg53: what the shared import partial (_SnomedImport.cshtml) needs from its screen: the kind, its latest imports and
	/// the two posts (the Apply URL ends with '/', the import id and "/Apply" follow it).
	public sealed record HospitalSnomedImportScreen(string Kind, IReadOnlyList<HospitalSnomedImportRow> Rows, string PreviewUrl, string ApplyUrl);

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
		// sg53: the diagnosis catalogue's file (ICD-10 code, SNOMED CT concept id)
		public const string ChooseDxFile = "Choose a CSV file of ICD-10 codes and their SNOMED CT concepts";
		public const string NoDxLines = "The file has no ICD-10 code to import";
		public const string DxTwoCells = "The line needs the ICD-10 code, then its SNOMED CT concept id";
		public const string DxTwice = "This ICD-10 code is already on an earlier line of the file";
		public const string DxUnknown = "This ICD-10 code is not in the hospital's diagnosis codes";

		public static bool IsCsvName(string? fileName) => Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".csv" or ".txt";

		/// The file's pair lines. TooMany: more than MaxLines of them (nothing is returned then).
		public static IReadOnlyList<HospitalSnomedImportLine> Parse(string text, out bool tooMany)
		{
			var seen = new HashSet<(string, string)>();
			return Read(text, cells => cells[0].Any(char.IsLetter), (no, cells, unclosed) => Check(no, cells, unclosed, seen), out tooMany);
		}

		/// sg53: the diagnosis file's lines. An ICD-10 code has letters, so the headings are told by the SECOND cell.
		public static IReadOnlyList<HospitalSnomedDxLine> ParseDx(string text, out bool tooMany)
		{
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			return Read(text, cells => cells.Count > 1 && cells[1].Any(char.IsLetter), (no, cells, unclosed) => CheckDx(no, cells, unclosed, seen), out tooMany);
		}

		/// The one reading both kinds share: blank lines skipped, the separator from the first line, a first line of headings
		/// skipped, the line limit, and each line checked with its number in the file.
		private static IReadOnlyList<T> Read<T>(string text, Func<List<string>, bool> isHeading, Func<int, List<string>, bool, T> check, out bool tooMany)
		{
			var outp = new List<T>();
			var lines = HospitalCsv.Lines(text ?? "");
			char? sep = null; bool first = true; tooMany = false;
			for (int i = 0; i < lines.Length; i++)
			{
				var raw = lines[i];
				if (raw.Trim().Length == 0) continue;
				sep ??= HospitalCsv.SeparatorOf(raw).Separator;   // the file's first line decides, as the claim sheet's heading row does
				var cells = HospitalCsv.Cells(raw, sep.Value, out var unclosed);
				if (first) { first = false; if (isHeading(cells)) continue; }
				if (outp.Count == MaxLines) { tooMany = true; return Array.Empty<T>(); }
				outp.Add(check(i + 1, cells, unclosed));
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

		private static HospitalSnomedDxLine CheckDx(int no, List<string> cells, bool unclosed, HashSet<string> seen)
		{
			var code = cells[0].Trim().ToUpperInvariant();
			var s = cells.Count > 1 ? HospitalSnomed.Clean(cells[1]) : null;
			HospitalSnomedDxLine No(string why) => new(no, code.Length == 0 ? null : code, s, why);
			if (unclosed) return No(Unclosed);
			if (code.Length == 0 || s == null) return No(DxTwoCells);
			if (HospitalSnomed.Refusal(s) is string bad) return No(bad);
			if (!seen.Add(code)) return No(DxTwice);
			return new(no, code, s, null);
		}

		/// sg53: the outcomes against the catalogue as it stands (each active code's recorded concept, or null). A code the
		/// catalogue does not hold is refused here; a different concept is Changed and listed, written only with «replace».
		public static HospitalSnomedDxPlan ClassifyDx(IReadOnlyList<HospitalSnomedDxLine> lines, IReadOnlyDictionary<string, string?> catalogue)
		{
			int added = 0, changed = 0, unchanged = 0, refused = 0;
			var outp = new List<HospitalSnomedDxLine>(lines.Count);
			var changes = new List<HospitalSnomedDxChange>();
			foreach (var l in lines)
			{
				var line = l.Refusal == null && !catalogue.ContainsKey(l.Icd10!) ? l with { Refusal = DxUnknown } : l;
				outp.Add(line);
				if (line.Refusal != null) { refused++; continue; }
				var had = catalogue[line.Icd10!];
				if (had == null) added++;
				else if (had == line.Snomed) unchanged++;
				else { changed++; changes.Add(new HospitalSnomedDxChange(line.Line, line.Icd10!, had, line.Snomed!)); }
			}
			return new HospitalSnomedDxPlan(outp, added, changed, unchanged, refused, changes);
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

		/// sg53: each kind's file has its own owner on the document platform, so its own permission: the pairs' the pharmacy's,
		/// the diagnosis catalogue's the hospital management's (a resolver's permission is per entity type, never per row).
		public static string EntityTypeOf(string kind) => kind == HospitalSnomedImportKind.Dx ? EntityRegistry.HospitalSnomedDxImport : EntityRegistry.HospitalSnomedImport;
		public static string ActionOf(string kind) => kind == HospitalSnomedImportKind.Dx ? HospitalActions.Manage : HospitalActions.Pharmacy;

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalSnomedImport> Imports(int companyId, string kind) => _db.Set<HospitalSnomedImport>().Where(x => x.CompanyId == companyId && x.Kind == kind);
		private Task<bool> MayAsync(BusinessContext ctx, string kind, CancellationToken ct) => _access.CanAsync(ctx, ActionOf(kind), null, ct);

		/// The document is this company's and stored on this import, under its kind's owner: the check the Id-only key cannot make.
		private Task<bool> IsTheImportsDocumentAsync(int companyId, string kind, int importId, long documentId, CancellationToken ct)
		{
			var type = EntityTypeOf(kind);
			return _db.Set<PlatformDocument>().AsNoTracking().AnyAsync(d => d.Id == documentId && d.CompanyID == companyId
				&& d.EntityType == type && d.EntityId == importId, ct);
		}

		private async Task<Dictionary<(string, string), string?>> MapAsync(int companyId, CancellationToken ct)
			=> (await _db.Set<HospitalSnomedAllergenMember>().AsNoTracking().Where(m => m.CompanyId == companyId)
				.Select(m => new { m.AllergenCode, m.MemberCode, m.Term }).ToListAsync(ct)).ToDictionary(m => (m.AllergenCode, m.MemberCode), m => m.Term);

		/// sg53: the company's ACTIVE ICD-10 codes, by code (case ignored), with each one's recorded concept.
		private async Task<List<HospitalDiagnosisCode>> CatalogueAsync(int companyId, bool tracked, CancellationToken ct)
		{
			var q = _db.HospitalDiagnosisCodes.Where(c => c.CompanyId == companyId && c.IsActive);
			return await (tracked ? q : q.AsNoTracking()).ToListAsync(ct);
		}
		private static Dictionary<string, HospitalDiagnosisCode> ByCode(IEnumerable<HospitalDiagnosisCode> rows)
			=> rows.GroupBy(c => c.Code.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

		private static string Read(byte[] bytes) { using var rd = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true); return rd.ReadToEnd(); }

		/// The file is checked and counted, then kept: an import row and its document. Nothing on the map changes yet.
		public async Task<(HospitalResult Result, HospitalSnomedImportPlan? Plan)> PreviewAsync(BusinessContext ctx, string? fileName, Stream? content, long length,
			int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			const string kind = HospitalSnomedImportKind.Pairs;
			if (!await MayAsync(ctx, kind, ct)) return (HospitalResult.Fail("forbidden"), null);
			var (bad, name, bytes) = await UploadedAsync(fileName, content, length, HospitalSnomedImportRules.ChooseFile, ct);
			if (bad != null) return (bad, null);
			var lines = HospitalSnomedImportRules.Parse(Read(bytes), out var tooMany);
			if (tooMany) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooManyLines), null);
			if (lines.Count == 0) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.NoLines), null);
			HospitalSnomedImportPlan plan;
			try { plan = HospitalSnomedImportRules.Classify(lines, await MapAsync(ctx.CompanyId, ct)); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (HospitalResult.Fail(HospitalSnomedImportRules.NoTable), null); }
			var kept = await KeepAsync(ctx, kind, name, bytes, plan.Total, plan.Added, plan.Changed, plan.Unchanged, plan.Refused, employeeId, nowUtc, ct);
			return (kept, kept.Ok ? plan : null);
		}

		/// sg53: a diagnosis catalogue file, checked and counted against the catalogue, then kept. Nothing changes yet.
		public async Task<(HospitalResult Result, HospitalSnomedDxPlan? Plan)> PreviewDxAsync(BusinessContext ctx, string? fileName, Stream? content, long length,
			int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			const string kind = HospitalSnomedImportKind.Dx;
			if (!await MayAsync(ctx, kind, ct)) return (HospitalResult.Fail("forbidden"), null);
			var (bad, name, bytes) = await UploadedAsync(fileName, content, length, HospitalSnomedImportRules.ChooseDxFile, ct);
			if (bad != null) return (bad, null);
			var lines = HospitalSnomedImportRules.ParseDx(Read(bytes), out var tooMany);
			if (tooMany) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooManyLines), null);
			if (lines.Count == 0) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.NoDxLines), null);
			HospitalSnomedDxPlan plan;
			try { plan = HospitalSnomedImportRules.ClassifyDx(lines, ByCode(await CatalogueAsync(ctx.CompanyId, false, ct)).ToDictionary(kv => kv.Key, kv => kv.Value.SnomedCode, StringComparer.OrdinalIgnoreCase)); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (HospitalResult.Fail(HospitalDiagnosisCatalogService.NoSlice), null); }
			var kept = await KeepAsync(ctx, kind, name, bytes, plan.Total, plan.Added, plan.Changed, plan.Unchanged, plan.Refused, employeeId, nowUtc, ct);
			return (kept, kept.Ok ? plan : null);
		}

		/// The stored file is written to the map, once. New pairs carry the test mark asked for; a changed pair keeps its own.
		public async Task<(HospitalResult Result, HospitalSnomedImportPlan? Plan)> ApplyAsync(BusinessContext ctx, int importId, bool isTest, int? employeeId,
			DateTime nowUtc, CancellationToken ct)
		{
			const string kind = HospitalSnomedImportKind.Pairs;
			if (!await MayAsync(ctx, kind, ct)) return (HospitalResult.Fail("forbidden"), null);
			var (bad, docId, text) = await StoredAsync(ctx, kind, importId, ct);
			if (bad != null) return (bad, null);
			var lines = HospitalSnomedImportRules.Parse(text!, out var tooMany);
			if (tooMany || lines.Count == 0) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), null);

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			var won = await ClaimAsync(ctx, kind, importId, docId, employeeId, nowUtc, ct);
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
			await CountsAsync(ctx, kind, importId, plan.Total, plan.Added, plan.Changed, plan.Unchanged, plan.Refused, ct);   // what it did, as it stood now
			await tx.CommitAsync(ct);
			return (HospitalResult.Success(importId), plan);
		}

		/// sg53: the stored diagnosis file is written to the catalogue, once. A code without a concept takes the file's; a
		/// different recorded concept is replaced only when «replace» is asked, and is otherwise kept (counted as unchanged).
		/// Nothing is ever removed, and the diagnoses already recorded keep the concept they were recorded with (3b).
		public async Task<(HospitalResult Result, HospitalSnomedDxPlan? Plan)> ApplyDxAsync(BusinessContext ctx, int importId, bool replace, int? employeeId,
			DateTime nowUtc, CancellationToken ct)
		{
			const string kind = HospitalSnomedImportKind.Dx;
			if (!await MayAsync(ctx, kind, ct)) return (HospitalResult.Fail("forbidden"), null);
			var (bad, docId, text) = await StoredAsync(ctx, kind, importId, ct);
			if (bad != null) return (bad, null);
			var lines = HospitalSnomedImportRules.ParseDx(text!, out var tooMany);
			if (tooMany || lines.Count == 0) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), null);

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			var won = await ClaimAsync(ctx, kind, importId, docId, employeeId, nowUtc, ct);
			if (won == 0) { await tx.RollbackAsync(ct); return (HospitalResult.FailAt("import", HospitalSnomedImportRules.AlreadyApplied), null); }
			var byCode = ByCode(await CatalogueAsync(ctx.CompanyId, true, ct));
			var plan = HospitalSnomedImportRules.ClassifyDx(lines, byCode.ToDictionary(kv => kv.Key, kv => kv.Value.SnomedCode, StringComparer.OrdinalIgnoreCase));
			foreach (var l in plan.Lines.Where(l => l.Refusal == null))
			{
				var row = byCode[l.Icd10!];
				if (row.SnomedCode == null || (replace && row.SnomedCode != l.Snomed)) row.SnomedCode = l.Snomed;
			}
			await _db.SaveChangesAsync(ct);
			int changed = replace ? plan.Changed : 0, unchanged = plan.Unchanged + (replace ? 0 : plan.Changed);
			await CountsAsync(ctx, kind, importId, plan.Total, plan.Added, changed, unchanged, plan.Refused, ct);
			await tx.CommitAsync(ct);
			return (HospitalResult.Success(importId), plan with { Changed = changed, Unchanged = unchanged });
		}

		/// The latest imports of one kind, newest first; a file is offered only when it is this company's and this import's.
		public async Task<IReadOnlyList<HospitalSnomedImportRow>> RecentAsync(BusinessContext ctx, string kind, int take, CancellationToken ct)
		{
			try
			{
				var type = EntityTypeOf(kind);
				var list = await Imports(ctx.CompanyId, kind).AsNoTracking().OrderByDescending(x => x.ID).Take(Math.Clamp(take, 1, 50)).ToListAsync(ct);
				var ids = list.Where(x => x.DocumentId != null).Select(x => x.DocumentId!.Value).ToList();
				var theirs = (await _db.Set<PlatformDocument>().AsNoTracking()
					.Where(d => ids.Contains(d.Id) && d.CompanyID == ctx.CompanyId && d.EntityType == type)
					.Select(d => new { d.Id, d.EntityId }).ToListAsync(ct)).Select(d => (d.Id, d.EntityId)).ToHashSet();
				return list.Select(x => new HospitalSnomedImportRow(x.ID, x.FileName, x.Lines, x.Added, x.Changed, x.Unchanged, x.Refused, x.CreatedAt, x.AppliedAt,
					x.DocumentId is long d && theirs.Contains((d, x.ID)) ? d : null)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return Array.Empty<HospitalSnomedImportRow>(); }
		}

		/// For the assistant: imports of one kind kept but not applied yet.
		public async Task<int> WaitingAsync(BusinessContext ctx, string kind, CancellationToken ct)
		{
			try { return await Imports(ctx.CompanyId, kind).AsNoTracking().CountAsync(x => x.AppliedAt == null && x.DocumentId != null, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return 0; }
		}

		// ---- the steps both kinds share (sg53: one flow, never a second copy) ---------------------------------------

		/// The uploaded file's checks: chosen, a CSV, within 2 MB. Its name (the last 200 characters) and bytes.
		private static async Task<(HospitalResult? Refusal, string Name, byte[] Bytes)> UploadedAsync(string? fileName, Stream? content, long length, string choose, CancellationToken ct)
		{
			if (content == null || length <= 0) return (HospitalResult.FailAt("file", choose), "", Array.Empty<byte>());
			var name = Path.GetFileName(fileName ?? "").Trim();
			if (!HospitalSnomedImportRules.IsCsvName(name)) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.NotCsv), "", Array.Empty<byte>());
			if (length > HospitalSnomedImportRules.MaxBytes) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooLarge), "", Array.Empty<byte>());
			if (name.Length > 200) name = name[^200..];
			using var ms = new MemoryStream();
			await content.CopyToAsync(ms, ct);
			if (ms.Length > HospitalSnomedImportRules.MaxBytes) return (HospitalResult.FailAt("file", HospitalSnomedImportRules.TooLarge), "", Array.Empty<byte>());
			return (null, name, ms.ToArray());
		}

		/// The import row and its file on the document platform, under the kind's owner. No file, no import: the row never
		/// stands without its document.
		private async Task<HospitalResult> KeepAsync(BusinessContext ctx, string kind, string name, byte[] bytes, int lines, int added, int changed, int unchanged,
			int refused, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			HospitalSnomedImport row;
			try
			{
				row = new HospitalSnomedImport
				{
					CompanyId = ctx.CompanyId, Kind = kind, FileName = name, Lines = lines, Added = added, Changed = changed, Unchanged = unchanged,
					Refused = refused, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId,
				};
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalSnomedImportRules.NoTable); }
			using var ms = new MemoryStream(bytes);
			var doc = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityTypeOf(kind), EntityId = row.ID, FileName = name, ContentType = "text/csv",
				Metadata = Metadata, Reason = kind == HospitalSnomedImportKind.Dx ? "SNOMED CT diagnosis codes import" : "SNOMED CT map import",
			}, ms, ct);
			if (!doc.Ok)
			{
				_db.Remove(row);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Fail(doc.ReasonCode is "store_failed" ? "The change could not be saved" : "forbidden");
			}
			row.DocumentId = doc.DocumentId;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// The import to apply: this company's, of this kind, not applied, with its own file, read back THROUGH THE PLATFORM
		/// (its own download authorization) after the check that it is this company's and this import's.
		private async Task<(HospitalResult? Refusal, long DocId, string? Text)> StoredAsync(BusinessContext ctx, string kind, int importId, CancellationToken ct)
		{
			HospitalSnomedImport? row;
			try { row = await Imports(ctx.CompanyId, kind).AsNoTracking().FirstOrDefaultAsync(x => x.ID == importId, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (HospitalResult.Fail(HospitalSnomedImportRules.NoTable), 0, null); }
			if (row == null) return (HospitalResult.Fail("not_found"), 0, null);
			if (row.AppliedAt != null) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.AlreadyApplied), 0, null);
			if (row.DocumentId is not long docId || !await IsTheImportsDocumentAsync(ctx.CompanyId, kind, importId, docId, ct))
				return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), 0, null);
			var content = await _docs.OpenCurrentAsync(docId, ct);   // the platform's own download authorization
			if (content == null) return (HospitalResult.FailAt("import", HospitalSnomedImportRules.FileGone), 0, null);
			byte[] bytes;
			await using (content.Content) { using var ms = new MemoryStream(); await content.Content.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
			return (null, docId, Read(bytes));
		}

		/// Applied once: the row is marked by a conditional update (still not applied, still its file), inside the caller's
		/// transaction, so a second send finds nothing to mark.
		private Task<int> ClaimAsync(BusinessContext ctx, string kind, int importId, long docId, int? employeeId, DateTime nowUtc, CancellationToken ct)
			=> Imports(ctx.CompanyId, kind).Where(x => x.ID == importId && x.AppliedAt == null && x.DocumentId == docId)
				.ExecuteUpdateAsync(s => s.SetProperty(x => x.AppliedAt, nowUtc).SetProperty(x => x.AppliedByEmployeeId, employeeId), ct);

		private Task<int> CountsAsync(BusinessContext ctx, string kind, int importId, int lines, int added, int changed, int unchanged, int refused, CancellationToken ct)
			=> Imports(ctx.CompanyId, kind).Where(x => x.ID == importId).ExecuteUpdateAsync(s => s
				.SetProperty(x => x.Lines, lines).SetProperty(x => x.Added, added).SetProperty(x => x.Changed, changed)
				.SetProperty(x => x.Unchanged, unchanged).SetProperty(x => x.Refused, refused), ct);
	}
}
