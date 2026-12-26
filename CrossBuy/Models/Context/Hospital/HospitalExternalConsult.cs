using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL — EXTERNAL CONSULTANTS (owner 2026-12-20: «دكتور في المانيا يقرا كل القراءات من الكويت»). A doctor
	// outside the hospital — another country, another institution — reads named patients' records for a limited time,
	// once the patient's (or guardian's) consent is written down, and sends an opinion that the treating doctor accepts
	// or declines. The whole hospital: wards, clinics and dental. Nothing is copied abroad: the consultant reads through
	// the consultant portal (/ConsultPortal, the portal cookie). Whether a consultation is paid and the default fee are
	// a company setting (owner: «دي باعداد»); a consultant may carry their own fee; the grant keeps the fee of its day.
	// CrossBuy/deploy/sql/hospital_external_consult.sql (SQL-116) builds the tables.
	// ==========================================================================================
	public static class HospitalConsultOpinionStatus
	{
		public const string Pending = "Pending";
		public const string Accepted = "Accepted";
		public const string Declined = "Declined";
		public static readonly IReadOnlyList<string> All = new[] { Pending, Accepted, Declined };
	}

	/// Who gave the consent: the patient or the person who may speak for them.
	public static class HospitalConsentRelation
	{
		public const string Self = "self";
		public const string Parent = "parent";
		public const string Guardian = "guardian";
		public const string Spouse = "spouse";
		public const string Child = "child";
		public static readonly IReadOnlyList<string> All = new[] { Self, Parent, Guardian, Spouse, Child };
	}

	/// One external doctor known to a hospital. UserId is their portal sign-in (null until one is made).
	public class HospitalConsultant
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string? UserId { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public string? Specialty { get; set; }
		public string? Institution { get; set; }
		public string? Country { get; set; }
		public string? LicenseNo { get; set; }
		public string? Email { get; set; }
		public string? Phone { get; set; }
		/// Their own fee per consultation; null = the hospital's default.
		public decimal? Fee { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
	}

	/// One patient opened to one consultant, for a question, between two times, on a recorded consent.
	public class HospitalConsultGrant
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int ConsultantId { get; set; }
		public int PatientId { get; set; }
		public string Question { get; set; } = "";
		public DateTime ValidFrom { get; set; }
		public DateTime ValidTo { get; set; }
		public string ConsentBy { get; set; } = "";
		public string ConsentRelation { get; set; } = HospitalConsentRelation.Self;
		public DateTime ConsentAt { get; set; }
		public int ConsentRecordedByEmployeeId { get; set; }
		public int RequestedByEmployeeId { get; set; }
		/// The fee of the day the patient was shared (null = consultations are not paid).
		public decimal? Fee { get; set; }
		public DateTime? RevokedAt { get; set; }
		public int? RevokedByEmployeeId { get; set; }
		public string? RevokeReason { get; set; }
		public DateTime CreatedAt { get; set; }
	}

	public class HospitalConsultOpinion
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int GrantId { get; set; }
		public string Body { get; set; } = "";
		public DateTime CreatedAt { get; set; }
		public string Status { get; set; } = HospitalConsultOpinionStatus.Pending;
		public int? DecidedByEmployeeId { get; set; }
		public DateTime? DecidedAt { get; set; }
		public string? DecisionNote { get; set; }
	}

	public class HospitalConsultSetting
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public bool Paid { get; set; }
		public decimal DefaultFee { get; set; }
		public int MaxDays { get; set; } = 14;
		/// SQL-182: a remote exam with no activity for this many minutes ends by itself (5 to 1440).
		public int IdleMinutes { get; set; } = HospitalConsultSessionIdle.DefaultMinutes;
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// Every time the consultant opened the shared record.
	public class HospitalConsultRead
	{
		public long ID { get; set; }
		public int CompanyId { get; set; }
		public int GrantId { get; set; }
		public DateTime At { get; set; }
		public string? Ip { get; set; }
	}

	public static class HospitalExternalConsultModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalConsultant>(e =>
			{
				e.ToTable("HospitalConsultants");
				e.Property(x => x.UserId).HasMaxLength(450);
				e.Property(x => x.Name).HasMaxLength(200);
				e.Property(x => x.NameEn).HasMaxLength(200);
				e.Property(x => x.Specialty).HasMaxLength(200);
				e.Property(x => x.Institution).HasMaxLength(200);
				e.Property(x => x.Country).HasMaxLength(100);
				e.Property(x => x.LicenseNo).HasMaxLength(100);
				e.Property(x => x.Email).HasMaxLength(200);
				e.Property(x => x.Phone).HasMaxLength(40);
				e.Property(x => x.Fee).HasPrecision(18, 3);
			});
			b.Entity<HospitalConsultGrant>(e =>
			{
				e.ToTable("HospitalConsultGrants");
				e.Property(x => x.Question).HasMaxLength(1000);
				e.Property(x => x.ConsentBy).HasMaxLength(200);
				e.Property(x => x.ConsentRelation).HasMaxLength(50);
				e.Property(x => x.Fee).HasPrecision(18, 3);
				e.Property(x => x.RevokeReason).HasMaxLength(400);
			});
			b.Entity<HospitalConsultOpinion>(e =>
			{
				e.ToTable("HospitalConsultOpinions");
				e.Property(x => x.Body).HasMaxLength(4000);
				e.Property(x => x.Status).HasMaxLength(20);
				e.Property(x => x.DecisionNote).HasMaxLength(400);
			});
			b.Entity<HospitalConsultSetting>(e =>
			{
				e.ToTable("HospitalConsultSettings");
				e.Property(x => x.DefaultFee).HasPrecision(18, 3);
			});
			b.Entity<HospitalConsultRead>(e =>
			{
				e.ToTable("HospitalConsultReads");
				e.Property(x => x.Ip).HasMaxLength(45);
			});
		}
	}
}
