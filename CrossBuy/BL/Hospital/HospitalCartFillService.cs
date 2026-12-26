using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H138 — the unit-dose cart fill (see HospitalCartFill).
	//   · PREVIEW: for one ward and a 24-hour window, one line per active medication order of every patient in a bed of
	//     that ward. Each line carries:
	//       - the doses due in the window (the nursing schedule's own DosesOn); an as-needed order gets a supply of 2;
	//       - the units per dose (the written dose against the formulary's strength; "check" when they cannot be matched);
	//       - what the line does: filled, from the cabinet (the ward's supply unit holds a par for it), not stocked,
	//         already on its way, no dose due, or short (the pharmacy store cannot cover it).
	//   · FILL: every line to fill becomes a medication delivery (H21), reviewed and prepared at once. The stock leaves
	//     FEFO there, and the charge comes with the MAR. A line whose preparation fails is cancelled; the others go on.
	//     One HospitalCartFill row records the fill.
	//   · SQL-151: a CONTINUOUS INFUSION is filled in bags - the volume its rate runs through the window, less what the
	//     running bag still holds and the bags already sent and not started, over what one bag gives before it is
	//     changed (all of it, or the hours a bag may hang). Rounded up by default; whole bags only if the pharmacy chose
	//     so. One delivery per bag: each Start on the ward takes one and charges one. Nothing for a bag paused past its
	//     hang time (Held), nothing past the doctor's stop, and a red line when the order has no bag volume.
	// No stock rule lives here: the delivery path issues, charges and returns.
	// ==========================================================================================

	public static class HospitalCartLineState
	{
		public const string Fill = "Fill", Cabinet = "Cabinet", NotStocked = "NotStocked", OnItsWay = "OnItsWay", NoDose = "NoDose", Short = "Short";
		/// SQL-151: an infusion paused past its hang time (no bag: it is to be ended); its bags already cover the window;
		/// the order has no bag volume (red: the bags cannot be counted).
		public const string Held = "Held", OnWard = "OnWard", NoBagVolume = "NoBagVolume";
		/// A "continuous" infusion whose bag runs through in under an hour looks like an intermittent dose written with a rate
		/// (an antibiotic over 30 minutes): it is not filled - 48 bags a day - but said in red, for the order to be checked.
		public const string CheckOrder = "CheckOrder";
	}

	public sealed record HospitalCartLine(int AdmissionId, int PatientId, string PatientName, string? PatientNameEn, string Mrn, string? Photo, string Bed,
		int OrderId, string Drug, string Dose, string Route, string? Hours, bool AsNeeded, bool Controlled, int? ItemId, string? DrugShown,
		int Doses, decimal UnitsPerDose, bool UnitsExact, decimal Units, string State, int Bags = 0, decimal? BagMl = null, int? AfterRunningMin = null);

	/// SQL-151: a continuous infusion's bags for one fill, the volume of one bag, and the line's state.
	/// AfterRunningMin: when a running bag covers part of the window, the minutes left after it ends - what the bags sent
	/// now cover (a short tail still sends a whole bag, the round-up rule; the pharmacist sees why).
	public sealed record HospitalInfusionBags(int Bags, decimal? BagMl, string State, int? AfterRunningMin = null);

	public sealed record HospitalCartItemTotal(int ItemId, string Code, string Name, string? NameEn, decimal Units, decimal InStore);

	public sealed record HospitalCartPreview(int WardId, string WardName, string? WardNameEn, DateTime WindowStart, DateTime WindowEnd,
		IReadOnlyList<HospitalCartLine> Lines, IReadOnlyList<HospitalCartItemTotal> Totals, HospitalCartFill? LastFill, bool HasCabinet);

	public sealed record HospitalCartFillResult(int FillId, int Deliveries, int Skipped, IReadOnlyList<string> Problems);

	public static class HospitalCartFillRules
	{
		/// The supply of an as-needed order for one fill.
		public const int AsNeededDoses = 2;

		/// SQL-151: the bags of one continuous infusion on their way are capped at what this many hours need.
		public const int CapWindowHours = 48;
		public const string TooManyBags = "This infusion already has {0} bags on their way: enough for 48 hours";
		/// The station's «ask for the next bag»: one request at a time, for a continuous infusion only.
		public const string NextBagAsked = "The next bag is already asked for: {0}";
		public const string NotAnInfusion = "Only a continuous infusion's next bag is asked for here";

		/// A bag that runs through in under this many hours looks like an intermittent dose (Primary 2026-12-25).
		public const decimal ShortBagHours = 1m;

		/// Whether a continuous order's bag runs through in under an hour.
		public static bool ShortBag(HospitalMedOrder o) => o.RateMlH is decimal r && r > 0 && BagMl(o) is decimal b && b / r < ShortBagHours;

		/// SQL-151: the volume of one bag - the volume to be infused, else the bag the drug is mixed in; null when neither.
		public static decimal? BagMl(HospitalMedOrder o) => o.VtbiMl is decimal v && v > 0 ? v : o.ConcVolumeMl is decimal c && c > 0 ? c : null;

		/// What one bag gives before it is changed: all of it, or what runs in the hours a bag may hang.
		public static decimal UsefulMl(decimal bagMl, decimal rateMlH, int hangHours) => Math.Min(bagMl, rateMlH * hangHours);

		/// A line's state, in one order (HospitalInfusionFillTests pins it): first what is wrong with the ORDER, wherever the
		/// drug comes from - a bag that runs through in under an hour, no bag volume, a bag paused past its hang time; then
		/// where it comes from - not stocked, the ward's cabinet; then an infusion's own count (its bags cover the window, no
		/// dose) or a dose order's delivery already on its way; then no dose, the store short, or filled.
		public static string LineState(bool stocked, string? infusionState, bool inCabinet, bool onItsWay, int doses, bool storeCovers)
		{
			if (infusionState is HospitalCartLineState.CheckOrder or HospitalCartLineState.NoBagVolume or HospitalCartLineState.Held) return infusionState;
			if (!stocked) return HospitalCartLineState.NotStocked;
			if (inCabinet) return HospitalCartLineState.Cabinet;
			if (infusionState != null && infusionState != HospitalCartLineState.Fill) return infusionState;
			if (infusionState == null && onItsWay) return HospitalCartLineState.OnItsWay;
			if (doses == 0) return HospitalCartLineState.NoDose;
			return storeCovers ? HospitalCartLineState.Fill : HospitalCartLineState.Short;
		}

		/// SQL-151: the units of the item one BAG takes - the drug amount mixed in it (50 mg in 50 mL) when the order names it,
		/// else the written dose, which for a mL/h order is the bag's content (1000 mL, 1 g).
		public static (decimal Units, bool Exact) UnitsPerBag(HospitalMedOrder o, decimal? strength, string? strengthUnit) =>
			o.ConcAmount is decimal a && a > 0 && !string.IsNullOrWhiteSpace(o.ConcUnit)
				? UnitsPerDose(a.ToString("0.####", CultureInfo.InvariantCulture) + " " + o.ConcUnit, strength, strengthUnit)
				: UnitsPerDose(o.Dose, strength, strengthUnit);

		/// The open bag deliveries one continuous infusion may have: the bags 48 hours need (at least one).
		public static int MaxOpenBags(HospitalMedOrder o, int hangHours) =>
			o.RateMlH is decimal r && r > 0 && BagMl(o) is decimal b ? Math.Max(1, (int)Math.Ceiling(r * CapWindowHours / UsefulMl(b, r, hangHours))) : 1;

		/// SQL-151: the bags a continuous infusion needs in [fromUtc, toUtc): its rate over the window (cut at the doctor's
		/// stop), less what the running (or briefly paused) bag covers until it is changed, less the bags already waiting;
		/// over one bag's useful volume; rounded up, or whole bags only; never past the 48-hour cap.
		public static HospitalInfusionBags InfusionBags(HospitalMedOrder o, HospitalInfusionNow now, DateTime fromUtc, DateTime toUtc, DateTime nowUtc,
			int waitingBags, int hangHours, bool wholeBagsOnly)
		{
			if (o.RateMlH is not decimal rate || rate <= 0 || BagMl(o) is not decimal bag) return new(0, null, HospitalCartLineState.NoBagVolume);
			if (bag / rate < ShortBagHours) return new(0, bag, HospitalCartLineState.CheckOrder);
			if (o.StoppedAt is DateTime stop && stop < toUtc) toUtc = stop;
			if (toUtc <= fromUtc) return new(0, bag, HospitalCartLineState.NoDose);
			if (now.State == HospitalInfusionState.Paused && HospitalInfusionRules.HangsTooLong(now, nowUtc, hangHours)) return new(0, bag, HospitalCartLineState.Held);
			decimal useful = UsefulMl(bag, rate, hangHours), span = (decimal)(toUtc - fromUtc).TotalHours, covered = 0;
			if (now.Since is DateTime s && (now.State == HospitalInfusionState.Running || now.State == HospitalInfusionState.Paused))
			{
				var change = s.AddHours(hangHours);
				if (now.State == HospitalInfusionState.Running && now.EndsAt is DateTime e && e < change) change = e;
				covered = Math.Clamp((decimal)(change - fromUtc).TotalHours, 0, span);
			}
			decimal need = Math.Round(rate * (span - covered) - waitingBags * useful, 2);
			int bags = need <= 0 ? 0 : (int)(wholeBagsOnly ? Math.Floor(need / useful) : Math.Ceiling(need / useful));
			bags = Math.Min(bags, Math.Max(0, MaxOpenBags(o, hangHours) - waitingBags));
			return new(bags, bag, bags > 0 ? HospitalCartLineState.Fill : covered > 0 || waitingBags > 0 ? HospitalCartLineState.OnWard : HospitalCartLineState.NoDose,
				bags > 0 && covered > 0 ? (int)Math.Round((span - covered) * 60m, MidpointRounding.AwayFromZero) : null);
		}

		private static readonly Regex DoseText = new(@"^\s*(\d+(?:[.,]\d+)?)\s*([^\d\s].*)?$", RegexOptions.Compiled);

		/// The dose's quantity in a base unit (mg for mass, IU, mL), or null when it cannot be read.
		public static (decimal Value, string Base)? Measure(decimal value, string? unit)
		{
			var u = (unit ?? "").Trim().ToLowerInvariant();
			return u switch
			{
				"mg" or "ملغ" or "مجم" or "ملجم" => (value, "mg"),
				"g" or "gm" or "جم" or "غ" or "جرام" => (value * 1000, "mg"),
				"mcg" or "µg" or "ug" or "مكجم" or "ميكروجرام" => (value / 1000, "mg"),
				"iu" or "unit" or "units" or "وحدة" or "وحدات" => (value, "IU"),
				"ml" or "مل" => (value, "mL"),
				_ when HospitalDrugSafetyRules.LitreWords.Contains(u) => (value * 1000, "mL"),
				_ => null,
			};
		}

		/// Units of the item one dose takes: the written dose over the item's strength, rounded up to a half unit. Exact
		/// only when both are read in the same base unit; otherwise one unit, to be checked.
		public static (decimal Units, bool Exact) UnitsPerDose(string? dose, decimal? strength, string? strengthUnit)
		{
			var m = DoseText.Match(HospitalDrugSafetyRules.NormalizeDigits(dose));
			if (!m.Success || strength is not decimal s || s <= 0) return (1, false);
			var d = Measure(decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture), m.Groups[2].Value);
			var st = Measure(s, strengthUnit);
			if (d == null || st == null || d.Value.Base != st.Value.Base) return (1, false);
			var ratio = d.Value.Value / st.Value.Value;
			return (Math.Max(0.5m, Math.Ceiling(ratio * 2) / 2), true);
		}

		/// The scheduled doses of an order inside [start, end), over the ward days the window touches.
		public static int DosesIn(IReadOnlyList<int> hours, DateTime orderStartUtc, DateTime? stoppedUtc, DateTime startUtc, DateTime endUtc, Func<DateTime, DateTime> wardToUtc, Func<DateTime, DateTime> utcToWard)
		{
			int n = 0;
			for (var day = utcToWard(startUtc).Date; wardToUtc(day) < endUtc; day = day.AddDays(1))
				n += HospitalNursingRules.DosesOn(day, hours, orderStartUtc, stoppedUtc, wardToUtc).Count(t => t >= startUtc && t < endUtc);
			return n;
		}
	}

	public sealed class HospitalCartFillService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalMedRoutingService _routing;
		private readonly HospitalPharmacyService _pharmacy;

		public HospitalCartFillService(CrossDbContext db, IHospitalAccessService access, HospitalMedRoutingService routing, HospitalPharmacyService pharmacy)
		{ _db = db; _access = access; _routing = routing; _pharmacy = pharmacy; }

		public async Task<IReadOnlyList<(int Id, string Code, string Name, string? NameEn, int Patients)>> WardsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var wards = await _db.HospitalWards.AsNoTracking().Where(w => w.CompanyId == ctx.CompanyId && w.IsActive).OrderBy(w => w.Code).Select(w => new { w.ID, w.Code, w.Name, w.NameEn }).ToListAsync(ct);
			var counts = await (from s in _db.HospitalBedStays.AsNoTracking()
								join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
								where s.CompanyId == ctx.CompanyId && s.EndedAt == null
								group s by r.WardId into g select new { WardId = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.WardId, x => x.N, ct);
			return wards.Select(w => (w.ID, w.Code, w.Name, w.NameEn, counts.GetValueOrDefault(w.ID))).ToList();
		}

		public async Task<HospitalCartPreview?> PreviewAsync(BusinessContext ctx, int wardId, DateTime startUtc, CancellationToken ct = default, DateTime? nowUtc = null)
		{
			var ward = await _db.HospitalWards.AsNoTracking().FirstOrDefaultAsync(w => w.ID == wardId && w.CompanyId == ctx.CompanyId, ct);
			if (ward == null) return null;
			var endUtc = startUtc.AddHours(24);
			var here = await (from s in _db.HospitalBedStays.AsNoTracking()
							  join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
							  join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							  join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
							  join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							  where s.CompanyId == ctx.CompanyId && s.EndedAt == null && r.WardId == wardId && a.Status == HospitalAdmissionStatus.Active && p.CompanyId == ctx.CompanyId
							  orderby b.Code
							  select new { s.AdmissionId, PatientId = p.ID, p.Name, p.NameEn, p.Mrn, p.PhotoPath, Bed = b.Code }).ToListAsync(ct);
			var admissions = here.Select(h => h.AdmissionId).ToList();
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // the cart fill: a restricted file keeps its bed and number
			var orders = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.AdmissionId != null && admissions.Contains(o.AdmissionId.Value) && o.Status == HospitalMedOrderStatus.Active)   // sg93: a ward's cart: ward orders only
				.OrderBy(o => o.ID).ToListAsync(ct);
			var orderIds = orders.Select(o => o.ID).ToList();
			var onItsWay = (await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && orderIds.Contains(d.MedOrderId) && d.CancelledAt == null && d.Stage < HospitalMedStage.Administered)
				.Select(d => d.MedOrderId).ToListAsync(ct)).ToHashSet();
			var itemIds = orders.Where(o => o.ItemId != null).Select(o => o.ItemId!.Value).Distinct().ToList();
			var drugs = await HospitalDrugMasterService.LookupAsync(_db, ctx.CompanyId, itemIds, ct);
			// the ward's cabinet: the supply unit kept for this ward, and the medicines it holds a par for
			var unitIds = await _db.Set<HospitalSupplyUnit>().AsNoTracking().Where(u => u.CompanyId == ctx.CompanyId && u.IsActive && u.WardId == wardId).Select(u => u.ID).ToListAsync(ct);
			var cabinet = (await _db.Set<HospitalSupplyPar>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && unitIds.Contains(p.UnitId)).Select(p => p.ItemId).ToListAsync(ct)).ToHashSet();
			var settings = await _pharmacy.SettingsAsync(ctx, ct);
			var store = settings.WarehouseId;
			// SQL-151: the continuous infusions - where each stands, its bags already sent and not started, the hang hours
			var nowAt = nowUtc ?? DateTime.UtcNow;
			var nursing = new HospitalNursingService(_db, _access);
			var infusions = await nursing.InfusionsNowAsync(ctx, orders, nowAt, ct);
			var contIds = infusions.Keys.ToList();
			var openBags = contIds.Count == 0 ? new Dictionary<int, int>() : await _db.Set<HospitalMedDelivery>().AsNoTracking()
				.Where(d => d.CompanyId == ctx.CompanyId && contIds.Contains(d.MedOrderId) && d.CancelledAt == null && d.Stage < HospitalMedStage.Administered)
				.GroupBy(d => d.MedOrderId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
			int hang = contIds.Count == 0 ? HospitalInfusionRules.DefaultHangHours : await nursing.BagHangHoursAsync(ctx, ct);
			bool whole = settings.InfusionFillWholeBags == true;
			var inStore = store is not int wh ? new Dictionary<int, decimal>() : await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == ctx.CompanyId && b.WarehouseId == wh && itemIds.Contains(b.ItemId))
				.GroupBy(b => b.ItemId).Select(g => new { g.Key, Q = g.Sum(x => x.QtyOnHand) }).ToDictionaryAsync(x => x.Key, x => x.Q, ct);

			var lines = new List<HospitalCartLine>();
			var left = new Dictionary<int, decimal>(inStore);
			foreach (var h in here)
				foreach (var o in orders.Where(o => o.AdmissionId == h.AdmissionId))
				{
					var dm = o.ItemId is int iid ? drugs.GetValueOrDefault(iid) : null;
					var bags = infusions.TryGetValue(o.ID, out var inow)
						? HospitalCartFillRules.InfusionBags(o, inow, startUtc, endUtc, nowAt, openBags.GetValueOrDefault(o.ID), hang, whole) : null;
					int doses = bags != null ? bags.Bags : o.AsNeeded ? HospitalCartFillRules.AsNeededDoses
						: HospitalCartFillRules.DosesIn(HospitalNursingRules.DoseHours(o), o.StartAt, o.StoppedAt, startUtc, endUtc, HospitalNursingService.WardToUtc, HospitalNursingService.UtcToWard);
					var (per, exact) = bags != null ? HospitalCartFillRules.UnitsPerBag(o, dm?.Strength, dm?.StrengthUnit) : HospitalCartFillRules.UnitsPerDose(o.Dose, dm?.Strength, dm?.StrengthUnit);
					decimal units = doses * per;
					string state = HospitalCartFillRules.LineState(o.ItemId != null, bags?.State, o.ItemId is int ci && cabinet.Contains(ci), onItsWay.Contains(o.ID), doses,
						o.ItemId is int si && left.GetValueOrDefault(si) >= units);
					if (state == HospitalCartLineState.Fill) left[o.ItemId!.Value] = left.GetValueOrDefault(o.ItemId!.Value) - units;
					lines.Add(new HospitalCartLine(h.AdmissionId, h.PatientId, mask.Name(h.PatientId, h.Name), h.NameEn == null ? null : mask.NameEn(h.PatientId, h.NameEn), h.Mrn, mask.Detail(h.PatientId, h.PhotoPath), h.Bed, o.ID, o.Drug, o.Dose, o.Route, o.Hours, o.AsNeeded, o.Controlled,
						o.ItemId, HospitalDrugRules.Shown(dm), doses, per, exact, units, state, bags?.Bags ?? 0, bags?.BagMl, bags?.AfterRunningMin));
				}
			var fillItems = lines.Where(l => l.State == HospitalCartLineState.Fill && l.ItemId != null).GroupBy(l => l.ItemId!.Value).ToList();
			var ids = fillItems.Select(g => g.Key).ToList();
			var items = await _db.Items.AsNoTracking().Where(i => ids.Contains(i.ID) && i.CompanyID == ctx.CompanyId).ToDictionaryAsync(i => i.ID, ct);
			var totals = fillItems.Where(g => items.ContainsKey(g.Key)).Select(g => new HospitalCartItemTotal(g.Key, items[g.Key].ItemCode, items[g.Key].Name, items[g.Key].NameEn, g.Sum(l => l.Units), inStore.GetValueOrDefault(g.Key)))
				.OrderBy(t => t.Code).ToList();
			HospitalCartFill? last = null;
			try { last = await _db.Set<HospitalCartFill>().AsNoTracking().Where(f => f.CompanyId == ctx.CompanyId && f.WardId == wardId).OrderByDescending(f => f.DoneAt).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { }   // the slice not yet applied
			return new HospitalCartPreview(ward.ID, ward.Name, ward.NameEn, startUtc, endUtc, lines, totals, last, unitIds.Count > 0);
		}

		/// Fills the cart: a reviewed, prepared delivery per line to fill. Each line is its own act: one that fails is
		/// cancelled and reported, the others are sent.
		public async Task<(HospitalResult Result, HospitalCartFillResult? Fill)> FillAsync(BusinessContext ctx, int wardId, DateTime startUtc, int? employeeId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct)) return (HospitalResult.Fail("forbidden"), null);
			var p = await PreviewAsync(ctx, wardId, startUtc, ct, nowUtc);
			if (p == null) return (HospitalResult.Fail("not_found"), null);
			var todo = p.Lines.Where(l => l.State == HospitalCartLineState.Fill).ToList();
			if (todo.Count == 0) return (HospitalResult.Fail("Nothing on this ward is due to be filled"), null);
			int sent = 0; decimal units = 0; var problems = new List<string>(); var linesOk = new HashSet<int>();
			// SQL-151: a continuous infusion's line is one delivery per bag; any other line one delivery
			foreach (var (l, qty) in todo.SelectMany(l => l.Bags > 0 && l.BagMl != null ? Enumerable.Repeat((l, l.UnitsPerDose), l.Bags) : new[] { (l, l.Units) }))
			{
				var made = await _routing.CreateAsync(ctx, new HospitalMedDeliveryInput { MedOrderId = l.OrderId, Priority = HospitalMedPriority.Routine, Via = HospitalMedVia.Porter, Quantity = qty }, employeeId, nowUtc, ct);
				if (!made.Ok) { problems.Add(l.Drug + ": " + made.Error); continue; }
				var id = made.Id!.Value;
				var verified = await _routing.StepAsync(ctx, id, new HospitalMedStepInput { Stage = HospitalMedStage.Verified }, employeeId, userId, nowUtc, ct);
				var prepared = verified.Ok ? await _routing.StepAsync(ctx, id, new HospitalMedStepInput { Stage = HospitalMedStage.Prepared }, employeeId, userId, nowUtc, ct) : verified;
				if (!prepared.Ok)
				{
					await _routing.CancelAsync(ctx, id, "Cart fill: " + (prepared.Error ?? ""), employeeId, userId, nowUtc, ct);   // never left half-way
					problems.Add(l.Drug + ": " + prepared.Error);
					continue;
				}
				sent++; units += qty; linesOk.Add(l.OrderId);   // one line per order
			}
			var nos = await _db.Set<HospitalCartFill>().Where(f => f.CompanyId == ctx.CompanyId).Select(f => f.FillNo).ToListAsync(ct);
			var fill = new HospitalCartFill
			{
				CompanyId = ctx.CompanyId, FillNo = HospitalDentalPracticeRules.NextNo(nos, "CF-", 6), WardId = wardId, WindowStart = p.WindowStart, WindowEnd = p.WindowEnd,
				Patients = todo.Select(l => l.PatientId).Distinct().Count(), Deliveries = sent, Units = units, Skipped = p.Lines.Count - linesOk.Count, DoneAt = nowUtc, DoneByEmployeeId = employeeId,
			};
			_db.Add(fill);
			await _db.SaveChangesAsync(ct);
			return (HospitalResult.Success(fill.ID), new HospitalCartFillResult(fill.ID, sent, p.Lines.Count - linesOk.Count, problems));
		}
	}
}
