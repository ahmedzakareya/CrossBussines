using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg108 (SQL slice hospital_restore_drills) — THE RESTORE-DRILL LOG. A downtime plan is proven only when a
	// backup has actually been restored. Each drill records when it was done, the backup's own date, how long the restore
	// took, how much work the backup would have lost, and how it ended; its evidence (a screenshot, the restore log) is
	// filed through the File Manager on the drill (EntityRegistry.HospitalRestoreDrill). The downtime screen says how
	// long ago the last drill was, in red once the company's interval has passed. Rows are written once and never edited.
	// ==========================================================================================
	public static class HospitalRestoreDrillOutcome
	{
		public const string Passed = "Passed";     // restored, and the restored copy opened and read back
		public const string Partial = "Partial";   // restored, with something missing or slow: the note says what
		public const string Failed = "Failed";     // not restored: the note says why
		public static readonly string[] All = { Passed, Partial, Failed };
	}

	public class HospitalRestoreDrill
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public DateTime DrilledAt { get; set; }          // UTC: when the restore was tested
		public DateTime BackupTakenAt { get; set; }      // UTC: the restored backup's own time; never after DrilledAt
		public int RestoreMinutes { get; set; }          // how long the restore took, start to readable
		public int DataLossMinutes { get; set; }         // the work since the backup that a real failure would have lost
		public string Outcome { get; set; } = HospitalRestoreDrillOutcome.Passed;
		public string? Note { get; set; }                // required unless Passed
		public long? DocumentId { get; set; }            // the evidence on the File Manager; NULL only between the row's save and its upload
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
	}

	/// One row per company. No row = the default interval (HospitalRestoreDrillRules.DefaultIntervalDays).
	public class HospitalRestoreDrillSettings
	{
		public int CompanyId { get; set; }
		public int IntervalDays { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalRestoreDrillModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalRestoreDrill>(e =>
			{
				e.ToTable("HospitalRestoreDrills");   // no DbSet; the checks are the slice's
				e.Property(x => x.Outcome).HasMaxLength(10);
				e.Property(x => x.Note).HasMaxLength(1000);
				e.HasIndex(x => new { x.CompanyId, x.DrilledAt });
				e.HasIndex(x => x.DocumentId);   // the key to PlatformDocuments is the slice's
			});
			b.Entity<HospitalRestoreDrillSettings>(e =>
			{
				e.ToTable("HospitalRestoreDrillSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
		}
	}
}
