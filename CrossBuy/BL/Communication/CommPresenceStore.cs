using System.Collections.Concurrent;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Chat;
using CrossBuy.Models.Context.Communication;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Communication
{
	/// <summary>
	/// SQL-186 (p134) — the rules of presence and of a call that lost its connection, apart from the store, so they are
	/// pinned without a database (PresenceRulesTests).
	/// </summary>
	public static class PresenceRules
	{
		/// Each process touches its connections this often.
		public static readonly TimeSpan Beat = TimeSpan.FromSeconds(20);
		/// A connection (or a process) unseen this long is gone; a side of a call away this long has left it.
		public static readonly TimeSpan Grace = TimeSpan.FromSeconds(90);
		/// A member of a group call away this long leaves it while the others go on (GroupPing).
		public static readonly TimeSpan MemberGrace = TimeSpan.FromSeconds(60);
		/// A snapshot older than this is rebuilt before an asynchronous reader uses it.
		public static readonly TimeSpan Rebuild = TimeSpan.FromSeconds(5);
		/// A ring is carried by a process that beat this recently (two beats and a margin); past it, the ring is lost.
		public static readonly TimeSpan CarrierLost = TimeSpan.FromSeconds(45);
		/// A reconnecting person is told of the calls a restart closed under them this far back.
		public static readonly TimeSpan TellBack = TimeSpan.FromMinutes(10);

		public static bool Fresh(DateTime lastSeenUtc, DateTime nowUtc) => lastSeenUtc >= nowUtc - Grace;

		/// Whether a process can still carry a ring: it did not stop, and it beat within CarrierLost.
		public static bool CarriesRing(DateTime lastBeatUtc, DateTime? stoppedAtUtc, DateTime nowUtc) => stoppedAtUtc == null && lastBeatUtc >= nowUtc - CarrierLost;

		/// A process is dead when it said it stopped, or stopped beating.
		public static bool Dead(DateTime lastBeatUtc, DateTime? stoppedAtUtc, DateTime nowUtc) => stoppedAtUtc != null || lastBeatUtc < nowUtc - Grace;

		/// When a dead process's connections are taken to have gone: when it said it stopped, else its last beat.
		public static DateTime GoneAt(DateTime lastBeatUtc, DateTime? stoppedAtUtc) => stoppedAtUtc is DateTime s && s < lastBeatUtc ? s : stoppedAtUtc ?? lastBeatUtc;

		/// What a person shows as: in a call or being rung = busy; connected to the calls hub = on; reachable on a
		/// registered phone = phone; otherwise off.
		public static string State(bool inCall, bool ringing, bool callsOn, bool phone)
			=> inCall || ringing ? "busy" : callsOn ? "on" : phone ? "phone" : "off";

		/// A two-person call ends when one side has been away longer than the grace, measured to the moment it went.
		public static DateTime? EndAt(DateTime? callerAwayUtc, DateTime? calleeAwayUtc, DateTime nowUtc)
		{
			var first = new[] { callerAwayUtc, calleeAwayUtc }.Where(a => a != null).Select(a => a!.Value).DefaultIfEmpty().Min();
			return first != default && nowUtc - first > Grace ? first : null;
		}

		/// A group call ends when everyone in it has been away longer than the grace, measured to the last one going.
		public static DateTime? GroupEndAt(IReadOnlyCollection<DateTime?> joinedAwayUtc, DateTime nowUtc)
		{
			if (joinedAwayUtc.Count == 0 || joinedAwayUtc.Any(a => a == null)) return null;
			var last = joinedAwayUtc.Max(a => a!.Value);
			return nowUtc - last > Grace ? last : null;
		}
	}

	/// One row of the snapshot query: what one fact says about one person.
	public sealed class PresenceFact
	{
		public const int ChatConn = 1, CallsConn = 2, Phone = 3, InCall = 4, RingingTwo = 5, GroupIn = 6, RingingGroup = 7;
		public int Kind { get; set; }
		public int EmployeeId { get; set; }
		public int CallId { get; set; }
		public int OtherId { get; set; }
		/// the call is video (calls); the connection is the app (connections)
		public bool Flag { get; set; }
		/// the two-person call is answered
		public bool Answered { get; set; }
	}

	/// <summary>A company's presence at one moment, built WHOLLY from SQL (CommPresenceStore.BuildAsync) and never edited:
	/// a newer one replaces it. Readers that cannot wait (the Tasks services' Func&lt;int,bool&gt;) read it as it is.</summary>
	public sealed class PresenceSnapshot
	{
		public int CompanyId { get; init; }
		public DateTime BuiltAt { get; init; }
		public HashSet<int> ChatOn { get; } = new();
		public HashSet<int> CallsOn { get; } = new();
		public HashSet<int> Phones { get; } = new();
		/// employee → the call they are in or calling out on (two-person or group)
		public Dictionary<int, int> InCall { get; } = new();
		/// employee → the call ringing for them: (call, caller or host, video)
		public Dictionary<int, (int CallId, int CallerId, bool Video)> Ringing { get; } = new();
		/// call → the people in it now (an answered two-person call, or a group call's joined members)
		public Dictionary<int, List<int>> Members { get; } = new();

		public static PresenceSnapshot From(int companyId, DateTime builtAt, IEnumerable<PresenceFact> facts)
		{
			var s = new PresenceSnapshot { CompanyId = companyId, BuiltAt = builtAt };
			foreach (var f in facts)
			{
				switch (f.Kind)
				{
					case PresenceFact.ChatConn: s.ChatOn.Add(f.EmployeeId); break;
					case PresenceFact.CallsConn: s.CallsOn.Add(f.EmployeeId); break;
					case PresenceFact.Phone: s.Phones.Add(f.EmployeeId); break;
					case PresenceFact.InCall:
						s.InCall[f.EmployeeId] = f.CallId;
						if (f.Answered) Add(s, f.CallId, f.EmployeeId);
						break;
					case PresenceFact.GroupIn: s.InCall[f.EmployeeId] = f.CallId; Add(s, f.CallId, f.EmployeeId); break;
					case PresenceFact.RingingTwo:
					case PresenceFact.RingingGroup:
						if (!s.Ringing.ContainsKey(f.EmployeeId)) s.Ringing[f.EmployeeId] = (f.CallId, f.OtherId, f.Flag);
						break;
				}
			}
			return s;
		}
		private static void Add(PresenceSnapshot s, int call, int emp) { if (!s.Members.TryGetValue(call, out var l)) s.Members[call] = l = new(); if (!l.Contains(emp)) l.Add(emp); }

		public string StateOf(int employeeId) => PresenceRules.State(InCall.ContainsKey(employeeId), Ringing.ContainsKey(employeeId), CallsOn.Contains(employeeId), Phones.Contains(employeeId));
		public bool Knows(int employeeId) => ChatOn.Contains(employeeId) || CallsOn.Contains(employeeId) || Phones.Contains(employeeId) || InCall.ContainsKey(employeeId) || Ringing.ContainsKey(employeeId);
	}

	/// <summary>
	/// SQL-186 (p134) — presence and call state, read from SQL. Every hub writes its connection rows and call sides here,
	/// and every reader (the hubs, the calls screens and API, the chat list, the Tasks services) reads through here. The
	/// per-company snapshot is a cache of one query, rebuilt whole on every local change and every beat; the SQL row
	/// always wins. No presence or busy state is kept in memory anywhere else.
	/// </summary>
	public static class CommPresenceStore
	{
		private static readonly ConcurrentDictionary<int, PresenceSnapshot> Snapshots = new();
		private static readonly ConcurrentDictionary<int, bool> Dirty = new();
		private static volatile bool _allDirty;

		// ---- readers that cannot wait: the snapshot as it is -------------------------------------------------------
		public static PresenceSnapshot? Of(int companyId) => Snapshots.TryGetValue(companyId, out var s) ? s : null;
		public static IEnumerable<int> Companies => Snapshots.Keys;

		/// The person's state in the company that knows them ("off" when none does).
		public static string State(int employeeId)
		{
			foreach (var s in Snapshots.Values) if (s.Knows(employeeId)) return s.StateOf(employeeId);
			return "off";
		}
		public static string StateIn(int companyId, int employeeId) => Of(companyId)?.StateOf(employeeId) ?? "off";
		public static bool ChatOnline(int employeeId) => Snapshots.Values.Any(s => s.ChatOn.Contains(employeeId));
		public static IReadOnlyCollection<int> ChatOnlineIds => Snapshots.Values.SelectMany(s => s.ChatOn).Distinct().ToList();
		public static int BusyCount(int companyId) => Of(companyId)?.InCall.Count ?? 0;
		public static bool InCall(int companyId, int employeeId) => Of(companyId)?.InCall.ContainsKey(employeeId) == true;
		public static (int CallId, int CallerId, bool Video)? RingingFor(int employeeId)
		{
			foreach (var s in Snapshots.Values) if (s.Ringing.TryGetValue(employeeId, out var r)) return r;
			return null;
		}
		public static IReadOnlyList<int>? MembersOf(int callId, int employeeId)
		{
			foreach (var s in Snapshots.Values) if (s.Members.TryGetValue(callId, out var m) && m.Contains(employeeId)) return m.ToList();
			return null;
		}

		/// A change was written: the next asynchronous reader rebuilds.
		public static void Invalidate(int companyId) => Dirty[companyId] = true;
		public static void InvalidateAll() => _allDirty = true;

		/// The snapshot, rebuilt from SQL when a change was written here, when it is older than PresenceRules.Rebuild, or
		/// when asked to. One query.
		public static async Task<PresenceSnapshot> EnsureAsync(CrossDbContext db, int companyId, bool force = false, bool push = false, CancellationToken ct = default)
		{
			var now = DateTime.UtcNow;
			bool dirty = Dirty.TryRemove(companyId, out _) | _allDirty;
			if (!force && !dirty && Snapshots.TryGetValue(companyId, out var have) && now - have.BuiltAt < PresenceRules.Rebuild) return have;
			if (_allDirty) _allDirty = false;
			var built = await BuildAsync(db, companyId, now, push, ct);
			Snapshots[companyId] = built;
			return built;
		}

		/// ONE query (a UNION ALL): the company's fresh connections, its reachable phones (when push is on), its two-person
		/// calls ringing or going on, and its live group calls' members.
		public static async Task<PresenceSnapshot> BuildAsync(CrossDbContext db, int companyId, DateTime nowUtc, bool push, CancellationToken ct = default)
			=> PresenceSnapshot.From(companyId, nowUtc, await Query(db, companyId, nowUtc, push).ToListAsync(ct));

		/// The snapshot's one statement (a UNION ALL), as SQL Server runs it.
		public static IQueryable<PresenceFact> Query(CrossDbContext db, int companyId, DateTime nowUtc, bool push)
		{
			var cut = nowUtc - PresenceRules.Grace;
			var conns = db.Set<PresenceConnection>().AsNoTracking().Where(c => c.CompanyId == companyId && c.LastSeenAt >= cut)
				.Select(c => new PresenceFact { Kind = c.Hub == PresenceHubs.Calls ? PresenceFact.CallsConn : PresenceFact.ChatConn, EmployeeId = c.EmployeeId, CallId = 0, OtherId = 0, Flag = c.IsApp, Answered = false });
			var calls = db.Set<HospitalCall>().AsNoTracking().Where(c => c.CompanyId == companyId && !c.IsGroup && (c.Status == HospitalCallStatus.Ringing || c.Status == HospitalCallStatus.Answered));
			var callers = calls.Select(c => new PresenceFact { Kind = PresenceFact.InCall, EmployeeId = c.CallerEmployeeId, CallId = c.ID, OtherId = c.CalleeEmployeeId, Flag = c.IsVideo, Answered = c.Status == HospitalCallStatus.Answered });
			var callees = calls.Select(c => new PresenceFact { Kind = c.Status == HospitalCallStatus.Answered ? PresenceFact.InCall : PresenceFact.RingingTwo, EmployeeId = c.CalleeEmployeeId, CallId = c.ID, OtherId = c.CallerEmployeeId, Flag = c.IsVideo, Answered = c.Status == HospitalCallStatus.Answered });
			var groupCalls = db.Set<HospitalCall>().AsNoTracking().Where(c => c.CompanyId == companyId && c.IsGroup && c.Status == HospitalCallStatus.Answered);
			var members = db.Set<HospitalCallParticipant>().AsNoTracking()
				.Where(p => p.CompanyId == companyId && (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined || p.State == HospitalCallParticipantState.Invited))
				.Join(groupCalls, p => p.CallId, c => c.ID, (p, c) => new PresenceFact
				{
					Kind = p.State == HospitalCallParticipantState.Invited ? PresenceFact.RingingGroup : PresenceFact.GroupIn,
					EmployeeId = p.EmployeeId, CallId = c.ID, OtherId = c.CallerEmployeeId, Flag = c.IsVideo, Answered = true,
				});
			var all = conns.Concat(callers).Concat(callees).Concat(members);
			if (push)
				all = all.Concat(db.Set<CommPushTokenRecord>().AsNoTracking().Where(t => t.CompanyID == companyId && t.RevokedAt == null && t.Platform != "web")
					.Select(t => new PresenceFact { Kind = PresenceFact.Phone, EmployeeId = t.EmployeeId, CallId = 0, OtherId = 0, Flag = false, Answered = false }));
			return all;
		}

		// ---- connection rows: one row written per connect and per disconnect --------------------------------------
		public static async Task ConnectAsync(CrossDbContext db, string connectionId, int companyId, int employeeId, string hub, bool isApp, Guid instanceId, CancellationToken ct = default)
		{
			var now = DateTime.UtcNow;
			var row = new PresenceConnection { ConnectionId = connectionId, CompanyId = companyId, EmployeeId = employeeId, Hub = hub, IsApp = isApp, InstanceId = instanceId, ConnectedAt = now, LastSeenAt = now };
			db.Add(row);
			try { await db.SaveChangesAsync(ct); }
			finally { db.Entry(row).State = EntityState.Detached; }   // a hub's context is shared by its later calls
			Invalidate(companyId);
		}

		public static async Task DisconnectAsync(CrossDbContext db, string connectionId, int companyId, CancellationToken ct = default)
		{
			await db.Set<PresenceConnection>().Where(c => c.ConnectionId == connectionId).ExecuteDeleteAsync(ct);
			Invalidate(companyId);
		}

		/// Whether the person has another fresh connection to this hub (the first one in, the last one out, is announced).
		public static Task<bool> HasOtherAsync(CrossDbContext db, int companyId, int employeeId, string hub, string exceptConnectionId, CancellationToken ct = default)
		{
			var cut = DateTime.UtcNow - PresenceRules.Grace;
			return db.Set<PresenceConnection>().AsNoTracking().AnyAsync(c => c.CompanyId == companyId && c.EmployeeId == employeeId && c.Hub == hub && c.ConnectionId != exceptConnectionId && c.LastSeenAt >= cut, ct);
		}

		/// Whether this connection is the app's (a phone cannot record a call).
		public static Task<bool> IsAppAsync(CrossDbContext db, string? connectionId, CancellationToken ct = default)
			=> string.IsNullOrEmpty(connectionId) ? Task.FromResult(false) : db.Set<PresenceConnection>().AsNoTracking().AnyAsync(c => c.ConnectionId == connectionId && c.IsApp, ct);

		// ---- call state: exact, from SQL ---------------------------------------------------------------------------
		/// In a call, or calling someone (the "You are already in a call" refusal).
		public static async Task<bool> BusyAsync(CrossDbContext db, int companyId, int employeeId, CancellationToken ct = default)
		{
			if (await db.Set<HospitalCall>().AsNoTracking().AnyAsync(c => c.CompanyId == companyId && !c.IsGroup
					&& ((c.CallerEmployeeId == employeeId && (c.Status == HospitalCallStatus.Ringing || c.Status == HospitalCallStatus.Answered))
						|| (c.CalleeEmployeeId == employeeId && c.Status == HospitalCallStatus.Answered)), ct)) return true;
			return await db.Set<HospitalCallParticipant>().AsNoTracking().AnyAsync(p => p.CompanyId == companyId && p.EmployeeId == employeeId
				&& (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined)
				&& db.Set<HospitalCall>().Any(c => c.ID == p.CallId && c.IsGroup && c.Status == HospitalCallStatus.Answered), ct);
		}

		/// This connection now carries this person's side of a two-person call; the side is here (not away).
		public static async Task SideAsync(CrossDbContext db, int callId, int employeeId, string connectionId, CancellationToken ct = default)
		{
			await db.Set<HospitalCall>().Where(c => c.ID == callId && c.CallerEmployeeId == employeeId)
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CallerConnectionId, connectionId).SetProperty(c => c.CallerAwayAt, (DateTime?)null), ct);
			await db.Set<HospitalCall>().Where(c => c.ID == callId && c.CalleeEmployeeId == employeeId && c.CallerEmployeeId != employeeId)
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CalleeConnectionId, connectionId).SetProperty(c => c.CalleeAwayAt, (DateTime?)null), ct);
		}

		/// This connection now carries this member of a group call; the member is here.
		public static Task MemberAsync(CrossDbContext db, int callId, int employeeId, string connectionId, CancellationToken ct = default)
			=> db.Set<HospitalCallParticipant>().Where(p => p.CallId == callId && p.EmployeeId == employeeId)
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.ConnectionId, connectionId).SetProperty(p => p.AwayAt, (DateTime?)null), ct);

		/// Every answered call side and group member this connection carried is away from this moment (only the first
		/// moment counts). Three statements; a connection that carried no call writes nothing.
		public static async Task<int> AwayAsync(CrossDbContext db, string connectionId, DateTime atUtc, CancellationToken ct = default)
		{
			int n = await db.Set<HospitalCall>().Where(c => c.CallerConnectionId == connectionId && c.Status == HospitalCallStatus.Answered && c.CallerAwayAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CallerAwayAt, (DateTime?)atUtc), ct);
			n += await db.Set<HospitalCall>().Where(c => c.CalleeConnectionId == connectionId && c.Status == HospitalCallStatus.Answered && c.CalleeAwayAt == null)
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CalleeAwayAt, (DateTime?)atUtc), ct);
			n += await db.Set<HospitalCallParticipant>().Where(p => p.ConnectionId == connectionId && p.AwayAt == null
					&& (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined))
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.AwayAt, (DateTime?)atUtc), ct);
			return n;
		}

		/// A ringing call claimed as missed because the process carrying it is gone. Conditional (Ringing → Missed): when two
		/// processes sweep at once only one gets rowcount 1, and only that one notifies.
		public static async Task<bool> ClaimMissedAsync(CrossDbContext db, int callId, DateTime atUtc, string why, CancellationToken ct = default)
			=> await db.Set<HospitalCall>().Where(c => c.ID == callId && c.Status == HospitalCallStatus.Ringing)
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, HospitalCallStatus.Missed).SetProperty(c => c.MissedWhy, why).SetProperty(c => c.EndedAt, (DateTime?)atUtc), ct) == 1;
	}
}
