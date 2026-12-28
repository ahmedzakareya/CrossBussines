using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL D1 (SQL slice hospital_code_status) — THE CODE STATUS. Whether the patient is to be resuscitated, decided
	// by a doctor with the patient, the family, the patient's proxy or the care team, and shown wherever the patient is
	// cared for: the file's header, the ward board (which is also the medication chart) and the downtime paper.
	//
	//   · Each decision is a row written once. The patient's code status is the latest row; the rows before it are its
	//     history. A trigger refuses any change and any delete; a patient merge alone moves a row to the surviving file.
	//   · Never shown on the patient portal or the consultant portal.
	//   · Company isolation: an explicit CompanyId in every read AND the company filter at its two declaration sites in
	//     CompanyQueryFilters (PilotEntities and Apply).
	// ==========================================================================================
	public static class HospitalCodeStatusCode
	{
		public const string Full = "Full";          // every resuscitation measure
		public const string Dnr = "DNR";            // no cardiopulmonary resuscitation
		public const string Dni = "DNI";            // no intubation
		public const string DnrDni = "DNR_DNI";     // neither
		public const string Limited = "Limited";    // some measures, as the limits say
		public static readonly string[] All = { Full, Dnr, Dni, DnrDni, Limited };
	}

	/// Who the decision was made with.
	public static class HospitalCodeStatusDecidedWith
	{
		public const string Patient = "Patient";
		public const string Family = "Family";
		public const string Proxy = "Proxy";        // the patient's legal representative
		public const string Team = "Team";          // the care team, when nobody could be asked
		public static readonly string[] All = { Patient, Family, Proxy, Team };
	}

	public class HospitalCodeStatus
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		public string Status { get; set; } = HospitalCodeStatusCode.Full;
		/// what is and is not done; required for Limited, empty otherwise
		public string? Limits { get; set; }
		public string DecidedWith { get; set; } = HospitalCodeStatusDecidedWith.Patient;
		/// why it changed; required on every change, and on the first decision when the company asks for it
		public string? Reason { get; set; }
		public int SetByEmployeeId { get; set; }
		public DateTime SetAt { get; set; }            // UTC
	}

	/// One row per company. No row = the defaults (HospitalCodeStatusRules.Defaults).
	public class HospitalCodeStatusSettings
	{
		public int CompanyId { get; set; }
		/// the days after which a decision is due for review; 0 = never
		public int ReviewDays { get; set; }
		/// a patient with no decision shows "not recorded" (otherwise nothing is shown)
		public bool NotRecordedShows { get; set; } = true;
		/// the first decision needs a reason too (a change always does)
		public bool ReasonOnFirst { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalCodeStatusModel
	{
		public const string Trigger = "TR_HospitalCodeStatuses_WrittenOnce";

		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalCodeStatus>(e =>
			{
				// the slice's trigger refuses a change or a delete: EF must not use OUTPUT without INTO on this table
				e.ToTable("HospitalCodeStatuses", t => t.HasTrigger(Trigger));   // no DbSet; the checks are the slice's
				e.Property(x => x.Status).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.Limits).HasMaxLength(500);
				e.Property(x => x.DecidedWith).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.Reason).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.PatientId, x.SetAt });
				e.HasIndex(x => x.PatientId);
				e.HasIndex(x => x.SetByEmployeeId);
			});
			b.Entity<HospitalCodeStatusSettings>(e =>
			{
				e.ToTable("HospitalCodeStatusSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
		}
	}
}
