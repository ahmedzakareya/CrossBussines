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
		public DateTime DecidedAt { get; set; }
		public int DecidedByEmployeeId { get; set; }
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
				e.HasIndex(x => new { x.EncounterId, x.Source, x.RefId }, "UX_HospitalSuggestionDecisions_Once").IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.DecidedAt });
			});
		}
	}
}
