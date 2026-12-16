using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	public static class HospitalCephStage
	{
		public const string Initial = "Initial";
		public const string Progress = "Progress";
		public const string Final = "Final";
		public static readonly IReadOnlyList<string> All = new[] { Initial, Progress, Final };
	}

	// ==========================================================================================
	// DENTAL PHASE 1 — ortho ceph: a cephalometric tracing of an orthodontic case, drawn on a lateral ceph already
	// attached to an imaging order (HospitalRadImages; the bytes are never copied). Points holds the landmarks placed on
	// the picture ({"S":[x,y],…}, picture pixels); the angles are computed on every read by HospitalCephRules.
	// CrossBuy/deploy/sql/hospital_dental_p1_ortho_ceph.sql (SQL-101) builds the table. Voided with a reason, never deleted.
	// ==========================================================================================
	public class HospitalOrthoCeph
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int CaseId { get; set; }
		public int RadImageId { get; set; }
		public string Stage { get; set; } = HospitalCephStage.Initial;
		public DateTime TakenOn { get; set; }
		public string Points { get; set; } = "{}";
		public string? Note { get; set; }
		public DateTime CreatedAt { get; set; }
		public int CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
		public DateTime? VoidedAt { get; set; }
		public int? VoidedByEmployeeId { get; set; }
		public string? VoidReason { get; set; }
	}

	public static class HospitalOrthoCephModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalOrthoCeph>(e =>
			{
				e.ToTable("HospitalOrthoCephs");   // no DbSet: it names its table
				e.Property(x => x.Stage).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.TakenOn).HasColumnType("date");
				e.Property(x => x.Points).HasMaxLength(1000);
				e.Property(x => x.Note).HasMaxLength(500);
				e.Property(x => x.VoidReason).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.CaseId, x.TakenOn });
			});
		}
	}
}
