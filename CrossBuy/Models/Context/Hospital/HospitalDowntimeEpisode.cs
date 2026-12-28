using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	/// SQL-200 (D2): one outage of the system — when it started and ended and who recorded each. At most one is open per
	/// company. A dose given from the paper copy during it is entered afterwards with the time it was really given.
	public class HospitalDowntimeEpisode
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public DateTime StartedAt { get; set; }
		public DateTime? EndedAt { get; set; }
		public string? Note { get; set; }
		public int StartedByEmployeeId { get; set; }
		public int? EndedByEmployeeId { get; set; }
	}

	public static class HospitalDowntimeEpisodeModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalDowntimeEpisode>(e =>
			{
				e.ToTable("HospitalDowntimeEpisodes");
				e.Property(x => x.Note).HasMaxLength(300);
				e.HasIndex(x => x.CompanyId, "UX_HospitalDowntimeEpisodes_Open").IsUnique().HasFilter("[EndedAt] IS NULL");
				e.HasIndex(x => new { x.CompanyId, x.StartedAt });
			});
		}
	}
}
