using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the pictures of an imaging order (unit H31): the radiographer (or the radiologist) attaches the
	// exam's images to the order, until its report is signed. They show on the order, in the dentist's chart (its
	// "X-rays & photos" tab) and, once the order is released to the portal (H27), to the patient.
	//
	// The bytes are NOT under wwwroot: they live in the platform's private document storage (IDocumentStorage,
	// App_Data/documents), named by an opaque StorageKey that never leaves the server. Every read goes through an
	// endpoint that asks first — `read` for staff; for a patient, their own (or family) order, released.
	// CrossBuy/deploy/sql/hospital_h31_rad_images.sql builds the table.
	// ==========================================================================================

	public class HospitalRadImage
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RadOrderId { get; set; }
		/// H31's own storage key (32 hex), for a picture attached before H35; null once it is on the platform.
		public string? StorageKey { get; set; }
		/// H35: the central document platform's document holding this picture (on the HospitalRadOrder record).
		public long? DocumentId { get; set; }
		public string FileName { get; set; } = "";
		public string ContentType { get; set; } = "image/jpeg";
		public int SizeBytes { get; set; }
		public string? Caption { get; set; }
		public DateTime UploadedAt { get; set; }
		public int? UploadedByEmployeeId { get; set; }
		/// GAP-1b: a DICOM file's place in its study, read from its header when attached (null for a picture).
		/// hospital_gap01b_rad_images_series.sql adds them.
		public string? DicomSeriesUid { get; set; }
		public string? DicomSeries { get; set; }
		public string? DicomModality { get; set; }
		public int? DicomInstance { get; set; }
		/// p103: set on a picture of an earlier study brought from the archive (HospitalRadPriorStudies); NULL for the
		/// order's own pictures - the only ones the portal, the dental chart and a remote consultation ever read.
		public int? PriorStudyId { get; set; }
		/// SQL-146: the DICOM file's SOP Instance UID, so the same picture sent twice (a scanner resends; a device posts again)
		/// is filed once; unique per company where present (a filtered index: writers need QUOTED_IDENTIFIER ON, as EF sets).
		public string? DicomSopInstanceUid { get; set; }
		/// SQL-166 (p115): lowercase hex SHA-256 of exactly the bytes handed to the File Manager when the picture was filed
		/// (computed from that same buffer, never from a second read). A machine's Storage Commitment is answered «kept»
		/// only when the stored bytes still hash to it. NULL for pictures filed before SQL-166 (checked by their header).
		public string? Sha256 { get; set; }
	}

	public static class HospitalRadImagesModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalRadImage>(e =>
			{
				e.ToTable("HospitalRadImages");   // no DbSet: it names its table
				e.Property(x => x.StorageKey).HasMaxLength(32);
				e.Property(x => x.FileName).HasMaxLength(200);
				e.Property(x => x.ContentType).HasMaxLength(60);
				e.Property(x => x.Caption).HasMaxLength(200);
				e.Property(x => x.DicomSeriesUid).HasMaxLength(64);
				e.Property(x => x.DicomSeries).HasMaxLength(120);
				e.Property(x => x.DicomModality).HasMaxLength(16);
				e.Property(x => x.DicomSopInstanceUid).HasMaxLength(64);
				e.Property(x => x.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false);   // SQL-166: char(64)
				e.HasIndex(x => new { x.CompanyId, x.RadOrderId });
				e.HasIndex(x => new { x.CompanyId, x.DicomSopInstanceUid }).IsUnique().HasFilter("[DicomSopInstanceUid] IS NOT NULL").HasDatabaseName("UX_HospitalRadImages_Company_Sop");
				// p103: named explicitly - PriorStudyId is not <Principal>Id, and the key is the company's own (CompanyId, ID)
				e.HasOne<HospitalRadPriorStudy>().WithMany().HasForeignKey(x => new { x.CompanyId, x.PriorStudyId }).HasPrincipalKey(p => new { p.CompanyId, p.ID })
					.HasConstraintName("FK_HospitalRadImages_PriorStudy").OnDelete(DeleteBehavior.Restrict);
			});
		}
	}
}
