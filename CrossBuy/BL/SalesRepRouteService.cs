using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	/// <summary>
	/// Sales-rep routes and visits — "زيارات اليوم" in the owner's mobile prototype.
	///
	/// A route is a rep's standing plan (customers in order, planned times, weekdays, a daily sales target). The rep's
	/// day is MATERIALISED from the active routes the first time it is read: one visit per stop that applies to that
	/// weekday, idempotent on (route, customer, date) — a unique index backs it, so two devices opening the day at once
	/// cannot double it. A manager can also add a one-off visit (no route). A visit then moves Planned → Arrived → Done,
	/// or is Skipped with a reason; it is never deleted.
	///
	/// The day's ACHIEVEMENT against the target is the sum of the orders taken at that day's visits, which the order
	/// endpoint records on the visit itself (server-side), so the figure cannot be typed in by the phone.
	///
	/// Every query names the company explicitly as well as relying on the global company filter.
	/// Constructed with `new` (as HrRulePackService is), so no DI registration is needed.
	/// </summary>
	public sealed class SalesRepRouteService
	{
		private readonly CrossDbContext _db;
		public SalesRepRouteService(CrossDbContext db) { _db = db; }

		public sealed record StopInput(int CustomerId, int Seq, TimeSpan? PlannedTime, int DaysMask);

		// ------------------------------------------------------------------ the rep's day
		// GAPS §19 0.6 — a visit is worked on its own day. The evening shift may still finish yesterday's visits until
		// GraceHours after midnight; nothing earlier, nothing in the future. A closed visit (done or skipped) stays closed.
		public const int GraceHours = 3;
		public static bool IsWorkable(DateTime visitDate, DateTime now) =>
			visitDate.Date == now.Date || (visitDate.Date == now.Date.AddDays(-1) && now.Hour < GraceHours);
		public static bool IsClosed(string? status) => status is SalesRepVisit.Done or SalesRepVisit.Skipped;

		/// Before an order or a collection is saved against a visit: the caller's own visit, today's (or within the
		/// grace window), for the same customer, and not skipped. A Done visit may take a second order or collection.
		public async Task<(bool ok, string? error)> CheckWorkableAsync(int companyId, int repEmployeeId, int visitId, int customerId, DateTime now, CancellationToken ct = default)
		{
			var v = await _db.SalesRepVisits.AsNoTracking().FirstOrDefaultAsync(x => x.ID == visitId && x.CompanyID == companyId && x.RepEmployeeID == repEmployeeId, ct);
			if (v == null) return (false, "Visit not found");
			if (!IsWorkable(v.VisitDate, now)) return (false, "This visit is not today's; it can no longer change");
			if (v.CustomerID != customerId) return (false, "The visit is for another customer");
			if (v.Status == SalesRepVisit.Skipped) return (false, "The visit was skipped; it is closed");
			return (true, null);
		}

		/// The rep's visits for <paramref name="day"/>, generating them from the active routes first (idempotent).
		/// GAPS §19 0.6: only TODAY is generated; another day is read as it stands.
		public async Task<List<SalesRepVisit>> DayAsync(int companyId, int repEmployeeId, DateTime day, CancellationToken ct = default)
			=> await DayAsync(companyId, repEmployeeId, day, day.Date == DateTime.Today, ct);

		public async Task<List<SalesRepVisit>> DayAsync(int companyId, int repEmployeeId, DateTime day, bool generate, CancellationToken ct = default)
		{
			day = day.Date;
			var routes = await _db.SalesRepRoutes.AsNoTracking().Include(r => r.Stops)
				.Where(r => r.CompanyID == companyId && r.RepEmployeeID == repEmployeeId && r.IsActive).ToListAsync(ct);
			if (generate && routes.Count > 0)
			{
				var have = await _db.SalesRepVisits.AsNoTracking()
					.Where(v => v.CompanyID == companyId && v.RepEmployeeID == repEmployeeId && v.VisitDate == day && v.RouteID != null)
					.Select(v => new { v.RouteID, v.CustomerID }).ToListAsync(ct);
				var adds = new List<SalesRepVisit>();
				foreach (var r in routes)
					foreach (var s in r.Stops.Where(s => s.OnDay(day.DayOfWeek)).OrderBy(s => s.Seq))
						if (!have.Any(h => h.RouteID == r.ID && h.CustomerID == s.CustomerID))
							adds.Add(new SalesRepVisit
							{
								CompanyID = companyId, RouteID = r.ID, RepEmployeeID = repEmployeeId, CustomerID = s.CustomerID,
								VisitDate = day, PlannedTime = s.PlannedTime, Seq = s.Seq, CreatedBy = "route",
							});
				if (adds.Count > 0)
				{
					_db.SalesRepVisits.AddRange(adds);
					try { await _db.SaveChangesAsync(ct); }
					catch (DbUpdateException)
					{
						// another device generated the same day a moment earlier: the unique index refused the duplicates
						foreach (var a in adds) _db.Entry(a).State = EntityState.Detached;
					}
				}
			}
			return await _db.SalesRepVisits.AsNoTracking()
				.Where(v => v.CompanyID == companyId && v.RepEmployeeID == repEmployeeId && v.VisitDate == day)
				.OrderBy(v => v.PlannedTime == null).ThenBy(v => v.PlannedTime).ThenBy(v => v.Seq).ThenBy(v => v.ID)
				.ToListAsync(ct);
		}

		/// The rep's active route for the day's heading and target (the first one when there are several).
		public Task<SalesRepRoute?> RouteOfAsync(int companyId, int repEmployeeId, CancellationToken ct = default) =>
			_db.SalesRepRoutes.AsNoTracking().Where(r => r.CompanyID == companyId && r.RepEmployeeID == repEmployeeId && r.IsActive)
				.OrderBy(r => r.ID).FirstOrDefaultAsync(ct);

		private Task<SalesRepVisit?> MineAsync(int companyId, int repEmployeeId, int visitId, CancellationToken ct) =>
			_db.SalesRepVisits.FirstOrDefaultAsync(v => v.ID == visitId && v.CompanyID == companyId && v.RepEmployeeID == repEmployeeId, ct);

		/// The rep reached the customer: the first arrival is kept (opening the card again does not move it).
		public async Task<(bool ok, string? error, SalesRepVisit? v)> ArriveAsync(int companyId, int repEmployeeId, int visitId, CancellationToken ct = default)
		{
			var v = await MineAsync(companyId, repEmployeeId, visitId, ct);
			if (v == null) return (false, "Visit not found", null);
			if (!IsWorkable(v.VisitDate, DateTime.Now)) return (false, "This visit is not today's; it can no longer change", null);
			if (v.Status == SalesRepVisit.Planned) { v.Status = SalesRepVisit.Arrived; v.ArrivedAt = DateTime.UtcNow; await _db.SaveChangesAsync(ct); }
			return (true, null, v);
		}

		/// An order taken at the visit: its id and value are recorded on the visit (the achievement), and the visit is done.
		public async Task RecordOrderAsync(int companyId, int repEmployeeId, int visitId, int salesOrderId, decimal total, CancellationToken ct = default)
		{
			var v = await MineAsync(companyId, repEmployeeId, visitId, ct);
			if (v == null) return;
			v.SalesOrderID ??= salesOrderId;   // GAPS §19: the first order stays linked; a second adds its value, it does not replace the link
			v.OrderTotal += total;
			v.ArrivedAt ??= DateTime.UtcNow;
			v.Status = SalesRepVisit.Done;
			v.CompletedAt ??= DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
		}

		/// A collection made at the visit (the receipt itself is posted by the accounting API); the visit is done.
		public async Task<(bool ok, string? error)> RecordCollectionAsync(int companyId, int repEmployeeId, int visitId, decimal amount, CancellationToken ct = default)
		{
			if (amount <= 0) return (false, "The amount must be positive");
			var v = await MineAsync(companyId, repEmployeeId, visitId, ct);
			if (v == null) return (false, "Visit not found");
			v.Collected += amount;
			v.ArrivedAt ??= DateTime.UtcNow;
			v.Status = SalesRepVisit.Done;
			v.CompletedAt ??= DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return (true, null);
		}

		/// Close the visit with what happened (no order needed — "the shop was closed", "follow up next week").
		public async Task<(bool ok, string? error)> CloseAsync(int companyId, int repEmployeeId, int visitId, bool skipped, string? outcome, CancellationToken ct = default)
		{
			var v = await MineAsync(companyId, repEmployeeId, visitId, ct);
			if (v == null) return (false, "Visit not found");
			// GAPS §19 0.6: one way only, and on the visit's own day. A done visit is not re-closed as skipped (its order stays).
			if (!IsWorkable(v.VisitDate, DateTime.Now)) return (false, "This visit is not today's; it can no longer change");
			if (IsClosed(v.Status)) return (false, "The visit is already closed");
			if (skipped && v.SalesOrderID != null) return (false, "An order was taken at this visit; it cannot be skipped");
			if (skipped && string.IsNullOrWhiteSpace(outcome)) return (false, "Say why the visit was skipped");
			v.Status = skipped ? SalesRepVisit.Skipped : SalesRepVisit.Done;
			v.Outcome = string.IsNullOrWhiteSpace(outcome) ? v.Outcome : outcome.Trim();
			v.CompletedAt ??= DateTime.UtcNow;
			if (!skipped) v.ArrivedAt ??= DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return (true, null);
		}

		// ------------------------------------------------------------------ managing routes (web)
		public async Task<(List<RouteRow> rows, int total)> SearchRoutesAsync(int companyId, string? q, bool? active, int page, int pageSize, bool ar, CancellationToken ct = default)
		{
			var rows = _db.SalesRepRoutes.AsNoTracking().Where(r => r.CompanyID == companyId);
			if (active.HasValue) rows = rows.Where(r => r.IsActive == active.Value);
			foreach (var t in SearchTerms.Parse(q))
			{
				var term = t;
				var reps = _db.Employee.AsNoTracking().Where(e => e.FullName.Contains(term) || (e.FullNameEn != null && e.FullNameEn.Contains(term))).Select(e => e.ID);
				rows = rows.Where(r => r.Name.Contains(term) || (r.NameEn != null && r.NameEn.Contains(term)) || reps.Contains(r.RepEmployeeID));
			}
			var total = await rows.CountAsync(ct);
			if (page < 1) page = 1; if (pageSize < 1) pageSize = 25; else if (pageSize > 200) pageSize = 200;
			var list = await rows.OrderBy(r => r.Name).Skip((page - 1) * pageSize).Take(pageSize)
				.Select(r => new { r.ID, r.Name, r.NameEn, r.RepEmployeeID, r.DailyTarget, r.IsActive, Stops = r.Stops.Count }).ToListAsync(ct);
			var repIds = list.Select(r => r.RepEmployeeID).Distinct().ToList();
			var reps2 = await _db.Employee.AsNoTracking().Where(e => repIds.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			return (list.Select(r =>
			{
				var e = reps2.FirstOrDefault(x => x.ID == r.RepEmployeeID);
				return new RouteRow(r.ID, ar || string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn!, r.RepEmployeeID,
					e == null ? "" : (ar || string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullName : e.FullNameEn!), e?.ProfileImage, r.DailyTarget, r.IsActive, r.Stops);
			}).ToList(), total);
		}

		public sealed record RouteRow(int Id, string Name, int RepId, string Rep, string? RepPhoto, decimal DailyTarget, bool IsActive, int Stops);

		public Task<SalesRepRoute?> GetRouteAsync(int companyId, int id, CancellationToken ct = default) =>
			_db.SalesRepRoutes.AsNoTracking().Include(r => r.Stops).FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId, ct);

		/// Create or update a route with its whole stop list (the editor posts them all at once).
		public async Task<(bool ok, string? error, int id)> SaveRouteAsync(int companyId, int id, string name, string? nameEn, int repEmployeeId,
			decimal dailyTarget, bool isActive, IReadOnlyList<StopInput> stops, string? user, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(name)) return (false, "The route needs a name", 0);
			if (dailyTarget < 0) return (false, "The daily target cannot be negative", 0);
			if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == repEmployeeId && e.EmpCompanyID == companyId && e.IsActive, ct))
				return (false, "Choose an active employee of this company as the rep", 0);
			var custIds = stops.Select(s => s.CustomerId).Distinct().ToList();
			if (custIds.Count != stops.Count) return (false, "A customer appears twice on the route", 0);
			if (custIds.Count > 0 && await _db.Customers.AsNoTracking().CountAsync(c => custIds.Contains(c.ID) && c.CompanyID == companyId, ct) != custIds.Count)
				return (false, "A customer on the route is not one of this company's", 0);
			if (stops.Any(s => s.DaysMask is < 1 or > 127)) return (false, "Every stop needs at least one weekday", 0);

			SalesRepRoute route;
			if (id > 0)
			{
				var found = await _db.SalesRepRoutes.Include(r => r.Stops).FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId, ct);
				if (found == null) return (false, "Route not found", 0);
				route = found;
				route.UpdatedAt = DateTime.UtcNow;
			}
			else
			{
				route = new SalesRepRoute { CompanyID = companyId, CreatedBy = user };
				_db.SalesRepRoutes.Add(route);
			}
			route.Name = name.Trim(); route.NameEn = string.IsNullOrWhiteSpace(nameEn) ? null : nameEn.Trim();
			route.RepEmployeeID = repEmployeeId; route.DailyTarget = dailyTarget; route.IsActive = isActive;

			// replace the stop list: keep rows whose customer stays (their id is stable), drop the rest, add the new ones
			foreach (var old in route.Stops.Where(s => !custIds.Contains(s.CustomerID)).ToList()) { route.Stops.Remove(old); _db.SalesRepRouteStops.Remove(old); }
			var seq = 0;
			foreach (var s in stops.OrderBy(s => s.Seq))
			{
				seq++;
				var row = route.Stops.FirstOrDefault(x => x.CustomerID == s.CustomerId);
				if (row == null) { row = new SalesRepRouteStop { CompanyID = companyId, CustomerID = s.CustomerId }; route.Stops.Add(row); }
				row.Seq = seq; row.PlannedTime = s.PlannedTime; row.DaysMask = s.DaysMask;
			}
			await _db.SaveChangesAsync(ct);
			return (true, null, route.ID);
		}

		// ------------------------------------------------------------------ the board (web)
		public sealed record BoardRow(int Id, int RepEmployeeId, string Rep, string? RepPhoto, string Customer, TimeSpan? PlannedTime, string Status,
			DateTime? ArrivedAt, decimal OrderTotal, decimal Collected, string? Outcome, string? Route);

		/// Every visit of the day for the company (or one rep), generating each active route's day first.
		public async Task<List<BoardRow>> BoardAsync(int companyId, DateTime day, int? repEmployeeId, bool ar, CancellationToken ct = default)
		{
			var reps = await _db.SalesRepRoutes.AsNoTracking().Where(r => r.CompanyID == companyId && r.IsActive && (repEmployeeId == null || r.RepEmployeeID == repEmployeeId))
				.Select(r => r.RepEmployeeID).Distinct().ToListAsync(ct);
			foreach (var rep in reps) await DayAsync(companyId, rep, day, ct);
			var visits = await _db.SalesRepVisits.AsNoTracking().Where(v => v.CompanyID == companyId && v.VisitDate == day.Date && (repEmployeeId == null || v.RepEmployeeID == repEmployeeId))
				.OrderBy(v => v.RepEmployeeID).ThenBy(v => v.PlannedTime == null).ThenBy(v => v.PlannedTime).ThenBy(v => v.Seq).ToListAsync(ct);
			var live = await LiveOrderValuesAsync(companyId, visits.Where(v => v.SalesOrderID != null).Select(v => v.SalesOrderID!.Value), ct);
			var empIds = visits.Select(v => v.RepEmployeeID).Distinct().ToList();
			var custIds = visits.Select(v => v.CustomerID).Distinct().ToList();
			var routeIds = visits.Where(v => v.RouteID != null).Select(v => v.RouteID!.Value).Distinct().ToList();
			var emps = await _db.Employee.AsNoTracking().Where(e => empIds.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			var custs = await _db.Customers.AsNoTracking().Where(c => custIds.Contains(c.ID)).Select(c => new { c.ID, c.Name, c.NameEn }).ToListAsync(ct);
			var routes = await _db.SalesRepRoutes.AsNoTracking().Where(r => routeIds.Contains(r.ID)).Select(r => new { r.ID, r.Name, r.NameEn }).ToListAsync(ct);
			string pick(string a, string? e) => ar || string.IsNullOrWhiteSpace(e) ? a : e!;
			return visits.Select(v =>
			{
				var e = emps.FirstOrDefault(x => x.ID == v.RepEmployeeID); var c = custs.FirstOrDefault(x => x.ID == v.CustomerID); var r = routes.FirstOrDefault(x => x.ID == v.RouteID);
				return new BoardRow(v.ID, v.RepEmployeeID, e == null ? "" : pick(e.FullName, e.FullNameEn), e?.ProfileImage, c == null ? "" : pick(c.Name, c.NameEn), v.PlannedTime, v.Status,
					v.ArrivedAt, Achieved(v, live), v.Collected, v.Outcome, r == null ? null : pick(r.Name, r.NameEn));
			}).ToList();
		}

		/// A one-off visit added by a manager for one day (no route).
		public async Task<(bool ok, string? error)> AddVisitAsync(int companyId, int repEmployeeId, int customerId, DateTime day, TimeSpan? time, string? user, CancellationToken ct = default)
		{
			if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == repEmployeeId && e.EmpCompanyID == companyId && e.IsActive, ct)) return (false, "Choose an active employee of this company as the rep");
			if (!await _db.Customers.AsNoTracking().AnyAsync(c => c.ID == customerId && c.CompanyID == companyId, ct)) return (false, "Customer not found");
			if (day.Date < DateTime.Today) return (false, "A visit cannot be planned in the past");
			_db.SalesRepVisits.Add(new SalesRepVisit { CompanyID = companyId, RepEmployeeID = repEmployeeId, CustomerID = customerId, VisitDate = day.Date, PlannedTime = time, Seq = 999, CreatedBy = user });
			await _db.SaveChangesAsync(ct);
			return (true, null);
		}

		// ------------------------------------------------------------------ live order values (GAPS §19 1.x)
		/// The value each order still carries: a cancelled order counts for nothing, so the day's achievement and the
		/// performance figures never include it (the visit keeps the figure it was taken at, for history).
		public async Task<Dictionary<int, decimal>> LiveOrderValuesAsync(int companyId, IEnumerable<int> orderIds, CancellationToken ct = default)
		{
			var ids = orderIds.Distinct().ToList();
			if (ids.Count == 0) return new();
			return await _db.SalesOrders.AsNoTracking().Where(o => o.CompanyID == companyId && ids.Contains(o.ID) && o.Status != "Cancelled")
				.Select(o => new { o.ID, o.GrandTotal }).ToDictionaryAsync(o => o.ID, o => o.GrandTotal, ct);
		}

		/// A visit's achievement: its order's live value, or nothing when the order was cancelled (or none was taken).
		public static decimal Achieved(SalesRepVisit v, IReadOnlyDictionary<int, decimal> live) =>
			v.SalesOrderID is int id && live.TryGetValue(id, out var value) ? value : 0m;

		// ------------------------------------------------------------------ rep performance (GAPS §19 PHASE 1: KPIs)
		public sealed record PerfVisit(string Status, int? SalesOrderId, decimal Collected, DateTime Day);
		public sealed record PerfOrder(int Id, decimal Value, int Lines);

		/// One rep's figures for a period.
		/// - Compliance: visits done out of the visits planned for the period.
		/// - Strike rate: visits done that produced a live (not cancelled) order, out of the visits done.
		/// - Lines per order and drop size: over the rep's live orders (taken at a visit or carrying the rep).
		/// - Target: the rep's daily target on each day the rep had visits.
		public sealed record RepPerformance(int RepId, string Rep, string? RepPhoto, int Planned, int Done, int Skipped, int Open,
			int Productive, int Orders, decimal OrderValue, int Lines, decimal Collected, decimal Target, decimal CollectionTarget = 0m)
		{
			public decimal? CollectionAchievement => CollectionTarget <= 0 ? null : Math.Round(Collected / CollectionTarget * 100m, 1);
			public decimal? Compliance => Planned == 0 ? null : Math.Round((decimal)Done / Planned * 100m, 1);
			public decimal? StrikeRate => Done == 0 ? null : Math.Round((decimal)Productive / Done * 100m, 1);
			public decimal? LinesPerOrder => Orders == 0 ? null : Math.Round((decimal)Lines / Orders, 1);
			public decimal? DropSize => Orders == 0 ? null : OrderValue / Orders;
			public decimal? Achievement => Target <= 0 ? null : Math.Round(OrderValue / Target * 100m, 1);
		}

		/// The pure calculation, kept apart from the queries so it can be tested without a database.
		public static RepPerformance Compute(int repId, string rep, string? photo, IReadOnlyList<PerfVisit> visits, IReadOnlyList<PerfOrder> liveOrders, decimal dailyTarget,
			(decimal Sales, decimal Collection)? periodTarget = null)
		{
			var live = liveOrders.Select(o => o.Id).ToHashSet();
			var done = visits.Count(v => v.Status == SalesRepVisit.Done);
			var productive = visits.Count(v => v.Status == SalesRepVisit.Done && v.SalesOrderId is int id && live.Contains(id));
			var days = visits.Select(v => v.Day.Date).Distinct().Count();
			return new RepPerformance(repId, rep, photo, visits.Count, done, visits.Count(v => v.Status == SalesRepVisit.Skipped),
				visits.Count(v => v.Status is SalesRepVisit.Planned or SalesRepVisit.Arrived), productive,
				liveOrders.Count, liveOrders.Sum(o => o.Value), liveOrders.Sum(o => o.Lines), visits.Sum(v => v.Collected),
				periodTarget?.Sales ?? dailyTarget * days, periodTarget?.Collection ?? 0m);
		}

		/// Every rep with visits or orders in the period (or one rep), best achievement first.
		public async Task<List<RepPerformance>> PerformanceAsync(int companyId, DateTime from, DateTime to, int? repEmployeeId, bool ar, CancellationToken ct = default)
		{
			var f = from.Date; var t = to.Date;
			var visits = await _db.SalesRepVisits.AsNoTracking()
				.Where(v => v.CompanyID == companyId && v.VisitDate >= f && v.VisitDate <= t && (repEmployeeId == null || v.RepEmployeeID == repEmployeeId))
				.Select(v => new { v.RepEmployeeID, v.Status, v.SalesOrderID, v.Collected, v.VisitDate }).ToListAsync(ct);
			var visitOrderIds = visits.Where(v => v.SalesOrderID != null).Select(v => v.SalesOrderID!.Value).Distinct().ToList();
			var tEnd = t.AddDays(1);
			// The rep's live orders: those carrying the rep in the period, and those taken at the rep's visits in the period.
			var orders = await _db.SalesOrders.AsNoTracking()
				.Where(o => o.CompanyID == companyId && o.Status != "Cancelled"
					&& ((o.RepEmployeeID != null && (repEmployeeId == null || o.RepEmployeeID == repEmployeeId) && o.OrderDate >= f && o.OrderDate < tEnd)
						|| visitOrderIds.Contains(o.ID)))
				.Select(o => new { o.ID, o.RepEmployeeID, o.GrandTotal, Lines = o.Lines.Count() }).ToListAsync(ct);
			var visitRep = visits.Where(v => v.SalesOrderID != null).GroupBy(v => v.SalesOrderID!.Value).ToDictionary(g => g.Key, g => g.First().RepEmployeeID);
			int? ownerOf(int id, int? rep) => rep ?? (visitRep.TryGetValue(id, out var r) ? r : null);
			var m0 = new DateTime(f.Year, f.Month, 1);
			var monthly = await _db.SalesRepTargets.AsNoTracking()
				.Where(x => x.CompanyID == companyId && x.PeriodMonth >= m0 && x.PeriodMonth <= t && (repEmployeeId == null || x.RepEmployeeID == repEmployeeId))
				.Select(x => new { x.RepEmployeeID, x.PeriodMonth, x.SalesTarget, x.CollectionTarget }).ToListAsync(ct);
			var repIds = visits.Select(v => v.RepEmployeeID).Concat(orders.Select(o => ownerOf(o.ID, o.RepEmployeeID)).Where(r => r != null).Select(r => r!.Value))
				.Concat(monthly.Select(x => x.RepEmployeeID)).Distinct().ToList();
			if (repIds.Count == 0) return new();
			var targets = await _db.SalesRepRoutes.AsNoTracking().Where(r => r.CompanyID == companyId && r.IsActive && repIds.Contains(r.RepEmployeeID))
				.GroupBy(r => r.RepEmployeeID).Select(g => new { g.Key, T = g.Sum(r => r.DailyTarget) }).ToDictionaryAsync(x => x.Key, x => x.T, ct);
			var emps = await _db.Employee.AsNoTracking().Where(e => repIds.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToDictionaryAsync(e => e.ID, ct);
			var list = new List<RepPerformance>();
			foreach (var rep in repIds)
			{
				var e = emps.GetValueOrDefault(rep);
				var name = e == null ? "" : (ar || string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullName : e.FullNameEn!);
				var pv = visits.Where(v => v.RepEmployeeID == rep).Select(v => new PerfVisit(v.Status, v.SalesOrderID, v.Collected, v.VisitDate)).ToList();
				var po = orders.Where(o => ownerOf(o.ID, o.RepEmployeeID) == rep).Select(o => new PerfOrder(o.ID, o.GrandTotal, o.Lines)).ToList();
				var mt = monthly.Where(x => x.RepEmployeeID == rep).ToDictionary(x => x.PeriodMonth.Date, x => new MonthTarget(x.SalesTarget, x.CollectionTarget));
				var daily = targets.GetValueOrDefault(rep);
				list.Add(Compute(rep, name, e?.ProfileImage, pv, po, daily, PeriodTarget(f, t, mt, daily, pv.Select(v => v.Day))));
			}
			return list.OrderByDescending(r => r.Achievement ?? -1).ThenByDescending(r => r.OrderValue).ThenBy(r => r.Rep).ToList();
		}

		// ------------------------------------------------------------------ monthly targets (GAPS §19 PHASE 1)
		public sealed record MonthTarget(decimal Sales, decimal Collection);
		public const string TargetNegative = "A target cannot be below zero";
		public const string TargetTooLarge = "A target cannot be more than 1,000,000,000";
		public const string TargetPastMonth = "A past month's targets stay as they were: choose this month or a later one";
		public const string TargetRepNotFound = "Choose an active employee of this company as the rep";
		public const string TargetNothingToCopy = "Last month has no targets to copy";

		public static string? CheckTarget(decimal value) => value < 0 ? TargetNegative : value > 1_000_000_000m ? TargetTooLarge : null;

		/// A month's targets may be set from the current month on; a past month keeps what it was measured against.
		public static bool IsOpenMonth(DateTime month, DateTime today) => new DateTime(month.Year, month.Month, 1) >= new DateTime(today.Year, today.Month, 1);

		/// The targets for a period, month by month:
		/// - a month with a monthly target counts its share of the month (days of the period in it / days in the month);
		/// - a month without one keeps the old rule: the routes' daily target on each day the rep had visits.
		/// The collection target exists only where a monthly target sets it.
		public static (decimal Sales, decimal Collection) PeriodTarget(DateTime from, DateTime to, IReadOnlyDictionary<DateTime, MonthTarget> monthly,
			decimal dailyTarget, IEnumerable<DateTime> visitDays)
		{
			var f = from.Date; var t = to.Date;
			if (t < f) (f, t) = (t, f);
			var days = visitDays.Select(d => d.Date).Distinct().ToList();
			decimal sales = 0m, collection = 0m;
			for (var m = new DateTime(f.Year, f.Month, 1); m <= t; m = m.AddMonths(1))
			{
				var mEnd = m.AddMonths(1).AddDays(-1);
				var a = f > m ? f : m; var b = t < mEnd ? t : mEnd;
				if (monthly.TryGetValue(m, out var mt))
				{
					var share = (decimal)((b - a).Days + 1) / DateTime.DaysInMonth(m.Year, m.Month);
					sales += mt.Sales * share; collection += mt.Collection * share;
				}
				else sales += dailyTarget * days.Count(d => d >= a && d <= b);
			}
			return (Math.Round(sales, 3, MidpointRounding.AwayFromZero), Math.Round(collection, 3, MidpointRounding.AwayFromZero));
		}

		public sealed record TargetRow(int RepId, string Rep, string? RepPhoto, int Routes, decimal DailyTarget, decimal? Sales, decimal? Collection,
			decimal? LastSalesTarget, decimal LastOrders, decimal LastCollected);
		public sealed record TargetInput(int RepId, decimal Sales, decimal Collection);

		/// The reps for a month: everyone with an active route, everyone with a target this month or last month.
		public async Task<List<TargetRow>> TargetsAsync(int companyId, DateTime month, bool ar, CancellationToken ct = default)
		{
			var m = new DateTime(month.Year, month.Month, 1); var prev = m.AddMonths(-1);
			var routes = await _db.SalesRepRoutes.AsNoTracking().Where(r => r.CompanyID == companyId && r.IsActive)
				.GroupBy(r => r.RepEmployeeID).Select(g => new { g.Key, N = g.Count(), T = g.Sum(r => r.DailyTarget) }).ToDictionaryAsync(x => x.Key, ct);
			var rows = await _db.SalesRepTargets.AsNoTracking().Where(x => x.CompanyID == companyId && (x.PeriodMonth == m || x.PeriodMonth == prev))
				.Select(x => new { x.RepEmployeeID, x.PeriodMonth, x.SalesTarget, x.CollectionTarget }).ToListAsync(ct);
			var ids = routes.Keys.Concat(rows.Select(x => x.RepEmployeeID)).Distinct().ToList();
			if (ids.Count == 0) return new();
			var emps = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == companyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToDictionaryAsync(e => e.ID, ct);
			var last = (await PerformanceAsync(companyId, prev, m.AddDays(-1), null, ar, ct)).ToDictionary(r => r.RepId);
			return ids.Where(emps.ContainsKey).Select(id =>
			{
				var e = emps[id];
				var cur = rows.FirstOrDefault(x => x.RepEmployeeID == id && x.PeriodMonth == m);
				var old = rows.FirstOrDefault(x => x.RepEmployeeID == id && x.PeriodMonth == prev);
				var lp = last.GetValueOrDefault(id);
				var rt = routes.GetValueOrDefault(id);
				return new TargetRow(id, ar || string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullName : e.FullNameEn!, e.ProfileImage,
					rt?.N ?? 0, rt?.T ?? 0m, cur?.SalesTarget, cur?.CollectionTarget, old?.SalesTarget, lp?.OrderValue ?? 0m, lp?.Collected ?? 0m);
			}).OrderBy(r => r.Rep).ToList();
		}

		/// Saves a month's targets in one go: any refusal saves nothing. Errors are keyed by field: "s{rep}" for the
		/// sales target, "c{rep}" for the collection target, "r{rep}" for the rep, "month" for the month.
		/// Both targets at zero removes the rep's month, which falls back to the routes' daily target.
		public async Task<Dictionary<string, string>> SaveTargetsAsync(int companyId, DateTime month, IReadOnlyList<TargetInput> input, DateTime today, string? user, CancellationToken ct = default)
		{
			var errors = new Dictionary<string, string>();
			var m = new DateTime(month.Year, month.Month, 1);
			if (!IsOpenMonth(m, today)) { errors["month"] = TargetPastMonth; return errors; }
			var ids = input.Select(i => i.RepId).Distinct().ToList();
			var valid = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID) && e.EmpCompanyID == companyId && e.IsActive).Select(e => e.ID).ToListAsync(ct);
			foreach (var i in input)
			{
				if (!valid.Contains(i.RepId)) errors["r" + i.RepId] = TargetRepNotFound;
				if (CheckTarget(i.Sales) is string se) errors["s" + i.RepId] = se;
				if (CheckTarget(i.Collection) is string ce) errors["c" + i.RepId] = ce;
			}
			if (errors.Count > 0) return errors;
			var existing = await _db.SalesRepTargets.Where(x => x.CompanyID == companyId && x.PeriodMonth == m && ids.Contains(x.RepEmployeeID)).ToListAsync(ct);
			foreach (var i in input.GroupBy(i => i.RepId).Select(g => g.Last()))
			{
				var row = existing.FirstOrDefault(x => x.RepEmployeeID == i.RepId);
				if (i.Sales == 0m && i.Collection == 0m) { if (row != null) _db.SalesRepTargets.Remove(row); continue; }
				if (row == null)
					_db.SalesRepTargets.Add(new SalesRepTarget { CompanyID = companyId, RepEmployeeID = i.RepId, PeriodMonth = m,
						SalesTarget = i.Sales, CollectionTarget = i.Collection, CreatedBy = user, CreatedAt = DateTime.UtcNow });
				else if (row.SalesTarget != i.Sales || row.CollectionTarget != i.Collection)
				{ row.SalesTarget = i.Sales; row.CollectionTarget = i.Collection; row.UpdatedBy = user; row.UpdatedAt = DateTime.UtcNow; }
			}
			await _db.SaveChangesAsync(ct);
			return errors;
		}

		/// Copies last month's targets to the reps that have none this month. Returns how many were copied.
		public async Task<(int Copied, string? Error)> CopyPreviousTargetsAsync(int companyId, DateTime month, DateTime today, string? user, CancellationToken ct = default)
		{
			var m = new DateTime(month.Year, month.Month, 1); var prev = m.AddMonths(-1);
			if (!IsOpenMonth(m, today)) return (0, TargetPastMonth);
			var have = await _db.SalesRepTargets.AsNoTracking().Where(x => x.CompanyID == companyId && x.PeriodMonth == m).Select(x => x.RepEmployeeID).ToListAsync(ct);
			var from = await _db.SalesRepTargets.AsNoTracking()
				.Where(x => x.CompanyID == companyId && x.PeriodMonth == prev && !have.Contains(x.RepEmployeeID)
					&& _db.Employee.Any(e => e.ID == x.RepEmployeeID && e.EmpCompanyID == companyId && e.IsActive))
				.ToListAsync(ct);
			if (from.Count == 0) return (0, TargetNothingToCopy);
			foreach (var x in from)
				_db.SalesRepTargets.Add(new SalesRepTarget { CompanyID = companyId, RepEmployeeID = x.RepEmployeeID, PeriodMonth = m,
					SalesTarget = x.SalesTarget, CollectionTarget = x.CollectionTarget, CreatedBy = user, CreatedAt = DateTime.UtcNow });
			await _db.SaveChangesAsync(ct);
			return (from.Count, null);
		}
	}
}
