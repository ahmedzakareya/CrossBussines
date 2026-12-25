using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// SQL-159 — SNOMED CT for allergies (Primary 2026-12-25, §4). The hospital's own map, entered under ITS OWN SNOMED
	// licence: the product ships no SNOMED term, code or map (IsTest marks a test row, shown as such). Per company, like
	// HospitalConcepts: each hospital's licence and edition differ. Neither table carries PatientId.
	//   · HospitalSnomedAllergenCode   — an allergen list item (HospitalAllergenCatalog code, e.g. DRUG-PEN) -> its concept id,
	//                                    so a coded pick at the desk carries the code with no retyping;
	//   · HospitalSnomedAllergenMember — a substance (MemberCode) falls under an allergen (AllergenCode): penicillin ->
	//                                    amoxicillin. A code never falls under itself.
	// CrossBuy/deploy/sql/hospital_snomed_allergy.sql builds both tables.
	// ==========================================================================================
	public class HospitalSnomedAllergenCode
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string AllergenCode { get; set; } = "";
		public string SnomedCode { get; set; } = "";
		public bool IsTest { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public class HospitalSnomedAllergenMember
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string AllergenCode { get; set; } = "";
		public string MemberCode { get; set; } = "";
		public string? Term { get; set; }
		public bool IsTest { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// <summary>
	/// SQL-162 (sg50a) — one CSV file a pharmacist uploaded to fill the map above. The file lives on the document platform
	/// (the File Manager), owned by this row (EntityRegistry.HospitalSnomedImport); the row keeps who imported what, when,
	/// and the preview's counts. DocumentId is filled in the same request that inserts the row; an import applies once
	/// (AppliedAt set only where it is still null). CrossBuy/deploy/sql/hospital_snomed_import.sql builds the table.
	/// </summary>
	public class HospitalSnomedImport
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// SQL-164: what the file feeds: the allergen pairs ("pairs") or the diagnosis catalogue's concepts ("dx").
		public string Kind { get; set; } = HospitalSnomedImportKind.Pairs;
		public long? DocumentId { get; set; }
		public string FileName { get; set; } = "";
		public int Lines { get; set; }
		public int Added { get; set; }
		public int Changed { get; set; }
		public int Unchanged { get; set; }
		public int Refused { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? AppliedAt { get; set; }
		public int? AppliedByEmployeeId { get; set; }
	}

	/// SQL-164: the two kinds of SNOMED CT import, each with its own file owner (entity type) and permission.
	public static class HospitalSnomedImportKind
	{
		public const string Pairs = "pairs";   // the allergen "falls under" pairs (pharmacy)
		public const string Dx = "dx";         // the ICD-10 diagnosis catalogue's concepts (hospital management)
		public static readonly IReadOnlyList<string> All = new[] { Pairs, Dx };
	}

	public static class HospitalSnomedAllergyModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalSnomedAllergenCode>(e =>
			{
				e.ToTable("HospitalSnomedAllergenCodes");   // no DbSet: it names its table
				e.Property(x => x.AllergenCode).HasMaxLength(20);
				e.Property(x => x.SnomedCode).HasMaxLength(18).IsUnicode(false);
				e.HasIndex(x => new { x.CompanyId, x.AllergenCode }).IsUnique();
			});
			b.Entity<HospitalSnomedAllergenMember>(e =>
			{
				e.ToTable("HospitalSnomedAllergenMembers");   // no DbSet: it names its table
				e.Property(x => x.AllergenCode).HasMaxLength(18).IsUnicode(false);
				e.Property(x => x.MemberCode).HasMaxLength(18).IsUnicode(false);
				e.Property(x => x.Term).HasMaxLength(200);
				e.HasIndex(x => new { x.CompanyId, x.AllergenCode, x.MemberCode }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.MemberCode });
			});
			b.Entity<HospitalSnomedImport>(e =>
			{
				e.ToTable("HospitalSnomedImports");   // SQL-162; no DbSet: it names its table
				e.Property(x => x.FileName).HasMaxLength(200);
				e.Property(x => x.Kind).HasMaxLength(10).IsUnicode(false);   // SQL-164
				e.HasIndex(x => new { x.CompanyId, x.CreatedAt });
				e.HasIndex(x => x.DocumentId);
			});
		}
	}
}
