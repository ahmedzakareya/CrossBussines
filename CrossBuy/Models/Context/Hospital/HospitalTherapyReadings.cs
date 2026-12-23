using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	public static class HospitalTherapyDeviceKind
	{
		public const string Pump = "Pump";
		public const string Ventilator = "Ventilator";
		public static readonly IReadOnlyList<string> All = new[] { Pump, Ventilator };
	}

	public static class HospitalTherapyReadingStatus
	{
		/// Placed on the patient and shown as the device sent it: never charted, never answered with an order.
		public const string Shown = "Shown";
		/// Never reached a patient: unreadable, no bed or patient, the bed's patient not the one named.
		public const string Refused = "Refused";
		/// The same device and control id again: kept, changes nothing.
		public const string Duplicate = "Duplicate";
		public static readonly IReadOnlyList<string> All = new[] { Shown, Refused, Duplicate };
	}

	// SQL-137 — what one infusion pump or one ventilator said it is doing (HL7 v2 ORU^R01, IEEE 11073 MDC codes), as
	// it came, with its fate. READ ONLY: nothing here is charted, and nothing is ever sent back to the device.
	public class HospitalTherapyReading
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Device { get; set; } = "";
		public string DeviceKind { get; set; } = HospitalTherapyDeviceKind.Pump;
		public string MessageId { get; set; } = "";
		public string? BedCode { get; set; }
		public string? Mrn { get; set; }
		public int? AdmissionId { get; set; }
		public int? PatientId { get; set; }
		public DateTime? TakenAt { get; set; }
		// an infusion pump
		public string? Drug { get; set; }
		public decimal? RateMlH { get; set; }
		public decimal? VolumeInfusedMl { get; set; }
		public decimal? VtbiMl { get; set; }
		public string? PumpState { get; set; }
		// a ventilator
		public string? VentMode { get; set; }
		public decimal? RespRate { get; set; }
		public decimal? TidalVolumeMl { get; set; }
		public decimal? PeepCmH2O { get; set; }
		public decimal? FiO2Pct { get; set; }
		public decimal? PeakCmH2O { get; set; }
		public string Status { get; set; } = HospitalTherapyReadingStatus.Shown;
		public string? Detail { get; set; }
		public string Raw { get; set; } = "";
		public DateTime ReceivedAt { get; set; }
		public int? ReceivedByEmployeeId { get; set; }
	}

	public static class HospitalTherapyReadingModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalTherapyReading>(e =>
			{
				e.ToTable("HospitalTherapyReadings");   // no DbSet: it names its table
				e.Property(x => x.Device).HasMaxLength(60);
				e.Property(x => x.DeviceKind).HasMaxLength(12);
				e.Property(x => x.MessageId).HasMaxLength(60);
				e.Property(x => x.BedCode).HasMaxLength(30);
				e.Property(x => x.Mrn).HasMaxLength(30);
				e.Property(x => x.Drug).HasMaxLength(100);
				e.Property(x => x.RateMlH).HasPrecision(7, 2);
				e.Property(x => x.VolumeInfusedMl).HasPrecision(8, 1);
				e.Property(x => x.VtbiMl).HasPrecision(8, 1);
				e.Property(x => x.PumpState).HasMaxLength(30);
				e.Property(x => x.VentMode).HasMaxLength(30);
				e.Property(x => x.RespRate).HasPrecision(5, 1);
				e.Property(x => x.TidalVolumeMl).HasPrecision(6, 0);
				e.Property(x => x.PeepCmH2O).HasPrecision(4, 1);
				e.Property(x => x.FiO2Pct).HasPrecision(5, 1);
				e.Property(x => x.PeakCmH2O).HasPrecision(4, 1);
				e.Property(x => x.Status).HasMaxLength(12);
				e.Property(x => x.Detail).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.Device, x.MessageId });
				e.HasIndex(x => new { x.CompanyId, x.PatientId, x.ReceivedAt });
			});
		}
	}
}
