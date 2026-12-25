using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	public static class HospitalInterfaceKind
	{
		/// An analyser or its middleware sends results (HL7 v2 ORU^R01) and gets the HL7 acknowledgement back.
		public const string LabResults = "LabResults";
		/// A modality worklist broker reads the scheduled imaging orders (HL7 v2 ORM^O01 each).
		public const string ImagingWorklist = "ImagingWorklist";
		/// H221: an ECG machine (or its management system) sends each study's measurements and reading (HL7 v2 ORU^R01).
		public const string CardioResults = "CardioResults";
		/// H248: another system reads the clinical record through the FHIR R4 API (Patient, Encounter, Observation, DiagnosticReport, AllergyIntolerance, MedicationRequest).
		public const string ClinicalRead = "ClinicalRead";
		/// SQL-117: a nerve function device (Sudoscan) sends each test's hand and foot conductances (HL7 v2 ORU^R01).
		public const string NerveResults = "NerveResults";
		/// SQL-121: a bedside monitor (or its central station) sends each set of vital signs (HL7 v2 ORU^R01); the set waits
		/// on Inpatient > Bedside monitors for a nurse to accept, as a pasted one does.
		public const string VitalSigns = "VitalSigns";
		/// SQL-137: an infusion pump or a ventilator (or its maker's gateway) says what it is doing (HL7 v2 ORU^R01, IEEE 11073
		/// MDC codes); READ ONLY: shown on Inpatient > Pumps and ventilators, never charted, nothing sent back to the device.
		public const string TherapyDevices = "TherapyDevices";
		public static readonly IReadOnlyList<string> All = new[] { LabResults, ImagingWorklist, CardioResults, ClinicalRead, NerveResults, VitalSigns, TherapyDevices };
	}

	// HOSPITAL H215 — a machine allowed to talk to the hospital without a person at a screen: its key (kept only as a
	// hash; shown once), what it may do, and the employee it acts for — every message is checked against that
	// person's rights, so a machine never has more than the one who answers for it.
	public class HospitalInterface
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string Kind { get; set; } = HospitalInterfaceKind.LabResults;
		public string KeyHash { get; set; } = "";
		public string KeyHint { get; set; } = "";
		public int ActsAsEmployeeId { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? LastUsedAt { get; set; }
		public int Uses { get; set; }
		/// SQL-126: a simulated device for demonstrations (HospitalDeviceSimulator); its messages are SIMULATED-... and logged as SIM.
		public bool IsSimulated { get; set; }
		/// SQL-172 (p122): an analyser asking for its orders is told the patient's name (NULL or true, the default) or not
		/// (false); the file number, sex and birth date always. A restricted file never sends a name.
		public bool? SendsPatientName { get; set; }
		/// SQL-173 (p123 B2): the step at which an order is sent to this interface's analyser unasked: NULL (never, the
		/// default), Collected or Received (HospitalOrderDownloadStep).
		public string? SendsOrdersOn { get; set; }
		/// SQL-173: the analyser's name (HospitalDeviceCodeMaps.Device): its codes are the ones sent.
		public string? AnalyserDevice { get; set; }
	}

	public static class HospitalOrderDownloadStep
	{
		public const string Collected = "Collected", Received = "Received";
		public static readonly IReadOnlyList<string> All = new[] { Collected, Received };
	}

	/// SQL-173 (p123 B2): an order waiting to be sent to one interface's analyser, kept until the analyser takes it.
	/// One waiting row per order and interface (UX_HospitalInterfaceOutbox_Waiting). No name or birth date here.
	public class HospitalInterfaceOutboxRow
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int InterfaceId { get; set; }
		public int LabOrderId { get; set; }
		public string AccessionNo { get; set; } = "";
		public DateTime CreatedAt { get; set; }
		public DateTime? SentAt { get; set; }
		public int Tries { get; set; }
		public string? LastError { get; set; }
	}

	/// Device linking (SQL-120): every message a results interface received, with the acknowledgement it got back, so the
	/// interface screen shows at once a device that went silent or keeps being refused. No message body is kept.
	public class HospitalInterfaceMessage
	{
		public long ID { get; set; }
		public int CompanyId { get; set; }
		public int InterfaceId { get; set; }
		public DateTime ReceivedAt { get; set; }
		public string Channel { get; set; } = HospitalInterfaceChannel.Https;
		public string Ack { get; set; } = "AA";
		public string? MessageId { get; set; }
		public string? Detail { get; set; }
	}

	public static class HospitalInterfaceChannel { public const string Https = "HTTPS", Mllp = "MLLP", Simulated = "SIM", Astm = "ASTM", Poct = "POCT", Dicom = "DICOM"; }   // SQL-126: SIM, a simulated device; SQL-130: ASTM, an analyser speaking ASTM; SQL-146: DICOM, a scanner's C-STORE

	/// SQL-120: the hours after which a silent interface is flagged (no row: never flagged, as before).
	public class HospitalInterfaceWatch
	{
		public int InterfaceId { get; set; }
		public int CompanyId { get; set; }
		public int QuietAfterHours { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalInterfaceModel
	{
		public static void Configure(ModelBuilder b)
		{
			HospitalOutboundModel.Configure(b);   // H247: outbound HL7 feeds and their messages
			b.Entity<HospitalInterface>(e =>
			{
				e.ToTable("HospitalInterfaces");
				e.Property(x => x.Code).HasMaxLength(30);
				e.Property(x => x.Name).HasMaxLength(100);
				e.Property(x => x.Kind).HasMaxLength(20);
				e.Property(x => x.KeyHash).HasMaxLength(64);
				e.Property(x => x.KeyHint).HasMaxLength(8);
				e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
				e.HasIndex(x => x.KeyHash).IsUnique();
				e.Property(x => x.SendsOrdersOn).HasMaxLength(12);    // SQL-173
				e.Property(x => x.AnalyserDevice).HasMaxLength(60);
			});
			b.Entity<HospitalInterfaceOutboxRow>(e =>
			{
				e.ToTable("HospitalInterfaceOutbox");   // SQL-173 (p123 B2); no DbSet: it names its table
				e.Property(x => x.AccessionNo).HasMaxLength(30);
				e.Property(x => x.LastError).HasMaxLength(200);
				e.HasIndex(x => new { x.CompanyId, x.InterfaceId, x.LabOrderId }).IsUnique().HasFilter("[SentAt] IS NULL");
				e.HasIndex(x => new { x.InterfaceId, x.SentAt, x.ID });
				e.HasIndex(x => new { x.CompanyId, x.LabOrderId });
				e.HasOne<HospitalInterface>().WithMany().HasForeignKey(x => x.InterfaceId).OnDelete(DeleteBehavior.Restrict);
				e.HasOne<HospitalLabOrder>().WithMany().HasForeignKey(x => x.LabOrderId).OnDelete(DeleteBehavior.Restrict);
			});
			b.Entity<HospitalInterfaceMessage>(e =>
			{
				e.ToTable("HospitalInterfaceMessages");
				e.Property(x => x.Channel).HasMaxLength(5);
				e.Property(x => x.Ack).HasMaxLength(2);
				e.Property(x => x.MessageId).HasMaxLength(60);
				e.Property(x => x.Detail).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.InterfaceId, x.ReceivedAt });
				e.HasOne<HospitalInterface>().WithMany().HasForeignKey(x => x.InterfaceId).OnDelete(DeleteBehavior.Restrict);
			});
			b.Entity<HospitalInterfaceWatch>(e =>
			{
				e.ToTable("HospitalInterfaceWatches");
				e.HasKey(x => x.InterfaceId);
				e.Property(x => x.InterfaceId).ValueGeneratedNever();
				e.HasOne<HospitalInterface>().WithMany().HasForeignKey(x => x.InterfaceId).OnDelete(DeleteBehavior.Restrict);
			});
		}
	}
}
