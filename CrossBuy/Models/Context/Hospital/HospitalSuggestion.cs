using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	/// SQL-201 (local-AI plan, phase 1): a company's suggestions in the visit. No row = off; a manager turns them on.
	public class HospitalSuggestionSettings
	{
		public int CompanyId { get; set; }
		public bool IsOn { get; set; }
		public bool OrderSetsOn { get; set; } = true;
		public bool CareGapsOn { get; set; } = true;
		/// SQL-202: the local model's diagnosis codes - off until measured on signed visits and turned on.
		public bool ModelOn { get; set; }
		/// SQL-203: the approved clinical rules as a source; the most suggestions a visit shows at once; and the share of
		/// rejections (percent of the decisions) at which a rule is marked for review on the measuring screen.
		public bool RulesOn { get; set; }
		public int MaxOpen { get; set; } = 5;
		public int ReviewRejectPct { get; set; } = 50;
		/// SQL-204: the model's tests and imaging, and the hospital's own history (its fewest visits, and the share of them
		/// that ordered the test).
		public bool ModelOrdersOn { get; set; }
		public bool HistoryOn { get; set; }
		public int HistoryMinVisits { get; set; } = 30;
		public int HistorySharePct { get; set; } = 50;
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// SQL-201: one suggestion decided in a visit - what it was, its source and reason, accepted or rejected and why.
	/// Decided once per visit (UX_HospitalSuggestionDecisions_Once).
	public class HospitalSuggestionDecision
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EncounterId { get; set; }
		public string Source { get; set; } = "";
		public int RefId { get; set; }
		public string Label { get; set; } = "";
		public string Reason { get; set; } = "";
		public string Decision { get; set; } = "";
		public string? RejectReason { get; set; }
		public string? RejectNote { get; set; }
		/// SQL-202: a model suggestion's words from the note, and the weights that chose it.
		public string? Evidence { get; set; }
		public string? ModelVersion { get; set; }
		/// SQL-203: the clinical rule behind a rule's suggestion, and its approved version.
		public string? RuleCode { get; set; }
		public string? RuleVersion { get; set; }
		public DateTime DecidedAt { get; set; }
		public int DecidedByEmployeeId { get; set; }
	}

	/// SQL-202: one signed visit in a measuring run of the model's diagnosis codes (the doctor's codes hidden from it).
	public class HospitalSuggestionEvaluation
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RunNo { get; set; }
		public int EncounterId { get; set; }
		/// SQL-204: what was measured - the diagnosis codes, or the tests and imaging.
		public string Kind { get; set; } = "Diagnosis";
		public string ModelVersion { get; set; } = "";
		public int Picks { get; set; }
		public bool ExactHit { get; set; }
		public bool CategoryHit { get; set; }
		public int OffPicks { get; set; }
		public DateTime EvaluatedAt { get; set; }
		public int EvaluatedByEmployeeId { get; set; }
	}

	/// SQL-203: a clinic whose visits show no suggestions (no row = the clinic follows the hospital).
	public class HospitalSuggestionClinicOff
	{
		public int CompanyId { get; set; }
		public int DepartmentId { get; set; }
		public DateTime OffAt { get; set; }
		public int? OffByEmployeeId { get; set; }
	}

	/// SQL-203: one suggestion offered in a visit, at its first showing. For measuring only - what a doctor leaves
	/// undecided is counted from here and is never shown in the patient's file.
	public class HospitalSuggestionShown
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EncounterId { get; set; }
		public string Source { get; set; } = "";
		public int RefId { get; set; }
		public string? RuleCode { get; set; }
		public string? RuleVersion { get; set; }
		public string? ModelVersion { get; set; }
		public DateTime ShownAt { get; set; }
		public int ShownToEmployeeId { get; set; }
	}

	public static class HospitalSuggestionModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalSuggestionSettings>(e =>
			{
				e.ToTable("HospitalSuggestionSettings");
				e.HasKey(x => x.CompanyId);
				e.Property(x => x.CompanyId).ValueGeneratedNever();
			});
			b.Entity<HospitalSuggestionDecision>(e =>
			{
				e.ToTable("HospitalSuggestionDecisions");
				e.Property(x => x.Source).HasMaxLength(20);
				e.Property(x => x.Label).HasMaxLength(200);
				e.Property(x => x.Reason).HasMaxLength(300);
				e.Property(x => x.Decision).HasMaxLength(10);
				e.Property(x => x.RejectReason).HasMaxLength(20);
				e.Property(x => x.RejectNote).HasMaxLength(200);
				e.Property(x => x.Evidence).HasMaxLength(300);
				e.Property(x => x.ModelVersion).HasMaxLength(100);
				e.Property(x => x.RuleCode).HasMaxLength(40);
				e.Property(x => x.RuleVersion).HasMaxLength(20);
				e.HasIndex(x => new { x.EncounterId, x.Source, x.RefId }, "UX_HospitalSuggestionDecisions_Once").IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.DecidedAt });
			});
			b.Entity<HospitalSuggestionEvaluation>(e =>
			{
				e.ToTable("HospitalSuggestionEvaluations");
				e.Property(x => x.ModelVersion).HasMaxLength(100);
				e.Property(x => x.Kind).HasMaxLength(10);
				e.HasIndex(x => new { x.CompanyId, x.RunNo, x.EncounterId }, "UX_HospitalSuggestionEvaluations_Once").IsUnique();
			});
			b.Entity<HospitalSuggestionClinicOff>(e =>
			{
				e.ToTable("HospitalSuggestionClinicsOff");
				e.HasKey(x => new { x.CompanyId, x.DepartmentId });
			});
			b.Entity<HospitalSuggestionShown>(e =>
			{
				e.ToTable("HospitalSuggestionShown");
				e.Property(x => x.Source).HasMaxLength(20);
				e.Property(x => x.RuleCode).HasMaxLength(40);
				e.Property(x => x.RuleVersion).HasMaxLength(20);
				e.Property(x => x.ModelVersion).HasMaxLength(100);
				e.HasIndex(x => new { x.EncounterId, x.Source, x.RefId }, "UX_HospitalSuggestionShown_Once").IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.ShownAt });
			});
		}
	}
}
