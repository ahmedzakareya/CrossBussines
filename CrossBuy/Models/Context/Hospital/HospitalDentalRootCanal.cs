using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// Dental phase 1d — the endodontic (root canal) record of a tooth: one treatment across its visits, the canals it
	// found with their working lengths and master files, and how it was filled. deploy/sql/hospital_dental_p1d_root_canal_records.sql
	// ==========================================================================================

	/// The pulp's diagnosis (American Association of Endodontists terms).
	public static class HospitalRootCanalPulp
	{
		public const string Normal = "Normal", Reversible = "ReversiblePulpitis", SymptomaticIrreversible = "SymptomaticIrreversible",
			AsymptomaticIrreversible = "AsymptomaticIrreversible", Necrosis = "Necrosis", PreviouslyTreated = "PreviouslyTreated", PreviouslyInitiated = "PreviouslyInitiated";
		public static readonly IReadOnlyList<string> All = new[] { Normal, Reversible, SymptomaticIrreversible, AsymptomaticIrreversible, Necrosis, PreviouslyTreated, PreviouslyInitiated };
	}

	/// The tissues round the root's tip (AAE terms).
	public static class HospitalRootCanalPeriapical
	{
		public const string Normal = "Normal", Symptomatic = "SymptomaticApicalPeriodontitis", Asymptomatic = "AsymptomaticApicalPeriodontitis",
			ChronicAbscess = "ChronicApicalAbscess", AcuteAbscess = "AcuteApicalAbscess", CondensingOsteitis = "CondensingOsteitis";
		public static readonly IReadOnlyList<string> All = new[] { Normal, Symptomatic, Asymptomatic, ChronicAbscess, AcuteAbscess, CondensingOsteitis };
	}

	public static class HospitalRootCanalStatus
	{
		public const string Open = "Open", Obturated = "Obturated", Abandoned = "Abandoned";
	}

	/// How the canals were filled.
	public static class HospitalRootCanalObturation
	{
		public const string Lateral = "LateralCondensation", WarmVertical = "WarmVertical", SingleCone = "SingleCone", CarrierBased = "CarrierBased", ContinuousWave = "ContinuousWave";
		public static readonly IReadOnlyList<string> All = new[] { Lateral, WarmVertical, SingleCone, CarrierBased, ContinuousWave };
	}

	/// How a working length was found.
	public static class HospitalRootCanalLengthBy
	{
		public const string ApexLocator = "ApexLocator", Radiograph = "Radiograph", Both = "Both";
		public static readonly IReadOnlyList<string> All = new[] { ApexLocator, Radiograph, Both };
	}

	/// The canals a tooth can have: mesio-buccal (and its second), disto-buccal, palatal, mesial, mesio-lingual, distal,
	/// disto-lingual, buccal, lingual, and C for a single (central) canal.
	public static class HospitalRootCanalNames
	{
		public static readonly IReadOnlyList<string> All = new[] { "MB", "MB2", "DB", "P", "M", "ML", "D", "DL", "B", "L", "C" };
		/// ISO master apical file sizes and tapers (taper in hundredths: 6 = .06).
		public static readonly IReadOnlyList<int> FileSizes = new[] { 6, 8, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 70, 80, 90, 100, 110, 120, 130, 140 };
		public static readonly IReadOnlyList<int> Tapers = new[] { 2, 4, 6, 8, 10 };
	}

	public class HospitalRootCanalRecord
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		public int Tooth { get; set; }
		public int? PlanLineId { get; set; }
		public int? PractitionerId { get; set; }
		public string PulpDiagnosis { get; set; } = HospitalRootCanalPulp.Necrosis;
		public string PeriapicalDiagnosis { get; set; } = HospitalRootCanalPeriapical.Normal;
		public string Status { get; set; } = HospitalRootCanalStatus.Open;
		public string? ObturationMethod { get; set; }
		public string? Sealer { get; set; }
		public DateTime? ObturatedAt { get; set; }
		public string? ClosedReason { get; set; }
		public string? Note { get; set; }
		public DateTime OpenedAt { get; set; }
		public int OpenedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public class HospitalRootCanalLine
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RecordId { get; set; }
		public string Canal { get; set; } = "C";
		public decimal? WorkingLength { get; set; }
		public string? ReferencePoint { get; set; }
		public string? LengthBy { get; set; }
		public int? FileSize { get; set; }
		public int? Taper { get; set; }
		public bool Obturated { get; set; }
		public DateTime RecordedAt { get; set; }
		public int RecordedByEmployeeId { get; set; }
	}

	/// No navigation between a treatment and its canals, on purpose: the database's key is composite
	/// (CompanyId, RecordId) -> (CompanyId, ID), so a canal is always of its treatment's company. A navigation on RecordId
	/// alone would make EF model a one-column key to the primary key that knows nothing of CompanyId; add one only with
	/// HasPrincipalKey(x => new { x.CompanyId, x.ID }) and HasForeignKey(x => new { x.CompanyId, x.RecordId }) together.
	public static class HospitalRootCanalModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalRootCanalRecord>(e =>
			{
				e.ToTable("HospitalDentalEndoRecords");
				e.Property(x => x.Tooth).HasColumnType("tinyint").HasConversion<byte>();
				e.Property(x => x.PulpDiagnosis).HasMaxLength(30).IsUnicode(false);
				e.Property(x => x.PeriapicalDiagnosis).HasMaxLength(40).IsUnicode(false);
				e.Property(x => x.Status).HasMaxLength(12).IsUnicode(false);
				e.Property(x => x.ObturationMethod).HasMaxLength(24).IsUnicode(false);
				e.Property(x => x.Sealer).HasMaxLength(60);
				e.Property(x => x.ClosedReason).HasMaxLength(300);
				e.Property(x => x.Note).HasMaxLength(1000);
				e.HasIndex(x => new { x.CompanyId, x.PatientId, x.Tooth });
			});
			b.Entity<HospitalRootCanalLine>(e =>
			{
				e.ToTable("HospitalDentalEndoCanals");
				e.Property(x => x.Canal).HasMaxLength(4).IsUnicode(false);
				e.Property(x => x.WorkingLength).HasPrecision(4, 1);
				e.Property(x => x.ReferencePoint).HasMaxLength(30);
				e.Property(x => x.LengthBy).HasMaxLength(12).IsUnicode(false);
				e.Property(x => x.FileSize).HasColumnType("smallint").HasConversion<short?>();
				e.Property(x => x.Taper).HasColumnType("tinyint").HasConversion<byte?>();
				e.HasIndex(x => new { x.RecordId, x.Canal }).IsUnique();
			});
		}
	}
}
