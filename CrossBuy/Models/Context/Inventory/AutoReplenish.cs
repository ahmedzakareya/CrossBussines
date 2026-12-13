using System.ComponentModel.DataAnnotations;

namespace CrossBuy.Models.Context.Inventory
{
	// One row per company: the persisted on/off switch, cadence and last-run stamp for scheduled
	// auto-replenishment. Persisted (not a runtime flag) so it survives a restart. Table created by
	// deploy/sql/auto_replenish_config.sql.
	public class AutoReplenishConfig
	{
		[Key]
		public int CompanyID { get; set; }
		public bool Enabled { get; set; }
		public int IntervalHours { get; set; } = 24;
		public int? WarehouseId { get; set; }
		public DateTime? LastRunAt { get; set; }
		public int LastCreated { get; set; }
		public string? LastNote { get; set; }
	}
}
