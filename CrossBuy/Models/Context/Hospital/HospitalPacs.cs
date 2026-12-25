using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// HOSPITAL H199 — the imaging archive (PACS) the company's machines send their pictures to. One row per company:
	// the address of its web viewer (a template naming the study by its accession number) and the name the order
	// messages are addressed to. Empty = not connected (the order screen says so).
	public class HospitalPacsSettings
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string? ViewerUrl { get; set; }
		public string? ReceivingApp { get; set; }
		/// p103: the repeat window in days (1-365) - an earlier study of the order's own kind this close before it is
		/// pointed out on the order. NULL: 30.
		public int? PriorRepeatDays { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// p103: an earlier study brought from the archive. It belongs to the patient, once (its pictures' SOP Instance UIDs
	/// are unique in the company), and shows on every imaging order of that patient; RadOrderId is the order it was
	/// asked from. The worker moves it Requested -> Retrieving -> Done or Failed; the store port counts what it filed.
	public class HospitalRadPriorStudy
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		public int RadOrderId { get; set; }
		public string StudyUid { get; set; } = "";
		public string? Accession { get; set; }
		public DateTime? StudyDate { get; set; }
		public string? Modalities { get; set; }
		public string? Description { get; set; }
		/// What the archive said it would send (its C-MOVE counts), when it said.
		public int? Expected { get; set; }
		/// Pictures the store port filed for this study.
		public int Received { get; set; }
		/// Pictures the archive reported it could not send.
		public int FailedCount { get; set; }
		public string Status { get; set; } = HospitalRadPriorStatus.Requested;
		public string? Error { get; set; }
		public DateTime RequestedAt { get; set; }
		public int? RequestedByEmployeeId { get; set; }
		public DateTime? StartedAt { get; set; }
		public DateTime? FinishedAt { get; set; }
		/// SQL-161 (p109): the tries made again after the archive could not be reached, and when the next one is due
		/// (null: no try waiting). A study asked for again from the card starts from 0.
		public byte Attempts { get; set; }
		public DateTime? NextTryAt { get; set; }
	}

	public static class HospitalRadPriorStatus
	{
		public const string Requested = "Requested";
		public const string Retrieving = "Retrieving";
		public const string Done = "Done";
		public const string Failed = "Failed";
		public static readonly IReadOnlyList<string> All = new[] { Requested, Retrieving, Done, Failed };
	}

	public static class HospitalPacsModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalPacsSettings>(e =>
			{
				e.ToTable("HospitalPacsSettings");   // no DbSet: it names its table
				e.Property(x => x.ViewerUrl).HasMaxLength(500);
				e.Property(x => x.ReceivingApp).HasMaxLength(60);
				e.HasIndex(x => x.CompanyId).IsUnique();
			});
			b.Entity<HospitalRadPriorStudy>(e =>
			{
				e.ToTable("HospitalRadPriorStudies");   // no DbSet: it names its table
				e.Property(x => x.StudyUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.Accession).HasMaxLength(64);
				e.Property(x => x.StudyDate).HasColumnType("date");
				e.Property(x => x.Modalities).HasMaxLength(64);
				e.Property(x => x.Description).HasMaxLength(200);
				e.Property(x => x.Status).HasMaxLength(16).IsRequired();
				e.Property(x => x.Error).HasMaxLength(200);
				e.HasAlternateKey(x => new { x.CompanyId, x.ID }).HasName("UQ_HospitalRadPriorStudies_Company_ID");
				e.HasIndex(x => new { x.CompanyId, x.StudyUid }).IsUnique().HasDatabaseName("UX_HospitalRadPriorStudies_Company_Study");
				e.HasIndex(x => new { x.CompanyId, x.Status });
				e.HasIndex(x => new { x.CompanyId, x.PatientId });
			});
		}
	}
}
