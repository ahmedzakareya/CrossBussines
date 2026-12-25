using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	/// <summary>
	/// SQL-162 (sg50a): the owner of a SNOMED CT map import's CSV on the document platform. The pharmacy's own permission
	/// (the map screen's gate) uploads, views and downloads it; nobody replaces or deletes it, because the file is the
	/// evidence of what was imported.
	/// </summary>
	public sealed class HospitalSnomedImportDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.HospitalSnomedImport;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.Set<HospitalSnomedImport>().AsNoTracking().Where(x => x.ID == entityId && entityId > 0 && x.Kind == HospitalSnomedImportKind.Pairs)   // SQL-164: a pairs' import only
				.Select(x => (int?)x.CompanyId).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForEntity(EntityRegistry.HospitalSnomedImport, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.Upload or DocumentAction.View or DocumentAction.Download => HospitalActions.Pharmacy,
			_ => "hospital-document-unsupported",   // replace, delete, manage: the imported file is evidence
		};
	}

	/// <summary>
	/// SQL-164 (sg53): the owner of a DIAGNOSIS CATALOGUE import's CSV (ICD-10 code, SNOMED CT concept). Same table as the
	/// pairs' imports, another kind, so another owner: a resolver's permission is per entity type, and this file is the
	/// hospital management's (the diagnosis codes screen's gate), never the pharmacy's. It finds its owner only on a "dx" row,
	/// as the pairs' owner only on a "pairs" row, so a file can never be opened under the other kind's permission.
	/// </summary>
	public sealed class HospitalSnomedDxImportDocumentOwnerResolver(CrossDbContext db) : IDocumentOwnerResolver
	{
		public string EntityType => EntityRegistry.HospitalSnomedDxImport;
		public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
			=> db.Set<HospitalSnomedImport>().AsNoTracking().Where(x => x.ID == entityId && entityId > 0 && x.Kind == HospitalSnomedImportKind.Dx)
				.Select(x => (int?)x.CompanyId).FirstOrDefaultAsync(cancellationToken);
		public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForEntity(EntityRegistry.HospitalSnomedDxImport, entityId);
		public string ModuleActionFor(DocumentAction action) => action switch
		{
			DocumentAction.Upload or DocumentAction.View or DocumentAction.Download => HospitalActions.Manage,
			_ => "hospital-document-unsupported",   // replace, delete, manage: the imported file is evidence
		};
	}

	/// <summary>
	/// SQL-159 — a SNOMED CT concept id as the hospital writes it (Primary 2026-12-25, §4). The database keeps the shape
	/// (digits only, 6 to 18, no leading 0); this keeps the rest, in the order a person checks a number they copied:
	///   · its partition (the two digits before the last) is 00 or 10 — a CONCEPT, not a description or relationship id
	///     copied from the browser by mistake (01/11, 02/12);
	///   · its last digit is the Verhoeff check digit of the others — a wrong or swapped digit is caught before it is saved.
	/// A refusal is written in red under the field that holds the code. The product ships no SNOMED code: the hospital
	/// enters its own, under its own licence.
	/// </summary>
	public static class HospitalSnomed
	{
		public const string BadShape = "A SNOMED CT code is the concept's number: 6 to 18 digits, not starting with 0";
		public const string NotConcept = "This SNOMED CT number is not a concept id (a description or relationship id?): copy the concept's own id";
		public const string BadCheck = "The SNOMED CT code's last digit does not check: a digit is wrong, or two are swapped";

		/// The code as typed, spaces and the like taken out; null when nothing was written.
		public static string? Clean(string? s)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			var t = new string(s.Where(c => !char.IsWhiteSpace(c) && c != '\u200f' && c != '\u200e').ToArray());
			return t.Length == 0 ? null : t;
		}

		/// Why the (cleaned) code is refused, or null when it is a well-formed concept id. Null is not checked here: an
		/// empty code is allowed wherever the code is optional.
		public static string? Refusal(string code)
		{
			if (code.Length < 6 || code.Length > 18 || code[0] == '0' || code.Any(c => c < '0' || c > '9')) return BadShape;
			var partition = code.Substring(code.Length - 3, 2);
			if (partition != "00" && partition != "10") return NotConcept;
			return Verhoeff(code) ? null : BadCheck;
		}

		public static bool IsConceptId(string? code) => Clean(code) is string c && Refusal(c) == null;

		// Verhoeff (dihedral group D5): the multiplication, the position permutation; a number with its check digit is valid
		// when the running product comes back to 0.
		private static readonly int[,] D =
		{
			{ 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 2, 3, 4, 0, 6, 7, 8, 9, 5 }, { 2, 3, 4, 0, 1, 7, 8, 9, 5, 6 }, { 3, 4, 0, 1, 2, 8, 9, 5, 6, 7 },
			{ 4, 0, 1, 2, 3, 9, 5, 6, 7, 8 }, { 5, 9, 8, 7, 6, 0, 4, 3, 2, 1 }, { 6, 5, 9, 8, 7, 1, 0, 4, 3, 2 }, { 7, 6, 5, 9, 8, 2, 1, 0, 4, 3 },
			{ 8, 7, 6, 5, 9, 3, 2, 1, 0, 4 }, { 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 },
		};
		private static readonly int[,] P =
		{
			{ 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 5, 7, 6, 2, 8, 3, 0, 9, 4 }, { 5, 8, 0, 3, 7, 9, 6, 1, 4, 2 }, { 8, 9, 1, 6, 0, 4, 3, 5, 2, 7 },
			{ 9, 4, 5, 3, 1, 2, 6, 8, 7, 0 }, { 4, 2, 8, 6, 5, 7, 3, 9, 0, 1 }, { 2, 7, 9, 3, 8, 0, 6, 4, 1, 5 }, { 7, 0, 4, 6, 9, 1, 3, 2, 5, 8 },
		};

		/// True when the digits end in their own Verhoeff check digit.
		public static bool Verhoeff(string digits)
		{
			int c = 0;
			for (int i = 0; i < digits.Length; i++) c = D[c, P[i % 8, digits[digits.Length - 1 - i] - '0']];
			return c == 0;
		}
	}

	/// <summary>
	/// SNOMED step 3 — what the allergy checks read for a code match: each patient's active allergies that carry a code
	/// (their own SnomedCode, else the code the hospital's map gives their allergen list item, so the desk's coded picks need
	/// no retyping), and the company's "falls under" pairs for the drugs being checked. Written is the allergy as the file
	/// prints it, reaction left off, so a hit found by words and by code is the same text and is shown once. A missing
	/// table or column (SQL-159 not applied) reads as no codes: a code only ever adds to the words match.
	/// </summary>
	public static class HospitalSnomedAllergyReader
	{
		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private static int _warned;
		public const string MissingSliceWarning = "SNOMED allergy codes are not readable (SQL {Number}): hospital_snomed_allergy.sql (SQL-159) is missing on this database; allergy checks run on words only";

		/// The fallback is safe only because the words still fire; it must not be silent: a missing slice on live shows in the
		/// log (once per process, not once per check).
		private static void WarnMissing(CrossDbContext db, Microsoft.Data.SqlClient.SqlException ex)
		{
			if (System.Threading.Interlocked.Exchange(ref _warned, 1) == 1) return;
			try
			{
				Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(db)
					?.CreateLogger("CrossBuy.Hospital.Snomed").LogWarning(ex, MissingSliceWarning, ex.Number);
			}
			catch (InvalidOperationException) { }
		}

		public static async Task<Dictionary<int, List<(string Written, string? Code)>>> ForPatientsAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> patientIds, CancellationToken ct)
		{
			var result = new Dictionary<int, List<(string, string?)>>();
			if (patientIds.Count == 0) return result;
			try
			{
				var rows = await db.Set<HospitalPatientAllergy>().AsNoTracking()
					.Where(a => a.CompanyId == companyId && patientIds.Contains(a.PatientId) && a.RemovedAt == null)
					.Select(a => new { a.PatientId, a.AllergenCode, a.Text, a.SnomedCode }).ToListAsync(ct);
				var listCodes = rows.Where(r => r.SnomedCode == null && r.AllergenCode != null).Select(r => r.AllergenCode!).Distinct().ToList();
				var map = listCodes.Count == 0 ? new Dictionary<string, string>() : await db.Set<HospitalSnomedAllergenCode>().AsNoTracking()
					.Where(m => m.CompanyId == companyId && listCodes.Contains(m.AllergenCode))
					.ToDictionaryAsync(m => m.AllergenCode, m => m.SnomedCode, ct);
				foreach (var r in rows)
				{
					var code = HospitalSnomed.Clean(r.SnomedCode) ?? (r.AllergenCode != null ? map.GetValueOrDefault(r.AllergenCode) : null);
					var written = HospitalAllergenCatalog.Line(new HospitalAllergyItem { Code = r.AllergenCode, Text = r.Text }).Trim();
					if (code == null || written.Length == 0) continue;
					if (!result.TryGetValue(r.PatientId, out var list)) result[r.PatientId] = list = new();
					list.Add((written, code));
				}
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { WarnMissing(db, ex); result.Clear(); }
			return result;
		}

		public static async Task<List<(string AllergenCode, string MemberCode)>> MembersAsync(CrossDbContext db, int companyId, IEnumerable<string?> substances, CancellationToken ct)
		{
			var codes = substances.Select(HospitalSnomed.Clean).Where(c => c != null).Select(c => c!).Distinct().ToList();
			if (codes.Count == 0) return new();
			try
			{
				return (await db.Set<HospitalSnomedAllergenMember>().AsNoTracking().Where(m => m.CompanyId == companyId && codes.Contains(m.MemberCode))
					.Select(m => new { m.AllergenCode, m.MemberCode }).ToListAsync(ct)).Select(m => (m.AllergenCode, m.MemberCode)).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { WarnMissing(db, ex); return new(); }
		}

		/// One patient, one drug: the allergies its substance meets by code that the words did not already find.
		public static async Task<IReadOnlyList<string>> CodeOnlyHitsAsync(CrossDbContext db, int companyId, int? patientId, string? substance, IReadOnlyList<string> wordHits, CancellationToken ct)
		{
			if (patientId is not int pid || HospitalSnomed.Clean(substance) == null) return Array.Empty<string>();
			var coded = (await ForPatientsAsync(db, companyId, new[] { pid }, ct)).GetValueOrDefault(pid);
			if (coded == null || coded.Count == 0) return Array.Empty<string>();
			var members = await MembersAsync(db, companyId, new[] { substance }, ct);
			return HospitalAllergyMatch.ByCodeOnly(wordHits, HospitalAllergyMatch.CodedHits(substance, coded, members));
		}
	}
}
