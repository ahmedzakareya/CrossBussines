using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// SQL-207 (owner 2026-12-30) — two outside lists the hospital reads beside its own:
	//   · ICD-10-CM FY2027, 74,879 codes. A US government work in the public domain, so it ships with the product
	//     (BL/Hospital/Reference). It is a REFERENCE: the doctor's search reads it after the hospital's own codes, and a code
	//     picked from it joins the hospital's codes. The hospital's codes and their Arabic names never change. English only.
	//   · DDInter, drug interactions with a level and no description. Its licence (CC BY-NC-SA 4.0) forbids commercial use, so
	//     its files are NEVER in this repository: the hospital uploads them, every row names the source, and one action
	//     removes them all. Major stops an order like any major pair, moderate warns, the minor and unknown levels are not
	//     loaded. A pair of the hospital's own table, in use or switched off, always wins.
	// ==========================================================================================
	public static class HospitalIcd10List
	{
		public const string Edition = "ICD-10-CM FY2027";
		public const string Resource = "icd10cm-2027.txt.gz";
		public const string NoTable = "The reference lists are not created yet (SQL-207)";

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;

		/// The shipped list, one "code TAB name" a line.
		public static IEnumerable<(string Code, string Name)> Shipped()
		{
			using var file = typeof(HospitalIcd10List).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException(Resource);
			using var rd = new StreamReader(new GZipStream(file, CompressionMode.Decompress), Encoding.UTF8);
			while (rd.ReadLine() is string line)
				if (line.Split('\t', 2) is [var code, var name] && code.Length > 0) yield return (code, name);
		}

		/// A code as it is written: the point after the third character ("e119" → "E11.9").
		public static string Dotted(string code)
		{
			var c = code.Trim().Replace(".", "").ToUpperInvariant();
			return c.Length <= 3 ? c : c[..3] + "." + c[3..];
		}

		private static readonly Regex CodeLike = new(@"^[A-Za-z]\d[0-9A-Za-z.]{0,7}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
		public static bool IsCodeLike(string term) => CodeLike.IsMatch(term);

		/// The reference codes a doctor's words find that the hospital's own list does not hold (a code it switched off stays off).
		public static async Task<List<HospitalDiagnosisCode>> SearchAsync(CrossDbContext db, int companyId, string term, int take, CancellationToken ct)
		{
			term = term.Trim();
			if (take <= 0 || term.Length < 2) return new();
			var q = db.Set<HospitalIcd10Reference>().AsNoTracking().Where(r => !db.HospitalDiagnosisCodes.Any(c => c.CompanyId == companyId && c.Code == r.Code));
			if (IsCodeLike(term)) { var code = Dotted(term); q = q.Where(r => r.Code.StartsWith(code)).OrderBy(r => r.Code); }
			else
			{
				if (term.Length < 3) return new();
				foreach (var w in term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(6)) q = q.Where(r => r.NameEn.Contains(w));
				q = q.OrderBy(r => r.NameEn.Length).ThenBy(r => r.Code);   // the plain diagnosis before its many variants
			}
			try { return (await q.Take(take).ToListAsync(ct)).Select(r => new HospitalDiagnosisCode { CompanyId = companyId, Code = r.Code, Name = r.NameEn, NameEn = r.NameEn }).ToList(); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		/// The codes about to be recorded: one the hospital does not hold yet and the reference does joins the hospital's list
		/// (its name in English until the hospital writes the Arabic). An unknown code is left for the caller to refuse.
		public static async Task AdoptAsync(CrossDbContext db, int companyId, IEnumerable<string?> codes, CancellationToken ct)
		{
			var want = codes.Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			if (want.Count == 0) return;
			var have = await db.HospitalDiagnosisCodes.AsNoTracking().Where(c => c.CompanyId == companyId && want.Contains(c.Code)).Select(c => c.Code).ToListAsync(ct);
			var missing = want.Except(have, StringComparer.OrdinalIgnoreCase).ToList();
			if (missing.Count == 0) return;
			List<HospitalIcd10Reference> found;
			try { found = await db.Set<HospitalIcd10Reference>().AsNoTracking().Where(r => missing.Contains(r.Code)).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return; }
			if (found.Count == 0) return;
			var rows = found.Select(r => new HospitalDiagnosisCode { CompanyId = companyId, Code = r.Code, Name = r.NameEn, NameEn = r.NameEn, CreatedAt = DateTime.UtcNow }).ToList();
			db.HospitalDiagnosisCodes.AddRange(rows);
			try { await db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{ foreach (var r in rows) db.Entry(r).State = EntityState.Detached; }   // another doctor picked it at the same moment: it is there
		}
	}

	/// What the DDInter files hold: the pairs to load, how many each other level had, and the lines that could not be read.
	public sealed record HospitalPairFile(IReadOnlyDictionary<(string A, string B), string> Pairs, int LeftOut, int Unread);

	/// The state of the loaded list. Drugs / DrugsMet: the hospital's medicines, and how many of them the list knows.
	public sealed record HospitalPairReferenceState(bool Installed, int Major, int Moderate, DateTime? LoadedAt, int Drugs, int DrugsMet);

	public static class HospitalPairReferenceRules
	{
		public const string Source = "DDInter (CC BY-NC-SA 4.0)";
		public const string EffectAr = "تذكر قاعدة DDInter تداخلًا بين الدواءين دون وصف لأثره. راجع الصيدلي.";
		public const string EffectEn = "The DDInter list records an interaction between these medicines and gives no description. Ask the pharmacist.";
		public const string ChooseFiles = "Choose the DDInter CSV files";
		public const string NotDdinter = "These files are not DDInter interaction files";
		public const string TooLarge = "The files are larger than 20 MB together";
		public const long MaxBytes = 20_000_000;

		/// The list writes some medicines by another name than ours; either name in an order finds the pair.
		private static readonly IReadOnlyDictionary<string, string[]> OtherNames = new Dictionary<string, string[]>
		{
			["acetaminophen"] = new[] { "paracetamol" }, ["acetylsalicylic acid"] = new[] { "aspirin" }, ["glyburide"] = new[] { "glibenclamide" },
			["salbutamol"] = new[] { "albuterol" }, ["epinephrine"] = new[] { "adrenaline" }, ["norepinephrine"] = new[] { "noradrenaline" },
			["meperidine"] = new[] { "pethidine" }, ["cyclosporine"] = new[] { "ciclosporin" }, ["acyclovir"] = new[] { "aciclovir" },
			["valproic acid"] = new[] { "valproate" }, ["cephalexin"] = new[] { "cefalexin" }, ["chlorpheniramine"] = new[] { "chlorphenamine" },
			["scopolamine"] = new[] { "hyoscine" }, ["succinylcholine"] = new[] { "suxamethonium" }, ["lidocaine"] = new[] { "lignocaine" },
			["rifampicin"] = new[] { "rifampin" }, ["furosemide"] = new[] { "frusemide" }, ["levothyroxine"] = new[] { "thyroxine" },
			["alendronic acid"] = new[] { "alendronate" }, ["nitroglycerin"] = new[] { "glyceryl trinitrate" }, ["torasemide"] = new[] { "torsemide" },
			["mesalazine"] = new[] { "mesalamine" }, ["dicyclomine"] = new[] { "dicycloverine" }, ["cholecalciferol"] = new[] { "colecalciferol" },
			["clavulanic acid"] = new[] { "clavulanate" }, ["phylloquinone"] = new[] { "phytomenadione", "vitamin k" },
			["ursodeoxycholic acid"] = new[] { "ursodiol" }, ["lithium carbonate"] = new[] { "lithium" }, ["trihexyphenidyl"] = new[] { "benzhexol" },
		};

		public static bool Meets(string text, string name) => HospitalDrugSafetyRules.Mentions(text, name)
			|| (OtherNames.TryGetValue(name, out var more) && more.Any(o => HospitalDrugSafetyRules.Mentions(text, o)));

		/// Reads DDInter's own files (DDInterID_A, Drug_A, DDInterID_B, Drug_B, Level). A pair met twice keeps its highest
		/// level. A medicine written for one route only ("lidocaine (topical)") is left out: an order's name cannot tell it.
		/// Null when a file is not one of them.
		public static HospitalPairFile? Parse(IEnumerable<string> files)
		{
			var pairs = new Dictionary<(string, string), string>(); int left = 0, unread = 0;
			foreach (var text in files)
			{
				bool first = true;
				foreach (var line in HospitalCsv.Lines(text))
				{
					if (line.Trim().Length == 0) continue;
					var c = HospitalCsv.Cells(line, ',', out var unclosed);
					if (first)
					{
						first = false;
						if (c.Count != 5 || c[1].Trim() != "Drug_A" || c[3].Trim() != "Drug_B" || c[4].Trim() != "Level") return null;
						continue;
					}
					if (unclosed || c.Count != 5) { unread++; continue; }
					var (a, b) = HospitalDrugSafetyRules.Pair(c[1], c[3]);
					var level = c[4].Trim() switch { "Major" => HospitalInteractionSeverity.Major, "Moderate" => HospitalInteractionSeverity.Moderate, _ => null };
					if (level == null || a.Length < 3 || b.Length < 3 || a.Length > 100 || b.Length > 100 || a == b || a.Contains('(') || b.Contains('(')) { left++; continue; }
					if (!pairs.TryGetValue((a, b), out var had) || (had == HospitalInteractionSeverity.Moderate && level == HospitalInteractionSeverity.Major)) pairs[(a, b)] = level;
				}
				if (first) return null;   // an empty file
			}
			return pairs.Count == 0 ? null : new HospitalPairFile(pairs, left, unread);
		}
	}

	/// The outside list as one check reads it: the pairs among the medicines at hand, and which medicines it knows.
	public sealed class HospitalPairLookup
	{
		public static readonly HospitalPairLookup None = new(Array.Empty<string>(), Array.Empty<HospitalDrugPairReference>(), Array.Empty<HospitalDrugInteraction>());
		private readonly IReadOnlyCollection<string> _names;
		private readonly IReadOnlyCollection<HospitalDrugPairReference> _pairs;
		private readonly IReadOnlyCollection<HospitalDrugInteraction> _own;
		public HospitalPairLookup(IReadOnlyCollection<string> names, IReadOnlyCollection<HospitalDrugPairReference> pairs, IReadOnlyCollection<HospitalDrugInteraction> own) { _names = names; _pairs = pairs; _own = own; }

		public bool Knows(string text) => _names.Any(n => HospitalPairReferenceRules.Meets(text, n));

		/// The most serious pair of the list between two medicines; null when it has none, or when the hospital's own table
		/// speaks of the two (also through a pair the pharmacy switched off).
		public HospitalDrugPairReference? Between(string a, string b)
		{
			static bool Both(string x, string y, string p, string q, Func<string, string, bool> m) => (m(x, p) && m(y, q)) || (m(x, q) && m(y, p));
			if (_pairs.Count == 0 || _own.Any(o => Both(a, b, o.DrugA, o.DrugB, HospitalDrugSafetyRules.Mentions))) return null;
			return _pairs.Where(p => Both(a, b, p.DrugA, p.DrugB, HospitalPairReferenceRules.Meets))
				.OrderBy(p => p.Severity == HospitalInteractionSeverity.Major ? 0 : 1).ThenBy(p => p.DrugA).ThenBy(p => p.DrugB).FirstOrDefault();
		}

		private static readonly ConcurrentDictionary<int, (DateTime LoadedAt, string[] Names)> NamesOf = new();

		/// The names the loaded list holds, kept in memory until another load.
		public static async Task<string[]> NamesAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			try
			{
				var rows = db.Set<HospitalDrugPairReference>().AsNoTracking().Where(p => p.CompanyId == companyId);
				if (await rows.Select(p => (DateTime?)p.LoadedAt).FirstOrDefaultAsync(ct) is not DateTime at) return Array.Empty<string>();
				if (NamesOf.TryGetValue(companyId, out var had) && had.LoadedAt == at) return had.Names;
				var names = await rows.Select(p => p.DrugA).Union(rows.Select(p => p.DrugB)).ToArrayAsync(ct);
				NamesOf[companyId] = (at, names);
				return names;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<string>(); }
		}

		/// The lookup for these medicines (each as the checks read it, HospitalNamedDrug.Text).
		public static async Task<HospitalPairLookup> ForAsync(CrossDbContext db, int companyId, IEnumerable<string> texts, CancellationToken ct)
		{
			var list = texts.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
			var names = (await NamesAsync(db, companyId, ct)).Where(n => list.Any(t => HospitalPairReferenceRules.Meets(t, n))).ToList();
			if (names.Count == 0) return None;
			var pairs = names.Count < 2 || list.Count < 2 ? new() : await db.Set<HospitalDrugPairReference>().AsNoTracking()
				.Where(p => p.CompanyId == companyId && names.Contains(p.DrugA) && names.Contains(p.DrugB)).ToListAsync(ct);
			var own = pairs.Count == 0 ? new() : await db.Set<HospitalDrugInteraction>().AsNoTracking().Where(o => o.CompanyId == companyId).ToListAsync(ct);
			return new HospitalPairLookup(names, pairs, own);
		}
	}

	/// Loading and removing the two lists: whoever manages the hospital's setup, the gate of the screens they sit on.
	public sealed class HospitalReferenceListService
	{
		public const string AlreadyLoaded = "The full list is already loaded";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalReferenceListService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }
		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;

		/// How many reference codes are loaded; null when the table is not created.
		public async Task<int?> Icd10CountAsync(CancellationToken ct)
		{
			try { return await _db.Set<HospitalIcd10Reference>().CountAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return null; }
		}

		public async Task<HospitalResult> LoadIcd10Async(BusinessContext ctx, CancellationToken ct)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (await Icd10CountAsync(ct) is not int n) return HospitalResult.Fail(HospitalIcd10List.NoTable);
			if (n > 0) return HospitalResult.Fail(AlreadyLoaded);
			var rows = HospitalIcd10List.Shipped().Select(c => new HospitalIcd10Reference { Code = HospitalIcd10List.Dotted(c.Code), NameEn = c.Name }).ToList();
			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			await AddAllAsync(rows, ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(rows.Count);
		}

		/// Replaces the company's DDInter pairs with those of the files. The result's id is how many were loaded.
		public async Task<HospitalResult> LoadPairsAsync(BusinessContext ctx, IReadOnlyList<(long Length, Stream Content)> files, DateTime nowUtc, CancellationToken ct)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (files.Count == 0) return HospitalResult.FailAt("files", HospitalPairReferenceRules.ChooseFiles);
			if (files.Sum(f => f.Length) > HospitalPairReferenceRules.MaxBytes) return HospitalResult.FailAt("files", HospitalPairReferenceRules.TooLarge);
			var texts = new List<string>();
			foreach (var f in files) { using var rd = new StreamReader(f.Content, Encoding.UTF8, true); texts.Add(await rd.ReadToEndAsync(ct)); }
			if (HospitalPairReferenceRules.Parse(texts) is not { } read) return HospitalResult.FailAt("files", HospitalPairReferenceRules.NotDdinter);
			try
			{
				await using var tx = await _db.Database.BeginTransactionAsync(ct);
				await _db.Set<HospitalDrugPairReference>().Where(p => p.CompanyId == ctx.CompanyId).ExecuteDeleteAsync(ct);
				await AddAllAsync(read.Pairs.OrderBy(p => p.Key.A, StringComparer.Ordinal).ThenBy(p => p.Key.B, StringComparer.Ordinal).Select(p => new HospitalDrugPairReference
				{ CompanyId = ctx.CompanyId, DrugA = p.Key.A, DrugB = p.Key.B, Severity = p.Value, Source = HospitalPairReferenceRules.Source, LoadedAt = nowUtc }).ToList(), ct);
				await tx.CommitAsync(ct);
				return HospitalResult.Success(read.Pairs.Count);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(HospitalIcd10List.NoTable); }
		}

		public async Task<HospitalResult> RemovePairsAsync(BusinessContext ctx, CancellationToken ct)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			try { return HospitalResult.Success(await _db.Set<HospitalDrugPairReference>().Where(p => p.CompanyId == ctx.CompanyId).ExecuteDeleteAsync(ct)); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(HospitalIcd10List.NoTable); }
		}

		public async Task<HospitalPairReferenceState> PairsStateAsync(BusinessContext ctx, CancellationToken ct)
		{
			try
			{
				var by = await _db.Set<HospitalDrugPairReference>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId).GroupBy(p => p.Severity)
					.Select(g => new { g.Key, N = g.Count(), At = g.Max(p => p.LoadedAt) }).ToListAsync(ct);
				var drugs = await _db.Set<HospitalDrug>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId).ToListAsync(ct);
				var names = by.Count == 0 ? Array.Empty<string>() : await HospitalPairLookup.NamesAsync(_db, ctx.CompanyId, ct);
				int met = drugs.Count(d => names.Any(n => HospitalPairReferenceRules.Meets(HospitalDrugRules.MatchText(d.GenericNameEn ?? d.GenericName, d), n)));
				return new(true, by.FirstOrDefault(b => b.Key == HospitalInteractionSeverity.Major)?.N ?? 0, by.FirstOrDefault(b => b.Key == HospitalInteractionSeverity.Moderate)?.N ?? 0,
					by.Count == 0 ? null : by.Max(b => b.At), drugs.Count, met);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(false, 0, 0, null, 0, 0); }
		}

		/// Many rows in batches, none of them kept tracked.
		private async Task AddAllAsync<T>(List<T> rows, CancellationToken ct) where T : class
		{
			_db.ChangeTracker.Clear();
			var detect = _db.ChangeTracker.AutoDetectChangesEnabled;
			_db.ChangeTracker.AutoDetectChangesEnabled = false;
			try
			{
				foreach (var part in rows.Chunk(5000)) { _db.Set<T>().AddRange(part); await _db.SaveChangesAsync(ct); _db.ChangeTracker.Clear(); }
			}
			finally { _db.ChangeTracker.AutoDetectChangesEnabled = detect; }
		}
	}
}
