using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Platform
{
	/// <summary>The four states a run of an assistant act can be in.</summary>
	public static class AiActRunOutcome
	{
		/// Written BEFORE the act runs. A row still Running after the act should have finished is evidence that it
		/// may have run and its ending was never recorded — never a success.
		public const string Running = "Running";
		public const string Ran = "Ran";
		public const string Refused = "Refused";
		/// The act threw. Whether its own transaction committed is not known here, so this too is never a success.
		public const string Error = "Error";
		public static readonly IReadOnlyList<string> All = new[] { Running, Ran, Refused, Error };
	}

	// ==========================================================================================
	// AI-2 — THE DURABLE RECORD OF EVERY ACT THE ASSISTANT WAS ASKED TO RUN.
	//
	// One row per confirmed attempt: which act, on which screen, for which employee of which company, what the person
	// confirmed (PlanJson), how it ended, and the record it wrote. CrossBuy/deploy/sql/platform_ai_act_runs.sql builds
	// the table. Written by SqlAiActRunLog only, in a scope of its own (never the request's context), so an act's
	// rollback cannot erase it and an act's SaveChanges cannot carry it.
	//
	// PlanJson can hold personal and clinical data. It is never written to the app log, and the history screen shows it
	// only to a viewer who may read the act's own screen.
	// ==========================================================================================
	public class AiActRun
	{
		public long Id { get; set; }
		public int CompanyId { get; set; }
		public int? EmployeeId { get; set; }
		public string ActKey { get; set; } = "";
		public string Page { get; set; } = "";
		public Guid? CorrelationId { get; set; }
		public string? PlanJson { get; set; }
		public string Outcome { get; set; } = AiActRunOutcome.Running;
		public string? Code { get; set; }
		public int? EntityId { get; set; }
		public string? EntityUrl { get; set; }
		public DateTime StartedUtc { get; set; }
		public DateTime? FinishedUtc { get; set; }
	}

	public static class AiActRunModel
	{
		/// <param name="db">The context the filter resolves its company through, per request. EF re-roots a filter that
		/// names the executing context on every query, which is what makes the value per-request; a holder passed in as
		/// a plain object would freeze the first request's company for the whole process.</param>
		public static void Configure(ModelBuilder b, CrossDbContext? db)
		{
			b.Entity<AiActRun>(e =>
			{
				e.ToTable("AiActRuns");   // no DbSet: it names its table
				e.HasKey(x => x.Id);
				e.Property(x => x.ActKey).HasMaxLength(120).IsUnicode(false);
				e.Property(x => x.Page).HasMaxLength(120).IsUnicode(false);
				e.Property(x => x.PlanJson).HasMaxLength(4000);
				e.Property(x => x.Outcome).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.Code).HasMaxLength(40).IsUnicode(false);
				e.Property(x => x.EntityUrl).HasMaxLength(400);
				e.HasIndex(x => new { x.CompanyId, x.StartedUtc }).HasDatabaseName("IX_AiActRuns_Company_Started");
				e.HasIndex(x => new { x.CompanyId, x.EmployeeId, x.StartedUtc }).HasDatabaseName("IX_AiActRuns_Company_Employee");

				// THE GLOBAL COMPANY FILTER, declared at the entity's own site (the second of the two declaration sites;
				// CompanyQueryFilters.cs is the first). Every read is held to the resolved company; the history screen
				// also names the company in its own predicate, so either guard alone still holds.
				e.HasQueryFilter(x => db!.CompanyScope.AllowsCrossCompany || x.CompanyId == db.CompanyScope.FilterCompanyId);
			});
		}
	}
}
