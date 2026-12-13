namespace CrossBuy.Models.Context.Pos
{
	// One recorded HACCP check — a temperature reading or a completed task. Pure operations:
	// no value, no GL, no stock. The checkpoint CATALOGUE lives in code (FoodSafetyService.Catalog);
	// this row is only what was read and when. Table created by deploy/sql/food_safety_slice_001.sql.
	public class FoodSafetyLog
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int? BranchId { get; set; }
		public string Checkpoint { get; set; } = "";   // catalogue key
		public string? Area { get; set; }              // which unit/station
		public decimal? Reading { get; set; }          // the temperature, when applicable
		public string? Unit { get; set; }              // "°C"
		public bool Pass { get; set; }
		public string? Notes { get; set; }
		public string? RecordedBy { get; set; }
		public DateTime RecordedAt { get; set; }
	}
}
