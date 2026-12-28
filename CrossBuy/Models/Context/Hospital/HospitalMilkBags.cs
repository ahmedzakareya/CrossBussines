using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg115 (SQL slice hospital_milk_bags) — EXPRESSED BREAST MILK, LABELLED AND SCANNED AT THE COT. A mother's
	// milk is registered as a bag for her own baby (the birth links them: donor milk is not supported yet), with when it
	// was expressed, its volume and how it is kept. Its use-by follows how it is kept (the company's hours, never fixed in
	// code): in the fridge from expression; frozen from expression; thawed from the moment of thawing, and a thawed bag is
	// never frozen again. At the feed the nurse scans the baby's band and the bag's label (HospitalBedsideScans, kind
	// HumanMilk): another mother's bag, a bag past its use-by, a frozen bag, or one already fed or discarded is refused.
	// A feed without the scan needs a written reason, kept in the scan log with the nurse and the time.
	// ==========================================================================================
	public static class HospitalMilkStorage
	{
		public const string Fridge = "Fridge";
		public const string Frozen = "Frozen";
		public const string Thawed = "Thawed";
		public static readonly string[] All = { Fridge, Frozen, Thawed };
		/// What a bag may be registered as: fresh in the fridge, or frozen straight away.
		public static readonly string[] AtRegistration = { Fridge, Frozen };
	}

	public static class HospitalMilkBagStatus
	{
		public const string Stored = "Stored";         // kept, not yet fed
		public const string Fed = "Fed";               // fed to the baby (what was left in it is not kept)
		public const string Discarded = "Discarded";   // thrown away, with the reason
		public static readonly string[] All = { Stored, Fed, Discarded };
	}

	public class HospitalMilkBag
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// The label's number (EBM-000001): printed as text and as the QR the cot scan reads.
		public string BagNo { get; set; } = "";
		public int MotherPatientId { get; set; }
		public int BabyPatientId { get; set; }
		/// The birth that links this mother and baby: a bag is registered only for a mother's own baby.
		public int BirthId { get; set; }
		public DateTime ExpressedAt { get; set; }      // UTC
		public int VolumeMl { get; set; }
		public string Storage { get; set; } = HospitalMilkStorage.Fridge;
		public DateTime? FrozenAt { get; set; }        // UTC
		public DateTime? ThawedAt { get; set; }        // UTC
		/// UTC; set at each change of storage from the company's hours (HospitalMilkRules.UseBy).
		public DateTime UseBy { get; set; }
		public string Status { get; set; } = HospitalMilkBagStatus.Stored;
		public DateTime? FedAt { get; set; }
		public int? FedMl { get; set; }
		public int? FedByEmployeeId { get; set; }
		public DateTime? DiscardedAt { get; set; }
		public string? DiscardReason { get; set; }
		public int? DiscardedByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
	}

	/// One row per company. No row = the defaults (HospitalMilkRules.Default*).
	public class HospitalMilkSettings
	{
		public int CompanyId { get; set; }
		public int FridgeHours { get; set; }
		public int FreezerDays { get; set; }
		public int ThawedHours { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalMilkModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalMilkBag>(e =>
			{
				e.ToTable("HospitalMilkBags");   // no DbSet; the checks are the slice's
				e.Property(x => x.BagNo).HasMaxLength(20);
				e.Property(x => x.Storage).HasMaxLength(10);
				e.Property(x => x.Status).HasMaxLength(10);
				e.Property(x => x.DiscardReason).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.BagNo }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.BabyPatientId, x.Status });
				e.HasIndex(x => x.MotherPatientId);
				e.HasIndex(x => x.BirthId);
			});
			b.Entity<HospitalMilkSettings>(e =>
			{
				e.ToTable("HospitalMilkSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
		}
	}
}
