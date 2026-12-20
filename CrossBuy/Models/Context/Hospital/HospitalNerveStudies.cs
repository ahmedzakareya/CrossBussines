using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL — NERVE FUNCTION TEST (Sudoscan; owner 2026-12-20: «اعمل السودو سكان»). A doctor requests the test; the
	// patient stands on the foot plates with the palms on the hand plates, and the device measures the electrochemical
	// skin conductance (ESC, in microsiemens) of each hand and each foot — the function of the small sweat-gland nerves,
	// the first to fail in diabetic neuropathy. The device's reading arrives over HL7 (an interface of kind NerveResults,
	// over HTTPS or MLLP) or is typed from its printout; the doctor confirms the four values and signs the report.
	// The means, the left–right asymmetry and the grade are worked out by the system, never typed.
	// CrossBuy/deploy/sql/hospital_nerve_function.sql builds the table.
	// ==========================================================================================
	public static class HospitalNerveStatus
	{
		public const string Requested = "Requested";
		public const string Reported = "Reported";
		public static readonly IReadOnlyList<string> All = new[] { Requested, Reported };
	}

	/// The grade of a mean conductance: no dysfunction, moderate or severe.
	public static class HospitalNerveGrade
	{
		public const string Normal = "Normal";
		public const string Moderate = "Moderate";
		public const string Severe = "Severe";
		public static readonly IReadOnlyList<string> All = new[] { Normal, Moderate, Severe };
	}

	public class HospitalNerveStudy
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string StudyNo { get; set; } = "";
		public int PatientId { get; set; }
		public string Indication { get; set; } = "";
		public string Status { get; set; } = HospitalNerveStatus.Requested;
		public DateTime RequestedAt { get; set; }
		public int? RequestedByEmployeeId { get; set; }
		/// Electrochemical skin conductance, µS.
		public decimal? HandLeft { get; set; }
		public decimal? HandRight { get; set; }
		public decimal? FootLeft { get; set; }
		public decimal? FootRight { get; set; }
		/// The device's cardiac autonomic neuropathy risk score, 0–100 (optional: not every model reports it).
		public int? CanRisk { get; set; }
		/// The worst grade of the hands and the feet, kept when the report is signed (what the doctor signed then).
		public string? Grade { get; set; }
		public string? Interpretation { get; set; }
		public DateTime? ReportedAt { get; set; }
		public int? ReportedByEmployeeId { get; set; }
		public string? DeviceName { get; set; }
		public string? DeviceInterpretation { get; set; }
		public DateTime? DeviceReadAt { get; set; }
	}

	public static class HospitalNerveModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalNerveStudy>(e =>
			{
				e.ToTable("HospitalNerveStudies");
				e.HasKey(x => x.ID);
				e.Property(x => x.StudyNo).HasMaxLength(20).IsRequired();
				e.Property(x => x.Indication).HasMaxLength(500).IsRequired();
				e.Property(x => x.Status).HasMaxLength(10).IsRequired().IsConcurrencyToken();
				e.Property(x => x.HandLeft).HasPrecision(5, 1);
				e.Property(x => x.HandRight).HasPrecision(5, 1);
				e.Property(x => x.FootLeft).HasPrecision(5, 1);
				e.Property(x => x.FootRight).HasPrecision(5, 1);
				e.Property(x => x.Grade).HasMaxLength(10);
				e.Property(x => x.Interpretation).HasMaxLength(2000);
				e.Property(x => x.DeviceName).HasMaxLength(60);
				e.Property(x => x.DeviceInterpretation).HasMaxLength(1000);
				e.HasIndex(x => new { x.CompanyId, x.StudyNo }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.Status });
				e.HasIndex(x => new { x.CompanyId, x.PatientId });
			});
		}
	}
}
