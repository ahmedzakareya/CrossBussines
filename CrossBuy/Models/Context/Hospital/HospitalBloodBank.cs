using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the blood bank (unit H41), as the approved prototype draws it (#/bloodbank): the units on the shelf per
	// blood group (low below the safety level), and the transfusion requests with their cross-match. A UNIT is one bag,
	// received by its number with its group, product and expiry; it is available, reserved for a request, issued, or
	// discarded. A REQUEST is the doctor's (patient, product, how many units); the laboratory cross-matches it and, when
	// compatible, the units are reserved — compatible by group, nearest expiry first — and then issued.
	// CrossBuy/deploy/sql/hospital_h41_blood_bank.sql.
	// ==========================================================================================

	public static class HospitalBloodProduct
	{
		public const string WholeBlood = "WholeBlood";
		public const string PackedCells = "PackedCells";
		public const string Plasma = "Plasma";
		public const string Platelets = "Platelets";
		public static readonly IReadOnlyList<string> All = new[] { WholeBlood, PackedCells, Plasma, Platelets };
	}

	public static class HospitalBloodUnitStatus
	{
		public const string Available = "Available";
		public const string Reserved = "Reserved";
		public const string Issued = "Issued";
		public const string Discarded = "Discarded";
		public static readonly IReadOnlyList<string> All = new[] { Available, Reserved, Issued, Discarded };
	}

	public static class HospitalTransfusionStatus
	{
		public const string Requested = "Requested";
		public const string CrossMatching = "CrossMatching";
		public const string Compatible = "Compatible";
		public const string Incompatible = "Incompatible";
		public const string Issued = "Issued";
		public const string Cancelled = "Cancelled";
		public static readonly IReadOnlyList<string> All = new[] { Requested, CrossMatching, Compatible, Incompatible, Issued, Cancelled };
	}

	/// SQL-125: the observations around each bag (BCSH, Administration of Blood Components): before the start,
	/// 15 minutes after it, after its end, and whenever a reaction is suspected.
	public static class HospitalTransfusionPhase
	{
		public const string Before = "Before";
		public const string Start15 = "Start15";
		public const string End = "End";
		public const string Reaction = "Reaction";
		public static readonly IReadOnlyList<string> All = new[] { Before, Start15, End, Reaction };
	}

	/// SQL-125: what the patient shows when a reaction is suspected (the guideline's list for patients to report), or other.
	public static class HospitalTransfusionSymptom
	{
		public const string Shivering = "Shivering";
		public const string Rash = "Rash";
		public const string Flushing = "Flushing";
		public const string Breathless = "Breathless";
		public const string SitePain = "SitePain";
		public const string LoinPain = "LoinPain";
		public const string Other = "Other";
		public static readonly IReadOnlyList<string> All = new[] { Shivering, Rash, Flushing, Breathless, SitePain, LoinPain, Other };
	}

	/// SQL-125: one set of observations for one bag — kept apart from the routine observations, as the guideline asks.
	public class HospitalTransfusionCheck
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int UnitId { get; set; }
		public int PatientId { get; set; }
		public string Phase { get; set; } = HospitalTransfusionPhase.Before;
		public int? Pulse { get; set; }
		public int? SystolicBp { get; set; }
		public int? DiastolicBp { get; set; }
		public decimal? TempC { get; set; }
		public int? RespRate { get; set; }
		/// the reaction's symptoms, comma-separated (HospitalTransfusionSymptom)
		public string? Symptoms { get; set; }
		public string? Note { get; set; }
		public DateTime TakenAt { get; set; }
		public int? TakenByEmployeeId { get; set; }
	}

	public class HospitalBloodUnit
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// The bag's number, as printed on it.
		public string UnitNo { get; set; } = "";
		public string BloodGroup { get; set; } = "";
		public string Product { get; set; } = HospitalBloodProduct.PackedCells;
		public DateTime ExpiresOn { get; set; }
		public string Status { get; set; } = HospitalBloodUnitStatus.Available;
		/// The request it is reserved for or was issued to.
		public int? RequestId { get; set; }
		public string? Note { get; set; }
		public DateTime ReceivedAt { get; set; }
		public int? ReceivedByEmployeeId { get; set; }
		public DateTime? IssuedAt { get; set; }
		public DateTime? DiscardedAt { get; set; }
		/// H207: when the transfusion was started at the bedside, and by whom — after the wristband and the bag were scanned.
		public DateTime? TransfusedAt { get; set; }
		public int? TransfusedByEmployeeId { get; set; }
		/// SQL-125: when the bag's transfusion ended, by whom, and whether it was stopped for a suspected reaction.
		public DateTime? TransfusionEndedAt { get; set; }
		public int? TransfusionEndedByEmployeeId { get; set; }
		public bool TransfusionStopped { get; set; }
	}

	public class HospitalTransfusionRequest
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		public string Product { get; set; } = HospitalBloodProduct.PackedCells;
		public int Units { get; set; }
		public string Status { get; set; } = HospitalTransfusionStatus.Requested;
		public string? Note { get; set; }
		/// Why the cross-match failed or the request was cancelled.
		public string? Reason { get; set; }
		public DateTime RequestedAt { get; set; }
		public int? RequestedByEmployeeId { get; set; }
		public DateTime? MatchedAt { get; set; }
		public int? MatchedByEmployeeId { get; set; }
		public DateTime? IssuedAt { get; set; }
		public int? IssuedByEmployeeId { get; set; }
		/// H51: the bill line the issue was charged as (null = not charged: no service named for the product).
		public int? BillLineId { get; set; }
	}

	/// H51: the catalogue service a blood product is charged as (one per company and product; the billing settings).
	public class HospitalBloodProductService
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Product { get; set; } = HospitalBloodProduct.PackedCells;
		public int ServiceId { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalBloodBankModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalBloodUnit>(e =>
			{
				e.ToTable("HospitalBloodUnits");   // no DbSet: each names its table
				e.Property(x => x.UnitNo).HasMaxLength(40);
				e.Property(x => x.BloodGroup).HasMaxLength(3);
				e.Property(x => x.Product).HasMaxLength(20);
				e.Property(x => x.Status).HasMaxLength(20);
				e.Property(x => x.Note).HasMaxLength(300);
				e.Property(x => x.ExpiresOn).HasColumnType("date");
				e.HasIndex(x => new { x.CompanyId, x.UnitNo }).IsUnique();
			});
			b.Entity<HospitalTransfusionRequest>(e =>
			{
				e.ToTable("HospitalTransfusionRequests");
				e.Property(x => x.Product).HasMaxLength(20);
				e.Property(x => x.Status).HasMaxLength(20);
				e.Property(x => x.Note).HasMaxLength(500);
				e.Property(x => x.Reason).HasMaxLength(300);
			});
			b.Entity<HospitalTransfusionCheck>(e =>
			{
				e.ToTable("HospitalTransfusionChecks");   // SQL-125 (hospital_transfusion_checks.sql)
				e.Property(x => x.Phase).HasMaxLength(12);
				e.Property(x => x.TempC).HasColumnType("decimal(4,1)");
				e.Property(x => x.Symptoms).HasMaxLength(120);
				e.Property(x => x.Note).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.UnitId });
			});
			b.Entity<HospitalBloodProductService>(e =>
			{
				e.ToTable("HospitalBloodProductServices");   // H51 (hospital_h51_blood_billing.sql)
				e.Property(x => x.Product).HasMaxLength(20);
				e.HasIndex(x => new { x.CompanyId, x.Product }).IsUnique();
			});
		}
	}
}
