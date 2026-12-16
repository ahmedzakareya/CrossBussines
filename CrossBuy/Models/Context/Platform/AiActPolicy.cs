using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Platform
{
	// ==========================================================================================
	// AI-3 + AI-4 — WHAT THE ASSISTANT MAY RUN, FOR WHOM, AND UP TO WHAT AMOUNT.
	//
	// One row is one rule for one company: an act (or '*' for every act), a role (or NULL for everybody), whether the
	// assistant may run it at all, and the most money it may move in one act, in the company's FUNCTIONAL currency.
	// The row ('*', NULL, Enabled = 0) is the company-wide stop. NO ROWS MEANS TODAY'S BEHAVIOUR: every act enabled,
	// no assistant ceiling (each module's own thresholds still apply inside the act).
	//
	// A rule is never deleted: it is removed with who and when, and every add, edit and removal leaves an
	// AiActPolicyChange row with the old and new values, written in the same SaveChanges as the change itself.
	// CrossBuy/deploy/sql/platform_ai_act_policies.sql builds both tables.
	// ==========================================================================================
	public class AiActPolicy
	{
		/// <summary>The act key that means every act.</summary>
		public const string EveryAct = "*";

		public int Id { get; set; }
		public int CompanyId { get; set; }
		public string ActKey { get; set; } = EveryAct;
		public string? Role { get; set; }
		public bool Enabled { get; set; } = true;
		public decimal? MaxAmount { get; set; }
		public DateTime CreatedAtUtc { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAtUtc { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
		public DateTime? RemovedAtUtc { get; set; }
		public int? RemovedByEmployeeId { get; set; }
	}

	public static class AiActPolicyChangeKind
	{
		public const string Add = "Add", Edit = "Edit", Remove = "Remove";
	}

	/// <summary>One change to a rule: who, when, what it was and what it became.</summary>
	public class AiActPolicyChange
	{
		public long Id { get; set; }
		public int CompanyId { get; set; }
		public int PolicyId { get; set; }
		public AiActPolicy? Policy { get; set; }
		public string Change { get; set; } = AiActPolicyChangeKind.Add;
		public string? OldJson { get; set; }
		public string? NewJson { get; set; }
		public int? ByEmployeeId { get; set; }
		public DateTime AtUtc { get; set; }
	}

	public static class AiActPolicyModel
	{
		/// <param name="db">The executing context, through which both company filters resolve per request (see
		/// AiActRunModel for why it must be the context and not a holder passed in).</param>
		public static void Configure(ModelBuilder b, CrossDbContext? db)
		{
			b.Entity<AiActPolicy>(e =>
			{
				e.ToTable("AiActPolicies");   // no DbSet: it names its table
				e.HasKey(x => x.Id);
				e.Property(x => x.ActKey).HasMaxLength(120).IsUnicode(false);
				e.Property(x => x.Role).HasMaxLength(60).IsUnicode(false);
				e.Property(x => x.MaxAmount).HasPrecision(19, 4);
				e.HasIndex(x => new { x.CompanyId, x.ActKey }).HasDatabaseName("IX_AiActPolicies_Company_Act");
				e.HasQueryFilter(x => db!.CompanyScope.AllowsCrossCompany || x.CompanyId == db.CompanyScope.FilterCompanyId);
			});
			b.Entity<AiActPolicyChange>(e =>
			{
				e.ToTable("AiActPolicyChanges");
				e.HasKey(x => x.Id);
				e.Property(x => x.Change).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.OldJson).HasMaxLength(1000);
				e.Property(x => x.NewJson).HasMaxLength(1000);
				e.HasOne(x => x.Policy).WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.AtUtc }).HasDatabaseName("IX_AiActPolicyChanges_Company_At");
				e.HasQueryFilter(x => db!.CompanyScope.AllowsCrossCompany || x.CompanyId == db.CompanyScope.FilterCompanyId);
			});
		}
	}
}
