using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL H71 — WARD OBSERVATIONS, NEWS2 AND NURSING RISK ASSESSMENTS (gap research 2026-11-09, phase 1 "patient
	// safety", owner: «موافق ابدا بالتطبيق» — "agreed, start building"). Every inpatient's vital signs as the National Early Warning Score 2
	// (Royal College of Physicians, 2017) reads them — respiration, SpO₂ on scale 1 or 2, air or oxygen, systolic
	// pressure, pulse, consciousness (ACVPU), temperature — plus pain. The score and its clinical risk are worked out on
	// save and kept with the row (what the nurse saw then), and a risk that calls for a response opens an urgent nursing
	// task. The falls risk (Morse Fall Scale) and the pressure-injury risk (Braden Scale) are scored from their items and
	// kept with them. The ICU keeps its own hourly flowsheet (H40); this is the ward's.
	// CrossBuy/deploy/sql/hospital_h71_observations.sql builds the tables.
	// ==========================================================================================
	public static class HospitalConsciousness
	{
		public const string Alert = "A";
		/// New confusion (scores like V, P and U).
		public const string Confused = "C";
		public const string Voice = "V";
		public const string Pain = "P";
		public const string Unresponsive = "U";
		public static readonly IReadOnlyList<string> All = new[] { Alert, Confused, Voice, Pain, Unresponsive };
	}

	public static class HospitalNews2Risk
	{
		public const string Low = "Low";
		/// A single parameter scoring 3 while the total is under 5.
		public const string LowSingle = "LowSingle";
		public const string Medium = "Medium";
		public const string High = "High";
		public static readonly IReadOnlyList<string> All = new[] { Low, LowSingle, Medium, High };
	}

	/// Which early warning scale a set was read on (SQL-144): NEWS2 for adults, Bedside PEWS for children under 16, MEOWS
	/// in pregnancy and the 42 days after it. A set kept before the slice has no scale and was read on NEWS2.
	public static class HospitalEwsScale
	{
		public const string News2 = "NEWS2";
		public const string Pews = "PEWS";
		public const string Meows = "MEOWS";
		public static readonly IReadOnlyList<string> All = new[] { News2, Pews, Meows };
	}

	/// PEWS: the child's work of breathing.
	public static class HospitalRespEffort
	{
		public const string Normal = "Normal";
		public const string Mild = "Mild";
		public const string Moderate = "Moderate";
		/// Severe increase, or any apnoea.
		public const string Severe = "Severe";
		public static readonly IReadOnlyList<string> All = new[] { Normal, Mild, Moderate, Severe };
	}

	/// PEWS: oxygen therapy — room air; any to under 4 L/min or under 50%; 4 L/min or 50% and above.
	public static class HospitalOxygenFlow
	{
		public const string None = "None";
		public const string Low = "Low";
		public const string High = "High";
		public static readonly IReadOnlyList<string> All = new[] { None, Low, High };
	}

	public static class HospitalRiskKind
	{
		public const string Morse = "Morse";
		public const string Braden = "Braden";
		public static readonly IReadOnlyList<string> All = new[] { Morse, Braden };
	}

	public class HospitalObservation
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// sg91: the admission the set belongs to; null for a set taken in the emergency department (ErVisitId).
		public int? AdmissionId { get; set; }
		/// sg91 (SQL slice hospital_er_observations.sql): the emergency visit the set belongs to. Exactly one of AdmissionId
		/// and ErVisitId is set (CK_HospitalObservations_Owner). A reader of the admission chart filters AdmissionId explicitly.
		public int? ErVisitId { get; set; }
		public int PatientId { get; set; }
		/// When the values were taken (UTC).
		public DateTime TakenAt { get; set; }
		public int? RespRate { get; set; }
		public int? SpO2 { get; set; }
		/// SpO₂ scale 2 (a target of 88–92%, hypercapnic respiratory failure) — chosen by a clinician.
		public bool SpO2Scale2 { get; set; }
		public bool OnOxygen { get; set; }
		public int? SystolicBp { get; set; }
		public int? DiastolicBp { get; set; }
		public int? HeartRate { get; set; }
		/// A, C, V, P or U.
		public string? Consciousness { get; set; }
		public decimal? TempC { get; set; }
		/// 0–10.
		public int? PainScore { get; set; }
		/// The NEWS2 total — null when a parameter was not taken (an incomplete set is not scored).
		public int? News2 { get; set; }
		public string? News2Risk { get; set; }
		/// SQL-144: the scale the set was read on (null: NEWS2, kept before the slice). For PEWS the total is in News2 and its
		/// risk in News2Risk; for MEOWS News2 stays empty and the red and yellow counts are kept, the trigger in News2Risk.
		public string? Scale { get; set; }
		public bool? CapRefillSlow { get; set; }
		public string? RespEffort { get; set; }
		public string? OxygenFlow { get; set; }
		public int? MeowsRed { get; set; }
		public int? MeowsYellow { get; set; }
		public string? Note { get; set; }
		public int? RecordedByEmployeeId { get; set; }
		public DateTime RecordedAt { get; set; }
	}

	public class HospitalRiskAssessment
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public string Kind { get; set; } = HospitalRiskKind.Morse;
		/// The item scores in the scale's order, comma-separated (Morse 6 items, Braden 6).
		public string Items { get; set; } = "";
		public int Score { get; set; }
		public string Level { get; set; } = "";
		public string? Note { get; set; }
		public DateTime AssessedAt { get; set; }
		public int? AssessedByEmployeeId { get; set; }
	}

	public static class HospitalObservationModel
	{
		public static void Configure(ModelBuilder b)
		{
			HospitalDeviceVitalModel.Configure(b);   // H201: the bedside monitors' readings, waiting for a nurse
			HospitalSurveillanceModel.Configure(b);   // H212: sepsis and VTE alerts the record raised by itself
			HospitalExternalConsultModel.Configure(b);   // SQL-116: external consultants, their grants, opinions and reads
			HospitalNerveModel.Configure(b);   // SQL-117: nerve function test (Sudoscan)
			HospitalConsultSessionModel.Configure(b);   // SQL-124: remote exam sessions on a consult grant
			HospitalTherapyReadingModel.Configure(b);   // SQL-137: infusion pumps and ventilators, read only
			HospitalDeviceAlarmModel.Configure(b);   // SQL-140: device alarms (IHE ACM)
			HospitalEwsModel.Configure(b);   // sg32: the early-warning response (kept alerts, the company's settings)
			HospitalPumpProgramModel.Configure(b);   // SQL-141: pump programmes both ways (IHE PIV)
			b.Entity<HospitalObservation>(e =>
			{
				e.ToTable("HospitalObservations");   // no DbSet: each names its table
				e.Property(x => x.Consciousness).HasMaxLength(1);
				e.Property(x => x.TempC).HasPrecision(4, 1);
				e.Property(x => x.News2Risk).HasMaxLength(10);
				e.Property(x => x.Scale).HasMaxLength(6);
				e.Property(x => x.RespEffort).HasMaxLength(10);
				e.Property(x => x.OxygenFlow).HasMaxLength(6);
				e.Property(x => x.Note).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.TakenAt });
				e.HasIndex(x => new { x.CompanyId, x.ErVisitId, x.TakenAt });   // sg91: an emergency visit's sets
			});
			b.Entity<HospitalRiskAssessment>(e =>
			{
				e.ToTable("HospitalRiskAssessments");
				e.Property(x => x.Kind).HasMaxLength(10);
				e.Property(x => x.Items).HasMaxLength(40);
				e.Property(x => x.Level).HasMaxLength(10);
				e.Property(x => x.Note).HasMaxLength(300);
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.Kind, x.AssessedAt });
			});
		}
	}
}
