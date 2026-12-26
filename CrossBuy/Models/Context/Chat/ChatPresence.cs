using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Chat
{
	/// <summary>
	/// SQL-186 (p134) — one running copy of the application (a process), and its lease. Each process beats every 20
	/// seconds; a process that stopped beating for 90 seconds (or said it stopped) is dead, and every connection it
	/// carried is gone with it. Its id is IRuntimeInstanceInfo.InstanceId, new at every start.
	/// </summary>
	public class PresenceInstance
	{
		public Guid InstanceId { get; set; }
		public string Machine { get; set; } = "";
		public DateTime StartedAt { get; set; }
		public DateTime LastBeatAt { get; set; }
		/// Set when the process stops in an orderly way: its connections are gone at once, not after the grace.
		public DateTime? StoppedAt { get; set; }
	}

	/// <summary>
	/// SQL-186 (p134) — one open hub connection: who (company, employee), which hub ('chat' or 'calls'), from the app or a
	/// browser, carried by which process. Inserted when it connects, deleted when it disconnects; LastSeenAt is touched
	/// for every connection of a process at once by that process's beat. Presence is read from these rows
	/// (CommPresenceStore), never from memory.
	/// </summary>
	public class PresenceConnection
	{
		public string ConnectionId { get; set; } = "";
		public int CompanyId { get; set; }
		public int EmployeeId { get; set; }
		public string Hub { get; set; } = PresenceHubs.Chat;
		public bool IsApp { get; set; }
		public Guid InstanceId { get; set; }
		public DateTime ConnectedAt { get; set; }
		public DateTime LastSeenAt { get; set; }
	}

	public static class PresenceHubs
	{
		public const string Chat = "chat";
		public const string Calls = "calls";
	}

	/// The two tables' mapping, in a file of their own (one line in CrossDbContext), outside the Communication namespace
	/// whose schema-parity guard lists that platform's own slices only.
	public static class ChatPresenceModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<PresenceInstance>(e =>
			{
				e.ToTable("PresenceInstances");
				e.HasKey(x => x.InstanceId);
				e.Property(x => x.InstanceId).ValueGeneratedNever();
				e.Property(x => x.Machine).HasMaxLength(100);
			});
			b.Entity<PresenceConnection>(e =>
			{
				e.ToTable("PresenceConnections");
				e.HasKey(x => x.ConnectionId);
				e.Property(x => x.ConnectionId).HasMaxLength(100).ValueGeneratedNever();
				e.Property(x => x.Hub).HasMaxLength(10);
				e.HasIndex(x => new { x.CompanyId, x.EmployeeId }).HasDatabaseName("IX_PresenceConnections_Person");
				e.HasIndex(x => x.InstanceId).HasDatabaseName("IX_PresenceConnections_Instance");
			});
		}
	}
}
