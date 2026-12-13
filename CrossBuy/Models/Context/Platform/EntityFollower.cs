namespace CrossBuy.Models.Context.Platform
{
	/// A person following a record without owning it (Tasks hub §10, slice 003). PLATFORM data: the polymorphic
	/// (EntityType, EntityId) pair TagAssignments uses, so CRM and the other modules reuse it rather than growing a
	/// follower table each. One row per (company, entity, employee), enforced by UX_EntityFollowers_One.
	public class EntityFollower
	{
		public long ID { get; set; }
		public int CompanyId { get; set; }
		public string EntityType { get; set; } = "";
		public int EntityId { get; set; }
		public int EmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
	}
}
