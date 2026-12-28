using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed class HospitalDowntimeStartInput
	{
		/// The ward's clock; null = now. An outage is often recorded after it began.
		public DateTime? At { get; set; }
		public string? Note { get; set; }
	}

	public sealed class HospitalDowntimeEndInput
	{
		/// The ward's clock; null = now.
		public DateTime? At { get; set; }
	}

	public sealed record HospitalDowntimeEpisodeRow(int Id, DateTime StartedAt, DateTime? EndedAt, string? Note, string? StartedBy, string? StartedByEn, string? EndedBy, string? EndedByEn, int ToEnter, int Entered);

	/// One scheduled dose of an outage that is not entered yet.
	public sealed record HospitalReentryDose(int OrderId, int PatientId, string? PatientName, string? PatientNameEn, string Mrn, string? Ward, string? WardEn, string? Bed,
		string Drug, string Dose, string Route, bool Controlled, DateTime DueUtc);

	/// D2: the pure part of the downtime re-entry — which dose times an outage covers, and when a dose may carry the time it
	/// was really given.
	public static class HospitalDowntimeRules
	{
		public const int NoteMax = 300;
		/// How far back an outage may be recorded as having started (a week).
		public const int MaxBackDays = 7;
		public const string NoTable = "The downtime record is not installed in this database yet";
		public const string AlreadyOpen = "An outage is already open";
		public const string NoneOpen = "No outage is open";
		public const string StartInFuture = "An outage cannot start in the future";
		public const string StartTooOld = "An outage is recorded within a week of its start";
		public const string EndBeforeStart = "The outage ends after it starts";
		public const string EndInFuture = "An outage cannot end in the future";
		public const string OverlapsEarlier = "This outage overlaps an earlier one";
		public const string GivenInFuture = "A dose cannot be given in the future";
		public const string GivenOutsideOutage = "The time given is entered only for a dose given during an outage";
		public const string GivenOnlyScheduled = "Only a scheduled ward dose given is entered with its time";
		/// The bedside scan could not be done on paper: the reason the scan log keeps for a dose entered after an outage.
		public const string PaperScan = "Downtime: given from the paper copy";
		public const string FAt = "at", FGivenAt = "givenAt";

		/// Why an outage cannot start then (null = it can).
		public static string? StartRefusal(DateTime startUtc, DateTime nowUtc, bool anOpenOne, DateTime? lastEndUtc)
		{
			if (anOpenOne) return AlreadyOpen;
			if (startUtc > nowUtc.AddMinutes(1)) return StartInFuture;
			if (startUtc < nowUtc.AddDays(-MaxBackDays)) return StartTooOld;
			if (lastEndUtc is DateTime e && startUtc < e) return OverlapsEarlier;
			return null;
		}

		/// Why the open outage cannot end then (null = it can).
		public static string? EndRefusal(DateTime startUtc, DateTime endUtc, DateTime nowUtc)
		{
			if (endUtc > nowUtc.AddMinutes(1)) return EndInFuture;
			if (endUtc <= startUtc) return EndBeforeStart;
			return null;
		}

		/// Whether a time falls inside one of the outages (an open one runs to now).
		public static bool Covers(IEnumerable<(DateTime Start, DateTime? End)> outages, DateTime atUtc, DateTime nowUtc)
			=> outages.Any(o => atUtc >= o.Start && atUtc <= (o.End ?? nowUtc));

		/// Why a dose cannot carry this time given (null = it can): a scheduled dose given, not in the future, inside an outage.
		public static string? GivenAtRefusal(DateTime givenUtc, DateTime? dueUtc, string status, DateTime nowUtc, IEnumerable<(DateTime Start, DateTime? End)> outages)
		{
			if (status != HospitalMarStatus.Given || dueUtc == null) return GivenOnlyScheduled;
			if (givenUtc > nowUtc) return GivenInFuture;
			if (!Covers(outages, givenUtc, nowUtc)) return GivenOutsideOutage;
			return null;
		}

		/// The scheduled doses of these orders due inside the outage (start to end, or to now while it is open), earliest first.
		public static IReadOnlyList<(DateTime DueUtc, HospitalMedOrder Order)> DosesIn(IEnumerable<HospitalMedOrder> orders, DateTime startUtc, DateTime endUtc,
			Func<DateTime, DateTime> toUtc, Func<DateTime, DateTime> toWard)
		{
			var first = toWard(startUtc).Date; var last = toWard(endUtc).Date;
			var days = new List<DateTime>(); for (var d = first; d <= last; d = d.AddDays(1)) days.Add(d);
			return orders.Where(o => !o.AsNeeded && !HospitalInfusionRules.IsContinuous(o))
				.SelectMany(o =>
				{
					var h = HospitalNursingRules.DoseHours(o);
					return days.SelectMany(d => HospitalNursingRules.DosesOn(d, h, o.StartAt, o.StoppedAt, toUtc)).Where(t => t >= startUtc && t <= endUtc).Select(t => (t, o));
				})
				.OrderBy(x => x.t).ThenBy(x => x.o.Drug).ToList();
		}
	}

	/// D2: the outages and their re-entry checklist. Managers record an outage's start and end on the downtime screen; the
	/// wards then enter what they gave from the paper copy, and the checklist shows every scheduled dose still not entered.
	public sealed class HospitalDowntimeReentryService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalDowntimeReentryService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;
		private IQueryable<HospitalDowntimeEpisode> Rows(int co) => _db.Set<HospitalDowntimeEpisode>().Where(x => x.CompanyId == co);
		private static DateTime FromWard(DateTime? ward, DateTime nowUtc) => ward is DateTime w ? HospitalNursingService.WardToUtc(DateTime.SpecifyKind(w, DateTimeKind.Unspecified)) : nowUtc;

		/// The company's outages (start, end), for the dose rule. No table yet = none.
		public async Task<List<(DateTime Start, DateTime? End)>> OutagesAsync(int companyId, CancellationToken ct = default)
		{
			try { return (await Rows(companyId).AsNoTracking().Select(x => new { x.StartedAt, x.EndedAt }).ToListAsync(ct)).Select(x => (x.StartedAt, x.EndedAt)).ToList(); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		public async Task<HospitalResult> StartAsync(BusinessContext ctx, HospitalDowntimeStartInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct) || employeeId is not int me) return HospitalResult.Fail("forbidden");
			var start = FromWard(input.At, nowUtc);
			try
			{
				bool open = await Rows(ctx.CompanyId).AnyAsync(x => x.EndedAt == null, ct);
				var lastEnd = await Rows(ctx.CompanyId).Where(x => x.EndedAt != null).MaxAsync(x => (DateTime?)x.EndedAt, ct);
				if (HospitalDowntimeRules.StartRefusal(start, nowUtc, open, lastEnd) is string why) return HospitalResult.FailAt(HospitalDowntimeRules.FAt, why);
				var row = new HospitalDowntimeEpisode { CompanyId = ctx.CompanyId, StartedAt = start, Note = Clip(input.Note), StartedByEmployeeId = me };
				_db.Add(row);
				try { await _db.SaveChangesAsync(ct); }
				catch (DbUpdateException) { _db.Entry(row).State = EntityState.Detached; return HospitalResult.FailAt(HospitalDowntimeRules.FAt, HospitalDowntimeRules.AlreadyOpen); }
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalDowntimeRules.NoTable); }
		}

		public async Task<HospitalResult> EndAsync(BusinessContext ctx, HospitalDowntimeEndInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct) || employeeId is not int me) return HospitalResult.Fail("forbidden");
			var end = FromWard(input.At, nowUtc);
			try
			{
				var open = await Rows(ctx.CompanyId).AsNoTracking().Where(x => x.EndedAt == null).Select(x => new { x.ID, x.StartedAt }).FirstOrDefaultAsync(ct);
				if (open == null) return HospitalResult.Fail(HospitalDowntimeRules.NoneOpen);
				if (HospitalDowntimeRules.EndRefusal(open.StartedAt, end, nowUtc) is string why) return HospitalResult.FailAt(HospitalDowntimeRules.FAt, why);
				// conditional: two managers ending it at once cannot both land
				int n = await Rows(ctx.CompanyId).Where(x => x.ID == open.ID && x.EndedAt == null)
					.ExecuteUpdateAsync(u => u.SetProperty(x => x.EndedAt, end).SetProperty(x => x.EndedByEmployeeId, me), ct);
				return n == 1 ? HospitalResult.Success(open.ID) : HospitalResult.Fail(HospitalDowntimeRules.NoneOpen);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(HospitalDowntimeRules.NoTable); }
		}

		/// The latest outages, newest first, each with its doses still to enter and those entered with their time.
		public async Task<List<HospitalDowntimeEpisodeRow>> ListAsync(int companyId, int take, DateTime nowUtc, CancellationToken ct = default)
		{
			try
			{
				var rows = await (from x in Rows(companyId).AsNoTracking()
								  join s in _db.Employee.AsNoTracking() on x.StartedByEmployeeId equals s.ID
								  join e0 in _db.Employee.AsNoTracking() on x.EndedByEmployeeId equals (int?)e0.ID into ee
								  from e in ee.DefaultIfEmpty()
								  orderby x.StartedAt descending, x.ID descending
								  select new { x, s.FullName, s.FullNameEn, EName = e == null ? null : e.FullName, ENameEn = e == null ? null : e.FullNameEn }).Take(take).ToListAsync(ct);
				var list = new List<HospitalDowntimeEpisodeRow>();
				foreach (var r in rows)
				{
					var end = r.x.EndedAt ?? nowUtc;
					int toEnter = (await ChecklistAsync(companyId, r.x.StartedAt, end, ct)).Count;
					int entered = await _db.Set<HospitalMarEntry>().AsNoTracking().CountAsync(m => m.CompanyId == companyId && m.GivenAt != null && m.GivenAt >= r.x.StartedAt && m.GivenAt <= end, ct);
					list.Add(new(r.x.ID, r.x.StartedAt, r.x.EndedAt, r.x.Note, r.FullName, r.FullNameEn, r.EName, r.ENameEn, toEnter, entered));
				}
				return list;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new(); }
		}

		public async Task<HospitalDowntimeEpisode?> FindAsync(int companyId, int id, CancellationToken ct = default)
		{
			try { return await Rows(companyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return null; }
		}

		/// The checklist a nurse opens: a restricted file keeps its number, bed and doses, its name reads "Restricted file".
		public async Task<List<HospitalReentryDose>> ChecklistAsync(BusinessContext ctx, DateTime startUtc, DateTime endUtc, CancellationToken ct = default)
		{
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			return (await ChecklistAsync(ctx.CompanyId, startUtc, endUtc, ct))
				.Select(d => mask.Hides(d.PatientId) ? d with { PatientName = mask.Name(d.PatientId, d.PatientName ?? ""), PatientNameEn = mask.NameEn(d.PatientId, d.PatientNameEn ?? "") } : d).ToList();
		}

		/// Every scheduled ward dose due inside the outage with no answer recorded yet (given, held or missed), earliest first,
		/// with the patient and, while the stay lasts, the ward and bed. Names unmasked: counts only, or through the overload above.
		public async Task<List<HospitalReentryDose>> ChecklistAsync(int companyId, DateTime startUtc, DateTime endUtc, CancellationToken ct = default)
		{
			var orders = await _db.Set<HospitalMedOrder>().AsNoTracking()
				.Where(o => o.CompanyId == companyId && o.AdmissionId != null && !o.AsNeeded && o.RateMlH == null && o.StartAt <= endUtc && (o.StoppedAt == null || o.StoppedAt > startUtc))
				.ToListAsync(ct);
			if (orders.Count == 0) return new();
			var due = HospitalDowntimeRules.DosesIn(orders, startUtc, endUtc, HospitalNursingService.WardToUtc, HospitalNursingService.UtcToWard);
			if (due.Count == 0) return new();
			var ids = orders.Select(o => o.ID).ToList();
			var answered = (await _db.Set<HospitalMarEntry>().AsNoTracking().Where(m => m.CompanyId == companyId && ids.Contains(m.OrderId) && m.DueAt != null && m.DueAt >= startUtc && m.DueAt <= endUtc)
				.Select(m => new { m.OrderId, m.DueAt }).ToListAsync(ct)).Select(m => (m.OrderId, m.DueAt!.Value)).ToHashSet();
			var open = due.Where(d => !answered.Contains((d.Order.ID, d.DueUtc))).ToList();
			if (open.Count == 0) return new();
			var pids = open.Select(d => d.Order.PatientId).Distinct().ToList();
			var pats = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == companyId && pids.Contains(p.ID)).ToDictionaryAsync(p => p.ID, p => new { p.Name, p.NameEn, p.Mrn }, ct);
			var adm = open.Select(d => d.Order.AdmissionId!.Value).Distinct().ToList();
			var beds = (await (from st in _db.HospitalBedStays.AsNoTracking()
							   join b in _db.HospitalBeds.AsNoTracking() on st.BedId equals b.ID
							   join r in _db.HospitalRooms.AsNoTracking() on st.RoomId equals r.ID
							   join w in _db.HospitalWards.AsNoTracking() on r.WardId equals w.ID
							   where st.CompanyId == companyId && st.EndedAt == null && adm.Contains(st.AdmissionId)
							   select new { st.AdmissionId, Bed = b.Code, w.Name, w.NameEn }).ToListAsync(ct))
				.GroupBy(x => x.AdmissionId).ToDictionary(g => g.Key, g => g.First());
			return open.Where(d => pats.ContainsKey(d.Order.PatientId)).Select(d =>
			{
				var p = pats[d.Order.PatientId]; beds.TryGetValue(d.Order.AdmissionId!.Value, out var b);
				return new HospitalReentryDose(d.Order.ID, d.Order.PatientId, p.Name, p.NameEn, p.Mrn, b?.Name, b?.NameEn, b?.Bed, d.Order.Drug, d.Order.Dose, d.Order.Route, d.Order.Controlled, d.DueUtc);
			}).ToList();
		}

		private static string? Clip(string? s) => string.IsNullOrWhiteSpace(s) ? null : (s.Trim().Length > HospitalDowntimeRules.NoteMax ? s.Trim()[..HospitalDowntimeRules.NoteMax] : s.Trim());
	}
}
