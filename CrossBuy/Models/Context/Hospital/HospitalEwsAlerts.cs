using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg32 — THE EARLY-WARNING RESPONSE. An early-warning alert (NEWS2, PEWS or MEOWS) puts an urgent task on the
	// ward board, as it always has. With the company's settings on, the alert is also KEPT: when it was raised, by when
	// someone must answer it, who answered and how, and who was told when nobody did. A steady climb that never crosses a
	// threshold raises its own alert (Kind Trend). An answer is a clinical act with a note — the nurse closing the task
	// with what was done, or a doctor recording a review — never the opening of a screen.
	// ==========================================================================================
	public static class HospitalEwsAlertKind
	{
		public const string Threshold = "Threshold";
		public const string Trend = "Trend";
		public static readonly IReadOnlyList<string> All = new[] { Threshold, Trend };
	}

	public static class HospitalEwsAnswerKind
	{
		public const string NurseResponse = "Nurse";
		public const string DoctorReview = "Doctor";
		public static readonly IReadOnlyList<string> All = new[] { NurseResponse, DoctorReview };
	}

	public class HospitalEwsAlert
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public int ObservationId { get; set; }
		public int? TaskId { get; set; }
		public string Scale { get; set; } = HospitalEwsScale.News2;
		public string Kind { get; set; } = HospitalEwsAlertKind.Threshold;
		public string? Risk { get; set; }
		/// A trend's lowest score in the window; a threshold alert's is null.
		public int? FromScore { get; set; }
		/// The score of the set that raised it (MEOWS: its yellow triggers).
		public int? ToScore { get; set; }
		public DateTime RaisedAt { get; set; }
		public DateTime ResponseDueAt { get; set; }
		public DateTime? AnsweredAt { get; set; }
		public int? AnsweredByEmployeeId { get; set; }
		public string? AnswerKind { get; set; }
		public string? AnswerNote { get; set; }
		public DateTime? EscalatedAt { get; set; }
		public int? EscalatedToEmployeeId { get; set; }
		public DateTime? OnCallAt { get; set; }
		public int? OnCallEmployeeId { get; set; }
	}

	/// One row per company. No row = both switches off = the hospital as it was before sg32.
	public class HospitalEwsSettings
	{
		public int CompanyId { get; set; }
		public bool TrackResponse { get; set; }
		public bool TrendOn { get; set; }
		public int TrendRise { get; set; } = 2;
		public int TrendHours { get; set; } = 12;
		public int MinutesHigh { get; set; } = 15;
		public int MinutesMedium { get; set; } = 30;
		public int MinutesLow { get; set; } = 60;
		public int MinutesTrend { get; set; } = 60;
		public int OnCallAfterMinutes { get; set; } = 15;
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// sg33 (SQL slice hospital_escalation_fallback) — one row per company, shared by both chains an unanswered call
	/// climbs (the device alarms and the early-warning response): when the patient has no attending doctor, whose
	/// on-call doctor is told instead. No row, or no department = nobody, and the screens show that in red.
	public class HospitalEscalationSettings
	{
		public int CompanyId { get; set; }
		public int? NoAttendingDepartmentId { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalEwsModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalEwsAlert>(e =>
			{
				e.ToTable("HospitalEwsAlerts");   // no DbSet: it names its table; the keys to admission, set and task are the slice's
				e.Property(x => x.Scale).HasMaxLength(8);
				e.Property(x => x.Kind).HasMaxLength(10);
				e.Property(x => x.Risk).HasMaxLength(12);
				e.Property(x => x.AnswerKind).HasMaxLength(8);
				e.Property(x => x.AnswerNote).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.Scale }).HasFilter("[AnsweredAt] IS NULL");
				e.HasIndex(x => new { x.CompanyId, x.ResponseDueAt }).HasFilter("[AnsweredAt] IS NULL");
				e.HasIndex(x => new { x.CompanyId, x.RaisedAt });
				e.HasIndex(x => x.TaskId).IsUnique().HasFilter("[TaskId] IS NOT NULL");
			});
			b.Entity<HospitalEwsSettings>(e =>
			{
				e.ToTable("HospitalEwsSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
			b.Entity<HospitalEscalationSettings>(e =>
			{
				e.ToTable("HospitalEscalationSettings");   // no DbSet; the key to the department is the slice's
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
		}
	}
}
