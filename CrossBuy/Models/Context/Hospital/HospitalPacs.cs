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
		/// SQL-167 (p117): a patient's effective dose over DoseWindowDays (NULL: the last 12 months) above this many mSv is
		/// shown in red on the order. NULL: no alert.
		public decimal? DoseAlertMsv { get; set; }
		public int? DoseWindowDays { get; set; }
		/// SQL-170 (p120): the worklist tells the machine an explicitly female patient's pregnancy - Pregnancy Status
		/// (0010,21C0) and her Last Menstrual Date (0010,21D0) - so an ultrasound works the age out from our record and a
		/// CT or X-ray console shows «pregnant» at the machine. NULL/false: neither is sent (as before).
		public bool? WorklistSendsPregnancy { get; set; }
		/// SQL-171 (p121): the worklist tells the machine the patient's safety facts - her recorded contrast allergies
		/// (0010,2110), other severe allergies as Medical Alerts (0010,2000), and the weight (0010,1030) and height (0010,1020)
		/// of the latest vitals within WorklistVitalsDays (NULL: 30; 1-365). NULL/false: none of them is sent (as before).
		public bool? WorklistSendsSafety { get; set; }
		public int? WorklistVitalsDays { get; set; }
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

	/// SQL-166 (p115): one question an imaging machine asked (DICOM Storage Commitment, N-ACTION): «do you hold these
	/// pictures?». Unique per company, machine (calling AE) and its Transaction UID. The answer goes back to the machine
	/// later (N-EVENT-REPORT); State says whether it has been sent. Every query names CompanyId (no query filter on
	/// hospital tables).
	public class HospitalRadCommitRequest
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// The order the pictures are on: the one the machine's step names, else the one every kept picture is on.
		public int? RadOrderId { get; set; }
		public string CallingAe { get; set; } = "";
		public string TransactionUid { get; set; } = "";
		public int RequestedCount { get; set; }
		public int? CommittedCount { get; set; }
		public int? FailedCount { get; set; }
		public string State { get; set; } = HospitalRadCommitState.Queued;
		/// The tries to send the answer to the machine, and when the next is due (it is honoured after a restart).
		public int Attempts { get; set; }
		public DateTime? NextTryAt { get; set; }
		public DateTime? SentAt { get; set; }
		public string? Refusal { get; set; }
		public DateTime CreatedAt { get; set; }
		public DateTime UpdatedAt { get; set; }
	}

	/// SQL-166 (p115): one picture a machine asked about, its UIDs as asked, the picture they matched (NULL once that
	/// picture is removed: SET NULL, so a question never blocks removing a picture) and the answer.
	public class HospitalRadCommitItem
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RequestId { get; set; }
		public string SopClassUid { get; set; } = "";
		public string SopInstanceUid { get; set; } = "";
		public int? ImageId { get; set; }
		/// Committed or Failed; NULL until checked.
		public string? Result { get; set; }
		/// Why it was not committed (HospitalDicomCommitRules.Why): a short code, never shown to the machine as text.
		public string? FailReason { get; set; }
	}

	/// SQL-168 (p118): one OB-GYN report an ultrasound machine sent for an order (DICOM SR, TID 5000), kept in the File
	/// Manager (DocumentId, SizeBytes, Sha256). At most one report per order is Applied (a filtered unique key); one that
	/// was kept but not applied says why in Refusal. Every query names CompanyId (no query filter on hospital tables).
	public class HospitalRadMeasureReport
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RadOrderId { get; set; }
		public int PatientId { get; set; }
		public string CallingAe { get; set; } = "";
		public string SopInstanceUid { get; set; } = "";
		public long DocumentId { get; set; }
		public int SizeBytes { get; set; }
		public string Sha256 { get; set; } = "";
		public int? FetusCount { get; set; }
		public int MeasureCount { get; set; }
		public bool Applied { get; set; }
		/// the applied report this one replaced, by its SOP Instance UID (the machine named it as its predecessor)
		public string? ReplacesSop { get; set; }
		public string? Refusal { get; set; }
		public DateTime ReceivedAt { get; set; }
	}

	/// SQL-168 (p118): one measurement of one fetus in an applied report: unique per order, report, fetus and measure.
	/// The order and the report's SOP UID are the report's own (a composite key to it), so a row cannot drift from it.
	public class HospitalRadMeasurement
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int ReportId { get; set; }
		public int RadOrderId { get; set; }
		public string SopInstanceUid { get; set; } = "";
		/// the machine's Fetus ID, or "1" for a report of a single unnamed fetus
		public string Fetus { get; set; } = "";
		public string Measure { get; set; } = "";
		/// in mm for a length, g for the weight, days for the age (HospitalDicomMeasureRules.UnitOf)
		public decimal Value { get; set; }
	}

	public static class HospitalRadMeasure
	{
		public const string Bpd = "BPD", Hc = "HC", Ac = "AC", Fl = "FL", Crl = "CRL", Efw = "EFW", Ga = "GA";
		public static readonly IReadOnlyList<string> All = new[] { Bpd, Hc, Ac, Fl, Crl, Efw, Ga };
	}

	public static class HospitalRadCommitState
	{
		public const string Queued = "Queued";
		public const string Sent = "Sent";
		public const string Unreachable = "Unreachable";
		public const string Refused = "Refused";
		public static readonly IReadOnlyList<string> All = new[] { Queued, Sent, Unreachable, Refused };
	}

	public static class HospitalRadCommitResult
	{
		public const string Committed = "Committed";
		public const string Failed = "Failed";
		public static readonly IReadOnlyList<string> All = new[] { Committed, Failed };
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
				e.Property(x => x.DoseAlertMsv).HasPrecision(7, 2);   // SQL-167 (p117)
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
			// SQL-166 (p115): a machine's Storage Commitment questions and their pictures; every key named as the slice names it
			b.Entity<HospitalRadCommitRequest>(e =>
			{
				e.ToTable("HospitalRadCommitRequests");   // no DbSet: it names its table
				e.Property(x => x.CallingAe).HasMaxLength(16).IsRequired();
				e.Property(x => x.TransactionUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.State).HasMaxLength(16).IsRequired();
				e.Property(x => x.Refusal).HasMaxLength(200);
				e.HasIndex(x => new { x.CompanyId, x.CallingAe, x.TransactionUid }).IsUnique().HasDatabaseName("UX_HospitalRadCommitRequests_Company_Ae_Tx");
				e.HasIndex(x => new { x.CompanyId, x.State, x.NextTryAt }).HasDatabaseName("IX_HospitalRadCommitRequests_Company_State_Next");
				e.HasIndex(x => new { x.CompanyId, x.RadOrderId }).HasDatabaseName("IX_HospitalRadCommitRequests_CompanyId_RadOrderId");
				e.HasOne<HospitalRadOrder>().WithMany().HasForeignKey(x => x.RadOrderId)
					.HasConstraintName("FK_HospitalRadCommitRequests_Order").OnDelete(DeleteBehavior.Restrict);
			});
			b.Entity<HospitalRadCommitItem>(e =>
			{
				e.ToTable("HospitalRadCommitItems");   // no DbSet: it names its table
				e.Property(x => x.SopClassUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.SopInstanceUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.Result).HasMaxLength(16);
				e.Property(x => x.FailReason).HasMaxLength(16);
				e.HasIndex(x => new { x.RequestId, x.SopInstanceUid }).IsUnique().HasDatabaseName("UX_HospitalRadCommitItems_Request_Sop");
				e.HasIndex(x => x.ImageId).HasDatabaseName("IX_HospitalRadCommitItems_ImageId");
				e.HasOne<HospitalRadCommitRequest>().WithMany().HasForeignKey(x => x.RequestId)
					.HasConstraintName("FK_HospitalRadCommitItems_Request").OnDelete(DeleteBehavior.Cascade);
				e.HasOne<HospitalRadImage>().WithMany().HasForeignKey(x => x.ImageId)
					.HasConstraintName("FK_HospitalRadCommitItems_Image").OnDelete(DeleteBehavior.SetNull);
			});
			// SQL-168 (p118): an ultrasound machine's OB-GYN reports and their measurements; every key named as the slice names it
			b.Entity<HospitalRadMeasureReport>(e =>
			{
				e.ToTable("HospitalRadMeasureReports");   // no DbSet: it names its table
				e.Property(x => x.CallingAe).HasMaxLength(16).IsRequired();
				e.Property(x => x.SopInstanceUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.Sha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
				e.Property(x => x.ReplacesSop).HasMaxLength(64);
				e.Property(x => x.Refusal).HasMaxLength(200);
				e.HasAlternateKey(x => new { x.ID, x.RadOrderId, x.SopInstanceUid }).HasName("AK_HospitalRadMeasureReports_Id_Order_Sop");
				e.HasIndex(x => new { x.CompanyId, x.SopInstanceUid }).IsUnique().HasDatabaseName("UX_HospitalRadMeasureReports_Company_Sop");
				e.HasIndex(x => new { x.CompanyId, x.RadOrderId }).IsUnique().HasFilter("[Applied] = 1").HasDatabaseName("UX_HospitalRadMeasureReports_Order_Applied");
				e.HasIndex(x => new { x.CompanyId, x.RadOrderId, x.ReceivedAt }).HasDatabaseName("IX_HospitalRadMeasureReports_Company_Order");
				e.HasOne<HospitalRadOrder>().WithMany().HasForeignKey(x => x.RadOrderId)
					.HasConstraintName("FK_HospitalRadMeasureReports_Order").OnDelete(DeleteBehavior.Restrict);
			});
			b.Entity<HospitalRadMeasurement>(e =>
			{
				e.ToTable("HospitalRadMeasurements");   // no DbSet: it names its table
				e.Property(x => x.SopInstanceUid).HasMaxLength(64).IsRequired();
				e.Property(x => x.Fetus).HasMaxLength(16).IsRequired();
				e.Property(x => x.Measure).HasMaxLength(8).IsRequired();
				e.Property(x => x.Value).HasPrecision(9, 1);
				e.HasIndex(x => new { x.RadOrderId, x.SopInstanceUid, x.Fetus, x.Measure }).IsUnique().HasDatabaseName("UX_HospitalRadMeasurements_Order_Sop_Fetus_Measure");
				e.HasIndex(x => new { x.ReportId, x.RadOrderId, x.SopInstanceUid }).HasDatabaseName("IX_HospitalRadMeasurements_Report");
				e.HasOne<HospitalRadMeasureReport>().WithMany().HasForeignKey(x => new { x.ReportId, x.RadOrderId, x.SopInstanceUid })
					.HasPrincipalKey(r => new { r.ID, r.RadOrderId, r.SopInstanceUid })
					.HasConstraintName("FK_HospitalRadMeasurements_Report").OnDelete(DeleteBehavior.Cascade);
			});
		}
	}
}
