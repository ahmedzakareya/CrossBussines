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
		/// SQL-165 (p114): a machine's own start of an exam (DICOM MPPS) moves the order to Scanning, so the worklist no
		/// longer offers it to another room, and its end to Reporting. NULL/false: the step is only shown (the order is
		/// moved by the radiographer, as before).
		public bool? MppsStartsScan { get; set; }
		/// SQL-165 (p114): an exam the machine stopped returns the order it moved to waiting (Arrived). NULL/false: the
		/// order stays where it is and the reason is shown.
		public bool? MppsDiscontinuedReturns { get; set; }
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

	/// SQL-165 (p114): one exam as an imaging machine reported it (a DICOM Modality Performed Procedure Step): started
	/// (N-CREATE), then completed or stopped (N-SET). Unique in the company by its SOP Instance UID; on the order the
	/// machine named by accession. A message the order may not take is kept as Refused (a refused start) or in Refusal
	/// (a refused update), and shown on the order. Every query names CompanyId (no query filter on hospital tables).
	public class HospitalRadPerformedStep
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RadOrderId { get; set; }
		public string SopInstanceUid { get; set; } = "";
		/// The machine that reported it (its calling AE title); only it may update the step.
		public string CallingAe { get; set; } = "";
		public string State { get; set; } = HospitalRadMppsState.InProgress;
		public DateTime? StartedAt { get; set; }
		public DateTime? EndedAt { get; set; }
		public int? SeriesCount { get; set; }
		public int? ImageCount { get; set; }
		/// Why the machine stopped the exam (its coded reason and the code's meaning), when it said.
		public string? ReasonCode { get; set; }
		public string? ReasonText { get; set; }
		/// The last message refused for this step, or why the order was not moved; when.
		public string? Refusal { get; set; }
		public DateTime? RefusedAt { get; set; }
		/// Whether this step moved the order to Scanning (only such a step may return it to waiting).
		public bool MovedOrder { get; set; }
		public DateTime CreatedAt { get; set; }
		public DateTime UpdatedAt { get; set; }
	}

	public static class HospitalRadMppsState
	{
		public const string InProgress = "InProgress";
		public const string Completed = "Completed";
		public const string Discontinued = "Discontinued";
		public const string Refused = "Refused";
		public static readonly IReadOnlyList<string> All = new[] { InProgress, Completed, Discontinued, Refused };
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
			b.Entity<HospitalRadPerformedStep>(e =>
			{
				e.ToTable("HospitalRadPerformedSteps");   // no DbSet: it names its table
				e.Property(x => x.SopInstanceUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.CallingAe).HasMaxLength(16).IsRequired();
				e.Property(x => x.State).HasMaxLength(16).IsRequired();
				e.Property(x => x.ReasonCode).HasMaxLength(16);
				e.Property(x => x.ReasonText).HasMaxLength(64);
				e.Property(x => x.Refusal).HasMaxLength(200);
				e.HasIndex(x => new { x.CompanyId, x.SopInstanceUid }).IsUnique().HasDatabaseName("UX_HospitalRadPerformedSteps_Company_Sop");
				e.HasIndex(x => new { x.CompanyId, x.RadOrderId });
				// named explicitly: the key is the slice's, and no navigation is left for a convention to guess from
				e.HasOne<HospitalRadOrder>().WithMany().HasForeignKey(x => x.RadOrderId)
					.HasConstraintName("FK_HospitalRadPerformedSteps_Order").OnDelete(DeleteBehavior.Restrict);
			});
		}
	}
}
