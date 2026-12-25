using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL H55 — the DISCHARGE SUMMARY of a stay (the prototype's "medical records: discharge summary, medical
	// reports"). One per admission. The stay's facts are READ, never stored twice: the patient, the dates, the ward and
	// bed, the reason for admission, the operations done during the stay. The doctor writes what only a doctor can:
	// the final diagnosis, the course in hospital, the condition at discharge, the medicines to take home and the
	// follow-up. A signed summary is final. It prints only through Report Studio (Hospital.DischargeSummary).
	// CrossBuy/deploy/sql/hospital_h55_discharge_summary.sql builds the table.
	// ==========================================================================================
	public static class HospitalDischargeCondition
	{
		public const string Improved = "Improved";
		public const string Stable = "Stable";
		public const string Unchanged = "Unchanged";
		public const string Referred = "Referred";
		public const string AgainstAdvice = "AgainstAdvice";
		public const string Deceased = "Deceased";
		public static readonly IReadOnlyList<string> All = new[] { Improved, Stable, Unchanged, Referred, AgainstAdvice, Deceased };
	}

	public static class HospitalDischargeSummaryStatus
	{
		public const string Draft = "Draft";
		public const string Signed = "Signed";
	}

	public class HospitalDischargeSummary
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public string? FinalDiagnosis { get; set; }
		public string? Course { get; set; }
		public string? Procedures { get; set; }
		public string? Condition { get; set; }
		public string? Medications { get; set; }
		public string? Instructions { get; set; }
		public DateTime? FollowUpOn { get; set; }
		public string? FollowUpWith { get; set; }
		public string Status { get; set; } = HospitalDischargeSummaryStatus.Draft;
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
		public DateTime? SignedAt { get; set; }
		public int? SignedByEmployeeId { get; set; }
	}

	/// SQL-152: one coded diagnosis of a summary - the principal first (at most one), then the secondary codes in order;
	/// the code's names as they were when chosen from the catalogue (a later catalogue change never rewrites a stay).
	/// Keyed by SummaryId and AdmissionId, named for their columns: no navigation, so no EF key convention applies.
	/// A signed summary's codes are final (HospitalDischargeService refuses the change).
	public class HospitalDischargeDiagnosis
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int SummaryId { get; set; }
		public int AdmissionId { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public bool IsPrincipal { get; set; }
		public int SortOrder { get; set; }
		/// SQL-163: the SNOMED CT concept the catalogue gave the code when it was chosen.
		public string? SnomedCode { get; set; }
	}

	public static class HospitalDischargeSummaryModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalDischargeSummary>(e =>
			{
				e.ToTable("HospitalDischargeSummaries");   // no DbSet: it names its table
				e.Property(x => x.FinalDiagnosis).HasMaxLength(1000);
				e.Property(x => x.Course).HasMaxLength(4000);
				e.Property(x => x.Procedures).HasMaxLength(2000);
				e.Property(x => x.Condition).HasMaxLength(20);
				e.Property(x => x.Medications).HasMaxLength(2000);
				e.Property(x => x.Instructions).HasMaxLength(2000);
				e.Property(x => x.FollowUpOn).HasColumnType("date");
				e.Property(x => x.FollowUpWith).HasMaxLength(200);
				e.Property(x => x.Status).HasMaxLength(10);
				e.HasIndex(x => x.AdmissionId).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.PatientId });
			});
			b.Entity<HospitalDischargeDiagnosis>(e =>
			{
				e.ToTable("HospitalDischargeDiagnoses");   // SQL-152; no DbSet: it names its table
				e.Property(x => x.SummaryId).HasColumnName("SummaryId");
				e.Property(x => x.AdmissionId).HasColumnName("AdmissionId");
				e.Property(x => x.Code).HasMaxLength(20).IsRequired();
				e.Property(x => x.Name).HasMaxLength(300).IsRequired();
				e.Property(x => x.NameEn).HasMaxLength(300).IsRequired();
				e.Property(x => x.SnomedCode).HasMaxLength(18).IsUnicode(false);   // SQL-163
				e.HasIndex(x => new { x.SummaryId, x.Code }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId });
			});
		}
	}
}
