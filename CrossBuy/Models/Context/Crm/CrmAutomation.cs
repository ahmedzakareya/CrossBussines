using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Crm
{
	// CRM C10 — the automation engine's run log. Slice: deploy/sql/crm_c10_automation.sql.

	/// One run of one rule on one record. Append-only: written once, never edited.
	public class CrmAutomationRun
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int RuleId { get; set; }
		public string TriggerType { get; set; } = "";
		public string EntityType { get; set; } = "";
		public int EntityId { get; set; }
		public int? RunAsEmployeeId { get; set; }     // the rule's owner, whose rights the actions used
		public string? CausedBy { get; set; }         // the user whose save raised the trigger, or "worker"
		public byte Depth { get; set; }               // 1 = raised by a person or the worker; 2+ = raised by another rule
		public string Result { get; set; } = "Done";  // Done | Partial | Refused | Failed | Stopped
		public byte ActionsRun { get; set; }
		public string? Detail { get; set; }
		public DateTime At { get; set; }
	}

	public static class CrmAutomationModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<CrmAutomationRun>(e =>
			{
				e.ToTable("CrmAutomationRuns");
				e.Property(x => x.TriggerType).HasMaxLength(30).IsUnicode(false);
				e.Property(x => x.EntityType).HasMaxLength(12).IsUnicode(false);
				e.Property(x => x.Result).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.CausedBy).HasMaxLength(256);
				e.Property(x => x.Detail).HasMaxLength(1000);
				e.HasIndex(x => new { x.CompanyId, x.RuleId, x.EntityType, x.EntityId, x.At }).HasDatabaseName("IX_CrmAutomationRuns_Record");
			});
		}
	}
}
