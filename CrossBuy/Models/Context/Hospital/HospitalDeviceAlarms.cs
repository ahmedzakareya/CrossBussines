using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	public static class HospitalDeviceAlarmStatus
	{
		/// The device still reports the alarm.
		public const string Active = "Active";
		/// The device reported its end (the patient recovered, the lead was put back) — acknowledged or not.
		public const string Ended = "Ended";
		/// Never reached a patient: unreadable, no bed or patient, the bed's patient not the one named.
		public const string Refused = "Refused";
		public static readonly IReadOnlyList<string> All = new[] { Active, Ended, Refused };
	}

	/// IHE ACM priorities (OBX-8: PH, PM, PL; PN, "no priority", is read as Low).
	public static class HospitalAlarmPriority
	{
		public const string High = "High";
		public const string Medium = "Medium";
		public const string Low = "Low";
		public static readonly IReadOnlyList<string> All = new[] { High, Medium, Low };
	}

	/// IHE ACM alert types (OBX-8: SP physiological, ST technical).
	public static class HospitalAlarmKind
	{
		/// The patient: a value across its limit, an arrhythmia, apnoea.
		public const string Patient = "Patient";
		/// The device: a lead or a probe off, a low battery.
		public const string Technical = "Technical";
		public static readonly IReadOnlyList<string> All = new[] { Patient, Technical };
	}

	// SQL-140 — one alarm a bedside monitor raised (HL7 v2 ORU^R40, IHE PCD-04), placed on the patient by bed and file
	// number, shown on the ward's nursing station until a nurse acknowledges it; one not acknowledged in time is sent to the
	// patient's attending doctor, then to the department's on-call doctor.
	public class HospitalDeviceAlarm
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Device { get; set; } = "";
		/// The device's own id for this alarm (OBR-3), the same in its start and its end; the control id when none is sent.
		public string AlertId { get; set; } = "";
		/// The control id (MSH-10) of the message that raised it.
		public string MessageId { get; set; } = "";
		public string? BedCode { get; set; }
		public string? Mrn { get; set; }
		public int? AdmissionId { get; set; }
		public int? PatientId { get; set; }
		/// The ward of the bed the patient is in when the alarm came: whose nursing station shows it.
		public int? WardId { get; set; }
		/// The event as the device names it (MDC_EVT_…), and its text when it sends one.
		public string Event { get; set; } = "";
		public string? EventText { get; set; }
		/// The measurement the alarm is about (HR, SPO2, RR, BP, TEMP) and its value then, when the device sends them.
		public string? Parameter { get; set; }
		public decimal? Value { get; set; }
		public string? Unit { get; set; }
		public string Priority { get; set; } = HospitalAlarmPriority.Medium;
		public string Kind { get; set; } = HospitalAlarmKind.Patient;
		public string Status { get; set; } = HospitalDeviceAlarmStatus.Active;
		public string? Detail { get; set; }
		public string Raw { get; set; } = "";
		/// When the device says the alarm started; the time it came when it does not say.
		public DateTime? StartedAt { get; set; }
		public DateTime ReceivedAt { get; set; }
		public int? ReceivedByEmployeeId { get; set; }
		public DateTime? EndedAt { get; set; }
		public DateTime? AcknowledgedAt { get; set; }
		public int? AcknowledgedByEmployeeId { get; set; }
		public string? AckNote { get; set; }
		/// Sent to the patient's attending doctor (stamped only when someone was told).
		public DateTime? EscalatedAt { get; set; }
		public int? EscalatedToEmployeeId { get; set; }
		/// Sent to the department's on-call doctor (stamped only when someone was told).
		public DateTime? OnCallAt { get; set; }
		public int? OnCallEmployeeId { get; set; }
	}

	/// The company's alarm settings (SQL-142): whether alarms nobody acknowledged are sent up the line by the background
	/// service as well as by the screens that read them. No row means the default: on.
	public class HospitalDeviceAlarmSettings
	{
		public int CompanyId { get; set; }
		public bool BackgroundEscalation { get; set; } = true;
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalDeviceAlarmModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalDeviceAlarm>(e =>
			{
				e.ToTable("HospitalDeviceAlarms");   // no DbSet: it names its table
				e.Property(x => x.Device).HasMaxLength(60);
				e.Property(x => x.AlertId).HasMaxLength(60);
				e.Property(x => x.MessageId).HasMaxLength(60);
				e.Property(x => x.BedCode).HasMaxLength(30);
				e.Property(x => x.Mrn).HasMaxLength(30);
				e.Property(x => x.Event).HasMaxLength(60);
				e.Property(x => x.EventText).HasMaxLength(100);
				e.Property(x => x.Parameter).HasMaxLength(10);
				e.Property(x => x.Value).HasPrecision(9, 2);
				e.Property(x => x.Unit).HasMaxLength(20);
				e.Property(x => x.Priority).HasMaxLength(8);
				e.Property(x => x.Kind).HasMaxLength(10);
				e.Property(x => x.Status).HasMaxLength(10);
				e.Property(x => x.Detail).HasMaxLength(500);
				e.Property(x => x.AckNote).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.Device, x.AlertId });
				e.HasIndex(x => new { x.CompanyId, x.Status, x.WardId });
				e.HasIndex(x => new { x.CompanyId, x.ReceivedAt });
			});
			b.Entity<HospitalDeviceAlarmSettings>(e =>
			{
				e.ToTable("HospitalDeviceAlarmSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
		}
	}
}
