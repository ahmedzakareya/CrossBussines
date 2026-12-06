using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ===== THE KITCHEN BOARD: the expo pass, prep-time targets, and the board's own reading of itself =====
	//
	// Operational only: no journal entry, no stock movement.
	//
	// ONE MEASURE OF "LATE". A line is late when it is not Ready and has been at its station longer than the station's
	// target (KitchenStation.TargetMinutes, or DefaultTargetMinutes). The kitchen screen colours its tickets with the
	// same TargetMinutes the feed carries, and BoardSignalAsync below is the one server-side reading of it. The page
	// assistant reads BoardSignalAsync and computes nothing of its own, so the board and the assistant cannot disagree.
	public class KdsStationSignal
	{
		public int? StationId { get; set; }
		public string Station { get; set; } = "";
		public int TargetMinutes { get; set; }
		public int Open { get; set; }            // tickets with at least one line of this station not yet Ready
		public int Late { get; set; }            // of those, tickets with a line past the target
		public int OldestMinutes { get; set; }   // the oldest not-ready line here, in whole minutes
	}
	public class KdsTicketSignal
	{
		public int OrderId { get; set; }
		public string Table { get; set; } = "";
		public string OrderType { get; set; } = "";
		public int? StationId { get; set; }
		public string Station { get; set; } = "";
		public int AgeMinutes { get; set; }      // oldest not-ready line of this ticket at this station
		public int TargetMinutes { get; set; }
		public bool Late { get; set; }
		public int? Course { get; set; }         // the course of that oldest line (null = no course)
		public int WaitingToFire { get; set; }   // lines of a later course still held at the till for this order
	}
	public class KdsBoardSignal
	{
		public DateTime AtUtc { get; set; }
		public int DefaultTargetMinutes { get; set; }
		public int ReadyToServe { get; set; }    // orders whose every line is Ready and waits at the pass
		public int WaitingToFire { get; set; }   // held later-course lines across the branch
		public List<KdsStationSignal> Stations { get; set; } = new();
		public List<KdsTicketSignal> Tickets { get; set; } = new();   // one row per (order, station) with work left, oldest first
	}

	public class KdsBoardService
	{
		public const int DefaultTargetMinutes = 15;
		private readonly CrossDbContext _db;
		private readonly IPosOrderService _orders;
		public KdsBoardService(CrossDbContext db, IPosOrderService orders) { _db = db; _orders = orders; }

		// THE PASS: the runner takes an order out. Every Ready line of it is stamped ServedAt and leaves the board. Only an
		// order whose sent lines are ALL Ready may be served - a half-cooked table is not taken out by accident.
		public async Task<(bool ok, string? error, int served)> ServeAsync(int companyId, int branchId, int orderId)
		{
			var o = await _db.PosOrders.FirstOrDefaultAsync(x => x.ID == orderId && x.CompanyId == companyId && x.BranchId == branchId);
			if (o == null) return (false, "Order not found", 0);
			if (o.Status != "Open") return (false, "The order is not open", 0);
			var lines = await _db.PosOrderLines.Where(l => l.OrderId == orderId && l.SentQty > 0 && l.ServedAt == null).ToListAsync();
			if (lines.Count == 0) return (false, "Nothing of this order is waiting at the pass.", 0);
			if (lines.Any(l => l.KdsStatus != "Ready")) return (false, "Some items of this order are not ready yet.", 0);
			var now = DateTime.UtcNow;
			foreach (var l in lines) l.ServedAt = now;
			await _db.SaveChangesAsync();
			return (true, null, lines.Count);
		}

		// A station's prep-time target, set by a manager on the kitchen screen. 1-240 minutes; null returns it to the default.
		public async Task<(bool ok, string? error)> SetTargetAsync(int branchId, int stationId, int? minutes)
		{
			if (minutes is < 1 or > 240) return (false, "Enter a target between 1 and 240 minutes.");
			var st = await _db.KitchenStations.FirstOrDefaultAsync(s => s.ID == stationId && s.BranchId == branchId);
			if (st == null) return (false, "Station not found");
			st.TargetMinutes = minutes;
			await _db.SaveChangesAsync();
			return (true, null);
		}

		// THE BOARD, READ: built from the very feed the screen draws (GetKitchenTicketsAsync), so its numbers are the
		// screen's numbers. stationId narrows it to one station.
		public async Task<KdsBoardSignal> BoardSignalAsync(int companyId, int branchId, int? stationId, DateTime? nowUtc = null)
		{
			var now = nowUtc ?? DateTime.UtcNow;
			var isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var tickets = await _orders.GetKitchenTicketsAsync(companyId, branchId);
			var stations = await _db.KitchenStations.AsNoTracking().Where(s => s.BranchId == branchId && s.IsActive).OrderBy(s => s.ID).ToListAsync();
			var signal = new KdsBoardSignal
			{
				AtUtc = now,
				DefaultTargetMinutes = DefaultTargetMinutes,
				ReadyToServe = tickets.Count(t => t.Lines.Count > 0 && t.Lines.All(l => l.KdsStatus == "Ready")),
				WaitingToFire = tickets.Sum(t => t.HeldCount),
			};
			int Age(KitchenLineDto l) => DateTime.TryParse(l.SinceUtcIso, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
				? Math.Max(0, (int)Math.Floor((now - at.ToUniversalTime()).TotalMinutes)) : 0;

			foreach (var t in tickets)
			{
				foreach (var g in t.Lines.Where(l => l.KdsStatus != "Ready").GroupBy(l => l.StationId))
				{
					if (stationId != null && g.Key != stationId) continue;
					var oldest = g.OrderByDescending(Age).First();
					int age = Age(oldest);
					signal.Tickets.Add(new KdsTicketSignal
					{
						OrderId = t.OrderId, Table = t.TableCode, OrderType = t.OrderType,
						StationId = g.Key, Station = oldest.StationName,
						AgeMinutes = age, TargetMinutes = oldest.TargetMinutes,
						Late = g.Any(l => Age(l) > l.TargetMinutes),
						Course = oldest.Course, WaitingToFire = t.HeldCount,
					});
				}
			}
			signal.Tickets = signal.Tickets.OrderByDescending(x => x.Late).ThenByDescending(x => x.AgeMinutes).ToList();

			var ids = stations.Select(s => (int?)s.ID).ToList();
			if (signal.Tickets.Any(x => x.StationId == null)) ids.Add(null);   // lines with no station still count somewhere
			foreach (var id in ids)
			{
				if (stationId != null && id != stationId) continue;
				var rows = signal.Tickets.Where(x => x.StationId == id).ToList();
				var st = stations.FirstOrDefault(s => s.ID == id);
				signal.Stations.Add(new KdsStationSignal
				{
					StationId = id,
					Station = rows.FirstOrDefault()?.Station ?? (st == null ? "" : isAr ? st.Name : DisplayName.Or(st.NameEn, st.Name)),
					TargetMinutes = st?.TargetMinutes ?? DefaultTargetMinutes,
					Open = rows.Count, Late = rows.Count(x => x.Late),
					OldestMinutes = rows.Count == 0 ? 0 : rows.Max(x => x.AgeMinutes),
				});
			}
			return signal;
		}
	}
}
