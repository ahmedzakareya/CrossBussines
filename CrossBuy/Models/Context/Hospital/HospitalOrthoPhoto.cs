using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	/// The standard orthodontic photo set: three of the face, three of the teeth closed, two of the arches from above/below.
	public static class HospitalOrthoPhotoView
	{
		public const string ExtraFrontal = "ExtraFrontal", ExtraSmile = "ExtraSmile", ExtraProfile = "ExtraProfile";
		public const string IntraFrontal = "IntraFrontal", IntraRight = "IntraRight", IntraLeft = "IntraLeft";
		public const string OcclusalUpper = "OcclusalUpper", OcclusalLower = "OcclusalLower";
		public static readonly IReadOnlyList<string> All = new[] { ExtraFrontal, ExtraSmile, ExtraProfile, IntraFrontal, IntraRight, IntraLeft, OcclusalUpper, OcclusalLower };
	}

	// ==========================================================================================
	// DENTAL PHASE 1 — ortho progress photos: the clinical photo set of an orthodontic case, taken at each stage. The bytes
	// live on the document platform as documents of the case (EntityRegistry.HospitalOrthoCase); this row says which photo
	// of the set it is, at which stage and on which day. CrossBuy/deploy/sql/hospital_dental_p1_ortho_photos.sql (SQL-102)
	// builds the table. Voided with a reason, never deleted (the platform keeps the document as the case's history).
	// ==========================================================================================
	public class HospitalOrthoPhoto
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int CaseId { get; set; }
		public long DocumentId { get; set; }
		public string View { get; set; } = HospitalOrthoPhotoView.ExtraFrontal;
		public string Stage { get; set; } = HospitalCephStage.Initial;
		public DateTime TakenOn { get; set; }
		public string FileName { get; set; } = "";
		public string ContentType { get; set; } = "";
		public int SizeBytes { get; set; }
		public string? Caption { get; set; }
		public DateTime CreatedAt { get; set; }
		public int CreatedByEmployeeId { get; set; }
		public DateTime? VoidedAt { get; set; }
		public int? VoidedByEmployeeId { get; set; }
		public string? VoidReason { get; set; }
	}

	public static class HospitalOrthoPhotoModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalOrthoPhoto>(e =>
			{
				e.ToTable("HospitalOrthoPhotos");   // no DbSet: it names its table
				e.Property(x => x.View).HasMaxLength(16).IsUnicode(false);
				e.Property(x => x.Stage).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.TakenOn).HasColumnType("date");
				e.Property(x => x.FileName).HasMaxLength(200);
				e.Property(x => x.ContentType).HasMaxLength(40).IsUnicode(false);
				e.Property(x => x.Caption).HasMaxLength(200);
				e.Property(x => x.VoidReason).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.CaseId, x.TakenOn });
			});
		}
	}
}
