using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H21 — medication routing: an inpatient order (H14) carried to the bedside in six stamped steps.
	//
	//   · Raised by the pharmacy (`pharmacy`) for an active order: priority, how it travels, how many units.
	//   · Verified, prepared and dispatched by the pharmacy; received and administered by the ward (`admit`).
	//   · Preparing issues the stock from the pharmacy store (the warehouse of H10's settings) through the
	//     inventory's single stock writer (IStockService — nearest expiry first, the cost posted to the category's
	//     cost of goods). From the ward cabinet the ward's receipt issues it instead (prepare and dispatch are not
	//     needed). A drug the pharmacy does not stock is tracked, never issued nor charged.
	//   · Administering needs the wristband scan, writes the dose through H14's MAR (RecordAsync — its rules, its
	//     witness, its one-answer-per-dose index) and adds the charge to the STAY's bill at the patient's price.
	//   · Every step is conditional on the stage it starts from, in one transaction: two hands cannot both do it.
	//   · H131: cancelling a dose the store issued but nobody gave returns it to the store it left, movement by movement
	//     (the same batch, quantity and cost, the cost back off cost of goods), in the cancel's own transaction.
	//   · Not here yet:
	//     and the ward cabinet as a store of its own (it issues from the pharmacy store).
	// ==========================================================================================

	public sealed class HospitalMedDeliveryInput
	{
		public int MedOrderId { get; set; }
		public string Priority { get; set; } = HospitalMedPriority.Routine;
		public string? Via { get; set; }
		public decimal Quantity { get; set; }
	}

	public sealed class HospitalMedStepInput
	{
		public byte Stage { get; set; }
		public int? WitnessEmployeeId { get; set; }
		public string? Wristband { get; set; }
		/// Batch 2a: the medicine pack scanned at the bedside, or why the scan could not be made (H205's rule, via the MAR).
		public string? Pack { get; set; }
		public string? ScanOverride { get; set; }
		/// SQL-135: why the dose is given late, when the hospital asks for it.
		public string? LateReason { get; set; }
	}

	public sealed record HospitalMedPerson(int Id, string Name, string NameEn, string? Photo);

	public sealed record HospitalMedStep(byte Stage, DateTime? At, HospitalMedPerson? By, bool Skipped);

	public sealed record HospitalMedDeliveryRow(HospitalMedDelivery Delivery, string Drug, string Dose, string Route, bool Controlled, bool Stocked,
		int PatientId, string PatientName, string PatientNameEn, string Mrn, string? PatientPhoto, string? Bed, IReadOnlyList<HospitalMedStep> Steps, bool Late,
		string? DrugEn = null,   // batch 2d: the stocked item's English name, for the English screen (the order keeps the text as written)
		HospitalMedChartEntry? ChartEntry = null,   // sg101: a dose the chart already holds that this received delivery may be closed on
		HospitalMedAllergy? Allergy = null);   // sg110: the recorded allergies the drug meets, and what the doctor answered when ordering

	/// sg110: what the pharmacist verifying a delivery reads about allergies. The board showed none: order 1061 (ceftriaxone
	/// for a patient recorded allergic to penicillin) was verified with nothing on the screen. `Direct` - allergies the drug
	/// itself meets (by its words, its family); `Cross` - penicillin allergies a cephalosporin meets; `Reason` the doctor's
	/// reason for ordering past it, `Ticked` the doctor's tick that the caution was read (both from HospitalAlertOverrides).
	public sealed record HospitalMedAllergy(IReadOnlyList<string> Direct, IReadOnlyList<string> Cross, string? Reason, bool Ticked)
	{
		public static HospitalMedAllergy? Of(string words, string? allergies, IEnumerable<(string Reason, bool Ticked)> answers)
		{
			var direct = HospitalAllergyMatch.Hits(words, allergies); var cross = HospitalAllergyMatch.CrossHits(words, allergies);
			if (direct.Count == 0 && cross.Count == 0) return null;
			var a = answers.ToList();
			return new(direct, cross, a.Select(x => x.Reason).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)), a.Any(x => x.Ticked));
		}
	}

	/// sg101: a chart entry (a dose given straight from the nursing chart) a received delivery of the same order may be closed on.
	public sealed record HospitalMedChartEntry(int Id, DateTime RecordedAt);

	public sealed record HospitalMedOrderChoice(int OrderId, string Drug, string Dose, string Route, bool Controlled, bool Stocked, string PatientName, string PatientNameEn, string Mrn, string? Photo, string? Bed,
		string? DrugEn = null,   // the stocked item's English name, as on the board's rows (batch 2d)
		bool Emergency = false);   // sg93: an emergency visit's dose - Bed is then its bay

	public sealed record HospitalMedBoard(IReadOnlyList<HospitalMedDeliveryRow> Rows, int[] StageCounts, int Active, int? StatTurnaround, int? RoutineTurnaround, int Late,
		IReadOnlyList<HospitalMedOrderChoice> Orders);

	public sealed class HospitalMedRoutingService
	{
		public const string MovementSource = "HospitalMedDelivery";
		/// H131: the stock that came back from a cancelled delivery (found again by the delivery).
		public const string ReturnSource = "HospitalMedReturn";

		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IStockService _stock;
		private readonly HospitalBillingService _billing;

		public HospitalMedRoutingService(CrossDbContext db, IHospitalAccessService access, IStockService stock, HospitalBillingService billing)
		{ _db = db; _access = access; _stock = stock; _billing = billing; }

		public const string ConcurrentChange = HospitalInsuranceService.ConcurrentChange;
		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalMedDelivery> Deliveries(BusinessContext ctx) => _db.Set<HospitalMedDelivery>().Where(d => d.CompanyId == ctx.CompanyId);

		/// sg93: where the dose goes - the bed of a ward order's stay, the bay of an emergency order's visit (the screen says
		/// which: a delivery or an order with an emergency visit is labelled as a bay).
		private async Task<Func<int?, int?, string?>> PlacesAsync(BusinessContext ctx, IEnumerable<HospitalMedOrder> orders, CancellationToken ct)
		{
			var list = orders.ToList();
			var beds = await BedsAsync(ctx, list.Where(o => o.AdmissionId != null).Select(o => o.AdmissionId!.Value), ct);
			var visits = list.Where(o => o.ErVisitId != null).Select(o => o.ErVisitId!.Value).Distinct().ToList();
			var bays = visits.Count == 0 ? new Dictionary<int, string>() : (await (from v in _db.Set<HospitalErVisit>().AsNoTracking()
					join b in _db.Set<HospitalErBay>().AsNoTracking() on v.BayId equals (int?)b.ID
					where v.CompanyId == ctx.CompanyId && b.CompanyId == ctx.CompanyId && visits.Contains(v.ID) select new { v.ID, b.Code }).ToListAsync(ct))
				.ToDictionary(x => x.ID, x => x.Code);
			return (adm, visit) => adm is int a ? beds.GetValueOrDefault(a) : visit is int v ? bays.GetValueOrDefault(v) : null;
		}

		/// The bed each active admission lies in now (its open bed stay).
		private async Task<Dictionary<int, string>> BedsAsync(BusinessContext ctx, IEnumerable<int> admissions, CancellationToken ct)
		{
			var ids = admissions.Distinct().ToList();
			return (await (from s in _db.HospitalBedStays.AsNoTracking() join b in _db.HospitalBeds.AsNoTracking() on s.BedId equals b.ID
						   where s.CompanyId == ctx.CompanyId && s.EndedAt == null && ids.Contains(s.AdmissionId) select new { s.AdmissionId, b.Code }).ToListAsync(ct))
				.GroupBy(x => x.AdmissionId).ToDictionary(g => g.Key, g => g.First().Code);
		}

		/// sg101: for each received delivery, the first dose of its order given on the nursing chart after it arrived that no
		/// delivery closes yet - the entry it may be closed on (ChartLinkAsync).
		private async Task<Dictionary<int, HospitalMedChartEntry>> ChartEntriesAsync(BusinessContext ctx, IReadOnlyList<HospitalMedDelivery> rows, CancellationToken ct)
		{
			var received = rows.Where(r => r.Stage == HospitalMedStage.Received && r.ReceivedAt != null && r.CancelledAt == null).ToList();
			if (received.Count == 0) return new();
			var orders = received.Select(r => r.MedOrderId).Distinct().ToList();
			var entries = await _db.Set<HospitalMarEntry>().AsNoTracking()
				.Where(m => m.CompanyId == ctx.CompanyId && orders.Contains(m.OrderId) && m.Status == HospitalMarStatus.Given
					&& !Deliveries(ctx).Any(d => d.MarEntryId == m.ID))
				.OrderBy(m => m.RecordedAt).ThenBy(m => m.ID).Select(m => new { m.ID, m.OrderId, m.PatientId, m.RecordedAt }).ToListAsync(ct);
			var found = new Dictionary<int, HospitalMedChartEntry>();
			foreach (var r in received)
				if (entries.FirstOrDefault(m => m.OrderId == r.MedOrderId && m.PatientId == r.PatientId && m.RecordedAt >= r.ReceivedAt!.Value && !found.Values.Any(f => f.Id == m.ID)) is { } e)
					found[r.ID] = new HospitalMedChartEntry(e.ID, e.RecordedAt);
			return found;
		}

		public async Task<HospitalMedBoard> BoardAsync(BusinessContext ctx, DateTime nowUtc, CancellationToken ct = default)
		{
			var dayStart = HospitalNursingService.WardToUtc(HospitalNursingService.UtcToWard(nowUtc).Date);
			var rows = await Deliveries(ctx).AsNoTracking()
				.Where(d => d.CancelledAt == null && (d.Stage < HospitalMedStage.Administered || d.AdministeredAt >= dayStart))
				.OrderByDescending(d => d.Priority == HospitalMedPriority.Stat).ThenBy(d => d.Stage == HospitalMedStage.Administered).ThenBy(d => d.PrescribedAt).ToListAsync(ct);
			var orderIds = rows.Select(r => r.MedOrderId).ToList();
			var active = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.Status == HospitalMedOrderStatus.Active).ToListAsync(ct);
			var open = await Deliveries(ctx).AsNoTracking().Where(d => d.CancelledAt == null && d.Stage < HospitalMedStage.Administered).Select(d => d.MedOrderId).ToListAsync(ct);
			var choices = active.Where(o => !open.Contains(o.ID)).ToList();
			var allOrders = orderIds.Concat(choices.Select(o => o.ID)).Distinct().ToList();
			var orders = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && allOrders.Contains(o.ID)).ToDictionaryAsync(o => o.ID, ct);
			// only the orders of patients still admitted can be raised
			var admitted = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.Status == HospitalAdmissionStatus.Active).Select(a => a.ID).ToListAsync(ct);
			var openEr = await _db.Set<HospitalErVisit>().AsNoTracking().Where(v => v.CompanyId == ctx.CompanyId && v.Stage != HospitalErStage.Closed).Select(v => v.ID).ToListAsync(ct);
			choices = choices.Where(o => (o.AdmissionId is int a && admitted.Contains(a)) || (o.ErVisitId is int e && openEr.Contains(e))).ToList();   // sg93
			var patientIds = orders.Values.Select(o => o.PatientId).Distinct().ToList();
			// the medication delivery board: a restricted file keeps its bed and number (masked as each row is read)
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var patients = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && patientIds.Contains(p.ID))
				.ToDictionaryAsync(p => p.ID, p => new { Name = mask.Name(p.ID, p.Name), NameEn = mask.NameEn(p.ID, p.NameEn!), p.Mrn, PhotoPath = mask.Detail(p.ID, p.PhotoPath), p.Allergies }, ct);
			var place = await PlacesAsync(ctx, orders.Values, ct);
			var people = await PeopleAsync(ctx, rows.SelectMany(r => new[] { r.PrescribedByEmployeeId, r.VerifiedByEmployeeId, r.PreparedByEmployeeId, r.DispatchedByEmployeeId, r.ReceivedByEmployeeId, r.AdministeredByEmployeeId }), ct);

			// the board's rows and the order choices both read a stocked item's English name on the English screen
			var itemIds = orders.Values.Concat(choices).Where(o => o.ItemId != null).Select(o => o.ItemId!.Value).Distinct().ToList();
			var itemEn = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.ID) && i.CompanyID == ctx.CompanyId).ToDictionaryAsync(i => i.ID, i => i.NameEn, ct);
			var chart = await ChartEntriesAsync(ctx, rows, ct);
			// sg110: the allergies each delivery's drug meets (its words with the drug record's generic names and class, as the
			// pharmacy's own screen reads them), and the doctor's answer kept when it was ordered
			var masters = await HospitalDrugMasterService.LookupAsync(_db, ctx.CompanyId, itemIds, ct);
			var answers = (await _db.Set<HospitalAlertOverride>().AsNoTracking()
				.Where(a => a.CompanyId == ctx.CompanyId && a.SourceType == "MedOrder" && orderIds.Contains(a.SourceId) && a.Kind == HospitalAlertKind.Allergy)
				.Select(a => new { a.SourceId, a.Reason, a.Acknowledged }).ToListAsync(ct)).ToLookup(a => a.SourceId, a => (a.Reason, a.Acknowledged));
			var list = rows.Select(r =>
			{
				var o = orders[r.MedOrderId]; var p = patients[r.PatientId];
				var at = new DateTime?[] { r.PrescribedAt, r.VerifiedAt, r.PreparedAt, r.DispatchedAt, r.ReceivedAt, r.AdministeredAt };
				var by = new int?[] { r.PrescribedByEmployeeId, r.VerifiedByEmployeeId, r.PreparedByEmployeeId, r.DispatchedByEmployeeId, r.ReceivedByEmployeeId, r.AdministeredByEmployeeId };
				var steps = Enumerable.Range(0, 6).Select(i => new HospitalMedStep((byte)i, at[i], by[i] is int e ? people.GetValueOrDefault(e) : null, HospitalMedRoutingRules.Skips(r.Via, (byte)i))).ToList();
				return new HospitalMedDeliveryRow(r, o.Drug, o.Dose, o.Route, o.Controlled, o.ItemId != null, r.PatientId, p.Name, p.NameEn, p.Mrn, p.PhotoPath, place(r.AdmissionId, r.ErVisitId), steps,
					HospitalMedRoutingRules.IsLate(r.Priority, r.PrescribedAt, r.AdministeredAt, r.CancelledAt, nowUtc), o.ItemId is int it ? itemEn.GetValueOrDefault(it) : null,
					chart.GetValueOrDefault(r.ID),
					HospitalMedAllergy.Of(HospitalDrugRules.MatchText(o.Drug, o.ItemId is int mi ? masters.GetValueOrDefault(mi) : null), p.Allergies, answers[o.ID]));
			}).ToList();
			var counts = new int[6];
			foreach (var r in rows) counts[r.Stage]++;
			var given = rows.Where(r => r.AdministeredAt != null).ToList();
			int? Avg(Func<HospitalMedDelivery, bool> f) => HospitalMedRoutingRules.Turnaround(given.Where(f).Select(r => (r.PrescribedAt, r.AdministeredAt!.Value)));
			var orderChoices = choices.Where(o => patients.ContainsKey(o.PatientId)).Select(o =>
			{
				var p = patients[o.PatientId];
				return new HospitalMedOrderChoice(o.ID, o.Drug, o.Dose, o.Route, o.Controlled, o.ItemId != null, p.Name, p.NameEn, p.Mrn, p.PhotoPath, place(o.AdmissionId, o.ErVisitId),
					o.ItemId is int it ? itemEn.GetValueOrDefault(it) : null, o.ErVisitId != null);
			}).ToList();
			return new HospitalMedBoard(list, counts, rows.Count(r => r.Stage < HospitalMedStage.Administered), Avg(r => r.Priority == HospitalMedPriority.Stat),
				Avg(r => r.Priority == HospitalMedPriority.Routine), list.Count(r => r.Late), orderChoices);
		}

		private async Task<Dictionary<int, HospitalMedPerson>> PeopleAsync(BusinessContext ctx, IEnumerable<int?> ids, CancellationToken ct)
		{
			var list = ids.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
			var rows = await _db.Employee.AsNoTracking().Where(e => list.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct);
			var photos = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(_db, ctx, rows.Select(e => e.ID), ct);
			return rows.ToDictionary(e => e.ID, e => new HospitalMedPerson(e.ID, e.FullName ?? "", e.FullNameEn ?? e.FullName ?? "", photos.GetValueOrDefault(e.ID)));
		}

		/// sg93: why an order's owner takes no more doses (null: it does) - a ward stay no longer active, or an emergency visit
		/// closed. Never both and never neither (CK_..._Owner); a row with neither is refused as not found.
		private async Task<string?> OwnerRefusalAsync(BusinessContext ctx, int? admissionId, int? erVisitId, CancellationToken ct)
		{
			if (admissionId is int a)
				return await _db.HospitalAdmissions.AnyAsync(x => x.ID == a && x.CompanyId == ctx.CompanyId && x.Status == HospitalAdmissionStatus.Active, ct) ? null : "The patient is no longer admitted";
			if (erVisitId is int v) return (await new HospitalErMedicationService(_db, _access).OpenAsync(ctx, v, ct)).Refusal;
			return "not_found";
		}

		/// Raises a delivery for an active order of an admitted patient or an open emergency visit (one open delivery per order).
		public async Task<HospitalResult> CreateAsync(BusinessContext ctx, HospitalMedDeliveryInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Pharmacy, ct)) return HospitalResult.Fail("forbidden");
			return await CreateCoreAsync(ctx, input, employeeId, nowUtc, ct);
		}

		/// SQL-156: whether this person may ask for an infusion's next bag (the pharmacy's right, or the ward's where allowed).
		public async Task<bool> CanAskNextBagAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			if (await Can(ctx, HospitalActions.Pharmacy, ct)) return true;
			if (!await Can(ctx, HospitalActions.Admit, ct)) return false;
			bool? ward;
			try { ward = await _db.Set<HospitalPharmacySettings>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.WardAsksNextBag).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { _db.ChangeTracker.Clear(); ward = null; }
			return HospitalMedRoutingRules.MayAskNextBag(false, true, ward);
		}

		/// A delivery after its caller checked the right: the order's checks and the cap on an infusion's bags are here.
		private async Task<HospitalResult> CreateCoreAsync(BusinessContext ctx, HospitalMedDeliveryInput input, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			var o = await _db.Set<HospitalMedOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == input.MedOrderId && x.CompanyId == ctx.CompanyId, ct);
			if (o == null) return HospitalResult.Fail("not_found");
			if (o.Status != HospitalMedOrderStatus.Active) return HospitalResult.Fail("This order is stopped");
			if (await OwnerRefusalAsync(ctx, o.AdmissionId, o.ErVisitId, ct) is string gone) return HospitalResult.Fail(gone);
			string via = input.Via ?? HospitalMedRoutingRules.SuggestedVia(input.Priority, o.Controlled);
			var refusal = HospitalMedRoutingRules.CreateRefusal(input.Priority, via, o.Controlled, input.Quantity, o.ItemId != null);
			if (refusal != null) return HospitalResult.Fail(refusal);
			// SQL-151: a dose order has one delivery on its way; a continuous infusion one per BAG (each start takes one and
			// charges one), up to the bags 48 hours need - repeated fills or requests cannot pile them up
			int open = await Deliveries(ctx).CountAsync(d => d.MedOrderId == o.ID && d.CancelledAt == null && d.Stage < HospitalMedStage.Administered, ct);
			if (!HospitalInfusionRules.IsContinuous(o) && open > 0) return HospitalResult.Fail("This order already has a delivery on its way");
			if (HospitalInfusionRules.IsContinuous(o) && open >= HospitalCartFillRules.MaxOpenBags(o, await new HospitalNursingService(_db, _access).BagHangHoursAsync(ctx, ct)))
				return HospitalResult.Fail(HospitalCartFillRules.TooManyBags, open);
			var nos = await Deliveries(ctx).Select(d => d.DeliveryNo).ToListAsync(ct);
			var d = new HospitalMedDelivery
			{
				CompanyId = ctx.CompanyId, DeliveryNo = HospitalDentalPracticeRules.NextNo(nos, "MR-", 6), MedOrderId = o.ID, AdmissionId = o.AdmissionId, ErVisitId = o.ErVisitId, PatientId = o.PatientId,
				Priority = input.Priority, Via = via, Quantity = o.ItemId == null ? 0 : input.Quantity, Stage = HospitalMedStage.Prescribed,
				PrescribedAt = nowUtc, PrescribedByEmployeeId = o.OrderedByEmployeeId ?? employeeId,
			};
			_db.Add(d);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(ConcurrentChange); }
			return HospitalResult.Success(d.ID);
		}

		/// The nursing station's «ask for the next bag»: one urgent delivery of one bag for a continuous infusion, through
		/// the delivery path (its stop and admission checks and its cap on the bags on their way); SQL-156: by the pharmacy's right, or
		/// the ward's where the pharmacy settings allow it. One request at a time: while
		/// a delivery of this order is still before the ward's receipt (asked for, verified, prepared or on its way), it is
		/// refused with that delivery's number.
		public async Task<HospitalResult> NextBagAsync(BusinessContext ctx, int orderId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await CanAskNextBagAsync(ctx, ct)) return HospitalResult.Fail("forbidden");   // SQL-156: the pharmacy's right, or the ward's where allowed
			var o = await _db.Set<HospitalMedOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == orderId && x.CompanyId == ctx.CompanyId, ct);
			if (o == null) return HospitalResult.Fail("not_found");
			if (!HospitalInfusionRules.IsContinuous(o)) return HospitalResult.Fail(HospitalCartFillRules.NotAnInfusion);
			var asked = await Deliveries(ctx).Where(d => d.MedOrderId == o.ID && d.CancelledAt == null && d.Stage < HospitalMedStage.Received)
				.OrderBy(d => d.ID).Select(d => d.DeliveryNo).FirstOrDefaultAsync(ct);
			if (asked != null) return HospitalResult.Fail(HospitalCartFillRules.NextBagAsked, asked);
			decimal units = 0;
			if (o.ItemId is int iid)
			{
				var dm = (await HospitalDrugMasterService.LookupAsync(_db, ctx.CompanyId, new[] { iid }, ct)).GetValueOrDefault(iid);
				units = HospitalCartFillRules.UnitsPerBag(o, dm?.Strength, dm?.StrengthUnit).Units;
			}
			return await CreateCoreAsync(ctx, new HospitalMedDeliveryInput { MedOrderId = o.ID, Priority = HospitalMedPriority.Urgent, Quantity = units }, employeeId, nowUtc, ct);
		}

		/// Does the next step of a delivery.
		public async Task<HospitalResult> StepAsync(BusinessContext ctx, int id, HospitalMedStepInput input, int? employeeId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			_notice = null;
			var d = await Deliveries(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (d == null) return HospitalResult.Fail("not_found");
			byte next = input.Stage;
			bool ward = next is HospitalMedStage.Received or HospitalMedStage.Administered;
			if (!await Can(ctx, ward ? HospitalActions.Admit : HospitalActions.Pharmacy, ct)) return HospitalResult.Fail("forbidden");
			var o = await _db.Set<HospitalMedOrder>().AsNoTracking().FirstAsync(x => x.ID == d.MedOrderId && x.CompanyId == ctx.CompanyId, ct);
			var refusal = HospitalMedRoutingRules.StepRefusal(d.Stage, next, d.Via, d.CancelledAt != null, o.Controlled, employeeId, input.WitnessEmployeeId);
			if (refusal != null) return HospitalResult.Fail(refusal);
			if (input.WitnessEmployeeId is int w && !await _db.Employee.AnyAsync(e => e.ID == w && e.EmpCompanyID == ctx.CompanyId && e.IsActive, ct)) return HospitalResult.Fail("not_found");
			if (ward && await OwnerRefusalAsync(ctx, d.AdmissionId, d.ErVisitId, ct) is string gone) return HospitalResult.Fail(gone);
			// the stock leaves when it is prepared, or, from the ward cabinet, when the ward receives it
			bool issue = o.ItemId != null && d.Quantity > 0 && (next == HospitalMedStage.Prepared || (next == HospitalMedStage.Received && d.Via == HospitalMedVia.Cabinet));

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				// taken first, conditionally: only one hand does a step
				int n = await Deliveries(ctx).Where(x => x.ID == id && x.Stage == d.Stage && x.CancelledAt == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.Stage, next), ct);
				if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
				var row = await Deliveries(ctx).FirstAsync(x => x.ID == id, ct);
				switch (next)
				{
					case HospitalMedStage.Verified: row.VerifiedAt = nowUtc; row.VerifiedByEmployeeId = employeeId; break;
					case HospitalMedStage.Prepared: row.PreparedAt = nowUtc; row.PreparedByEmployeeId = employeeId; break;
					case HospitalMedStage.Dispatched: row.DispatchedAt = nowUtc; row.DispatchedByEmployeeId = employeeId; break;
					case HospitalMedStage.Received: row.ReceivedAt = nowUtc; row.ReceivedByEmployeeId = employeeId; row.ReceivedWitnessEmployeeId = input.WitnessEmployeeId; break;
					case HospitalMedStage.Administered: row.AdministeredAt = nowUtc; row.AdministeredByEmployeeId = employeeId; break;
				}
				if (issue)
				{
					var why = await IssueAsync(ctx, row, o.ItemId!.Value, userId, nowUtc, ct);
					if (why != null) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return why; }
				}
				if (next == HospitalMedStage.Administered)
				{
					var why = await AdministerAsync(ctx, row, o, input, employeeId, nowUtc, ct);
					if (why != null) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return why; }
				}
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
				return _notice is { } said ? HospitalResult.Success(id) with { Notice = said.Key, NoticeArgs = said.Args } : HospitalResult.Success(id);
			}
			catch
			{
				await tx.RollbackAsync(); _db.ChangeTracker.Clear();
				throw;
			}
		}

		/// sg97: what the nurse must read after the save (a dose charged to the patient's own bill because the visit's is closed).
		private (string Key, object[] Args)? _notice;

		/// The stock leaves the pharmacy store through the inventory's one writer, nearest expiry first.
		private async Task<HospitalResult?> IssueAsync(BusinessContext ctx, HospitalMedDelivery row, int itemId, string? userId, DateTime nowUtc, CancellationToken ct)
		{
			var wh = await _db.Set<HospitalPharmacySettings>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.WarehouseId).FirstOrDefaultAsync(ct);
			if (wh is not int store) return HospitalResult.Fail("Choose the pharmacy store in the pharmacy settings");
			var it = await _db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.ID == itemId && i.CompanyID == ctx.CompanyId, ct);
			if (it == null) return HospitalResult.Fail("not_found");
			var cogs = await _db.ItemCategories.AsNoTracking().Where(c => c.ID == it.ItemCategoryId).Select(c => c.CogsAccountId).FirstOrDefaultAsync(ct);
			if (cogs == null) return HospitalResult.Fail("Map the cost-of-goods account of {0}'s inventory category first", DisplayName.Of(it.Name, it.NameEn ?? it.Name));
			var (ok, error, _) = await _stock.PostMovementAsync(ctx.CompanyId, new MovementRequest
			{
				Date = nowUtc, ItemId = it.ID, WarehouseId = store, Direction = -1, Qty = row.Quantity,
				SourceType = MovementSource, SourceId = row.ID, PostToGl = true, CounterAccountOverride = cogs, Notes = "Medication delivery " + row.DeliveryNo,
			}, userId);
			if (!ok) return HospitalResult.Fail("{0}: {1}", DisplayName.Of(it.Name, it.NameEn ?? it.Name), error ?? "");
			var moved = await _db.StockMovements.AsNoTracking().Where(m => m.CompanyID == ctx.CompanyId && m.SourceType == MovementSource && m.SourceId == row.ID).ToListAsync(ct);
			var bids = moved.Where(m => m.BatchId != null).Select(m => m.BatchId!.Value).ToList();
			var batches = string.Join(", ", await _db.StockBatches.AsNoTracking().Where(b => bids.Contains(b.ID)).Select(b => b.BatchNo).ToListAsync(ct));
			decimal qty = moved.Sum(m => m.QtyBase), cost = moved.Sum(m => m.TotalCost);
			row.WarehouseId = store; row.UnitCost = qty == 0 ? 0 : Math.Round(cost / qty, 4);
			row.Batches = batches.Length == 0 ? null : batches[..Math.Min(400, batches.Length)];
			return null;
		}

		/// The dose through H14's MAR, and the charge on the stay's bill.
		private async Task<HospitalResult?> AdministerAsync(BusinessContext ctx, HospitalMedDelivery row, HospitalMedOrder o, HospitalMedStepInput input, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			DateTime? due = null;
			if (!o.AsNeeded && !HospitalInfusionRules.IsContinuous(o) && !HospitalErMedicationRules.IsEr(o))   // sg93: an emergency dose is one, now; SQL-148: a continuous infusion is started (no due dose); its bag is charged once, here
			{
				var hours = HospitalNursingRules.DoseHours(o);
				var today = HospitalNursingRules.DosesOn(HospitalNursingService.UtcToWard(nowUtc).Date, hours, o.StartAt, o.StoppedAt, HospitalNursingService.WardToUtc);
				var recorded = await _db.Set<HospitalMarEntry>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId && m.OrderId == o.ID && m.DueAt != null).Select(m => m.DueAt!.Value).ToListAsync(ct);
				due = HospitalMedRoutingRules.DoseToAnswer(today, recorded, nowUtc);
				// sg101: no dose due now - given with its reason, as the chart gives one (H270); the reason goes on the entry
				if (!HospitalMedRoutingRules.MayGiveNow(due, input.LateReason)) return HospitalResult.Fail(HospitalMedRoutingRules.NoDoseDue);
			}
			// the wristband, the pack or the reason go with the dose: the MAR's bedside rule (H205) checks the patient and the medicine
			var mar = await new HospitalNursingService(_db, _access).RecordCoreAsync(ctx, HospitalMedRoutingRules.MarInput(o.ID, due, input.WitnessEmployeeId, input.Wristband, input.Pack, input.ScanOverride, input.LateReason), employeeId, nowUtc, ct);
			if (!mar.Ok) return mar;
			row.MarEntryId = mar.Id;
			return await ChargeAsync(ctx, row, o, employeeId, nowUtc, ct);
		}

		/// The given dose's charge, once, on the stay's bill (or the emergency visit's): the one place a delivered dose is
		/// charged - step 5 and, sg101, a delivery closed on a dose the chart already held.
		private async Task<HospitalResult?> ChargeAsync(BusinessContext ctx, HospitalMedDelivery row, HospitalMedOrder o, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			if (o.ItemId is int itemId && row.Quantity > 0)
			{
				HospitalBill bill;
				string? closedVisit = null;
				if (row.ErVisitId is int visit)
				{
					// sg97: the visit's bill from the one opener the signature uses (keyed to the note, or the stay's), so a dose given
					// before the note is signed is never left on a second bill
					if (await new HospitalErMedicationService(_db, _access).EncounterIdAsync(ctx, visit, ct) is not int note) return HospitalResult.Fail(HospitalErMedicationRules.NoNote);
					var noteRow = await _db.HospitalEncounters.FirstAsync(x => x.ID == note && x.CompanyId == ctx.CompanyId, ct);
					if (await _billing.EncounterBillAsync(ctx, noteRow, employeeId, nowUtc, ct) is { } visitBill) bill = visitBill;
					else
					{
						// the visit's bill is already closed: H10's patient's own open bill, said aloud - the line names the visit
						// and the nurse is told where the charge went
						bill = await _billing.BillForDispenseAsync(ctx, row.PatientId, null, employeeId, nowUtc, ct);
						closedVisit = await _db.Set<HospitalErVisit>().AsNoTracking().Where(v => v.ID == visit && v.CompanyId == ctx.CompanyId).Select(v => v.VisitNo).FirstOrDefaultAsync(ct);
					}
				}
				else
				{
					var billRes = await _billing.EnsureAdmissionBillAsync(ctx, row.AdmissionId!.Value, employeeId, nowUtc, ct);
					if (!billRes.Ok) return billRes;
					bill = await _db.HospitalBills.FirstAsync(b => b.ID == billRes.Id && b.CompanyId == ctx.CompanyId, ct);
				}
				if (bill.Status != HospitalBillStatus.Open) return HospitalResult.Fail("The stay's bill is closed");
				var it = await _db.Items.AsNoTracking().FirstAsync(i => i.ID == itemId && i.CompanyID == ctx.CompanyId, ct);
				var charge = await _billing.AddItemChargeAsync(ctx, bill, it.ID, it.ItemCode, it.Name, it.NameEn ?? it.Name, row.Quantity, employeeId, nowUtc, ct);
				if (closedVisit != null)
				{
					charge.Description = HospitalMedRoutingRules.NamingVisit(charge.Description, closedVisit);
					charge.DescriptionEn = HospitalMedRoutingRules.NamingVisit(charge.DescriptionEn, closedVisit);
					_notice = (HospitalMedRoutingRules.ClosedVisitNotice, new object[] { bill.BillNo, closedVisit });
				}
				await _db.SaveChangesAsync(ct);
				row.BillLineId = charge.ID;
			}
			return null;
		}

		/// Cancels a delivery not yet given. If the store already issued it (H131), the dose returns to the store it left in the
		/// same transaction — every movement replayed in: its batch, its quantity, its cost, the cost back off cost of goods —
		/// or the cancel does not happen.
		public async Task<HospitalResult> CancelAsync(BusinessContext ctx, int id, string? reason, int? employeeId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Pharmacy, ct)) return HospitalResult.Fail("forbidden");
			return await CancelCoreAsync(ctx, id, reason, employeeId, userId, nowUtc, ct);
		}

		/// The cancel itself, with no right asked: the pharmacy's door above, and sg101's discharge where the hospital chose
		/// to return a delivery not yet given (HospitalPharmacySettings.DischargeReturnsDeliveries) - joined to its transaction.
		internal async Task<HospitalResult> CancelCoreAsync(BusinessContext ctx, int id, string? reason, int? employeeId, string? userId, DateTime nowUtc, CancellationToken ct = default)
		{
			var d = await Deliveries(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (d == null) return HospitalResult.Fail("not_found");
			if (HospitalMedRoutingRules.CancelRefusal(d.Stage, d.CancelledAt != null) is string why) return HospitalResult.Fail(why);
			if (string.IsNullOrWhiteSpace(reason)) return HospitalResult.Fail("Write why it is cancelled");
			string r = reason.Trim()[..Math.Min(300, reason.Trim().Length)];
			bool returns = HospitalMedRoutingRules.Returns(d.WarehouseId);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				int n = await Deliveries(ctx).Where(x => x.ID == id && x.CancelledAt == null && x.Stage < HospitalMedStage.Administered && (x.WarehouseId != null) == returns).ExecuteUpdateAsync(u => u
					.SetProperty(x => x.CancelledAt, nowUtc).SetProperty(x => x.CancelledByEmployeeId, employeeId).SetProperty(x => x.CancelReason, r)
					.SetProperty(x => x.ReturnedAt, returns ? nowUtc : (DateTime?)null), ct);
				if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
				if (returns && await ReturnAsync(ctx, d, userId, nowUtc, ct) is { } refused) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return refused; }
				await tx.CommitAsync();
				return HospitalResult.Success(id);
			}
			catch { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); throw; }
		}

		/// sg101: closes a received delivery on a dose the nursing chart already holds (given straight from the chart while
		/// the delivery was on its way): the delivery is given at that entry's time by its recorder, the entry is not written
		/// again, the dose is charged once as step 5 charges it, and nothing goes back to stock (the dose is in the patient).
		/// The ward's right (as step 5) and a reason; who closed it and when are kept beside the reason.
		public async Task<HospitalResult> ChartLinkAsync(BusinessContext ctx, int id, int marEntryId, string? reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Admit, ct)) return HospitalResult.Fail("forbidden");
			var d = await Deliveries(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			var m = await _db.Set<HospitalMarEntry>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == marEntryId && x.CompanyId == ctx.CompanyId, ct);
			if (d == null || m == null) return HospitalResult.Fail("not_found");
			bool linked = await Deliveries(ctx).AnyAsync(x => x.MarEntryId == m.ID, ct);
			if (HospitalMedRoutingRules.ChartLinkRefusal(d.Stage, d.CancelledAt != null, d.ReceivedAt, m.OrderId == d.MedOrderId && m.PatientId == d.PatientId,
				m.Status == HospitalMarStatus.Given, linked, m.RecordedAt, reason) is string why) return HospitalResult.Fail(why);
			var o = await _db.Set<HospitalMedOrder>().AsNoTracking().FirstAsync(x => x.ID == d.MedOrderId && x.CompanyId == ctx.CompanyId, ct);
			string r = reason!.Trim()[..Math.Min(300, reason.Trim().Length)];

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				// taken first, conditionally, as a step: only one hand closes it
				int n = await Deliveries(ctx).Where(x => x.ID == id && x.Stage == HospitalMedStage.Received && x.CancelledAt == null && x.MarEntryId == null)
					.ExecuteUpdateAsync(u => u.SetProperty(x => x.Stage, HospitalMedStage.Administered), ct);
				if (n != 1) { await tx.RollbackAsync(); return HospitalResult.Fail(ConcurrentChange); }
				var row = await Deliveries(ctx).FirstAsync(x => x.ID == id, ct);
				row.AdministeredAt = m.RecordedAt; row.AdministeredByEmployeeId = m.RecordedByEmployeeId; row.MarEntryId = m.ID;
				row.ChartLinkReason = r; row.ChartLinkedByEmployeeId = employeeId; row.ChartLinkedAt = nowUtc;
				if (await ChargeAsync(ctx, row, o, employeeId, nowUtc, ct) is { } refused) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return refused; }
				try { await _db.SaveChangesAsync(ct); }
				catch (DbUpdateException) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return HospitalResult.Fail("This chart entry already closes another delivery"); }   // UX_HospitalMedDeliveries_MarEntryId
				await tx.CommitAsync();
				return _notice is { } said ? HospitalResult.Success(id) with { Notice = said.Key, NoticeArgs = said.Args } : HospitalResult.Success(id);
			}
			catch { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); throw; }
		}

		/// H131: the issued dose goes back into the store it left — each outgoing movement replayed in, with its own batch
		/// (and expiry), quantity and unit cost; the cost-of-goods account it was charged to is the counter, so the value
		/// returns exactly. Null when everything came back.
		private async Task<HospitalResult?> ReturnAsync(BusinessContext ctx, HospitalMedDelivery d, string? userId, DateTime nowUtc, CancellationToken ct)
		{
			var outs = await _db.StockMovements.AsNoTracking().Where(m => m.CompanyID == ctx.CompanyId && m.SourceType == MovementSource && m.SourceId == d.ID && m.Direction == -1).OrderBy(m => m.ID).ToListAsync(ct);
			if (outs.Count == 0) return null;   // nothing actually left (an unstocked drug): nothing to bring back
			var itemIds = outs.Select(m => m.ItemId).Distinct().ToList();
			var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.ID) && i.CompanyID == ctx.CompanyId).ToDictionaryAsync(i => i.ID, ct);
			var catIds = items.Values.Select(i => i.ItemCategoryId).Distinct().ToList();
			var cogs = await _db.ItemCategories.AsNoTracking().Where(c => catIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => c.CogsAccountId, ct);
			var bids = outs.Where(m => m.BatchId != null).Select(m => m.BatchId!.Value).ToList();
			var batches = await _db.StockBatches.AsNoTracking().Where(b => bids.Contains(b.ID)).ToDictionaryAsync(b => b.ID, ct);
			foreach (var m in outs)
			{
				var it = items[m.ItemId];
				var b = m.BatchId is int bid && batches.TryGetValue(bid, out var bb) ? bb : null;
				var (ok, error, _) = await _stock.PostMovementAsync(ctx.CompanyId, new MovementRequest
				{
					Date = nowUtc, ItemId = m.ItemId, WarehouseId = m.WarehouseId, Direction = 1, Qty = m.QtyBase, UnitCostInBase = m.UnitCost,
					BatchNo = b?.BatchNo, Expiry = b?.ExpiryDate, AllowExpired = true,
					SourceType = ReturnSource, SourceId = d.ID, SourceLineId = m.ID, PostToGl = true, CounterAccountOverride = cogs.GetValueOrDefault(it.ItemCategoryId),
					Notes = "Medication returned " + d.DeliveryNo,
				}, userId);
				if (!ok) return HospitalResult.Fail("{0}: {1}", DisplayName.Of(it.Name, it.NameEn ?? it.Name), error ?? "");
			}
			return null;
		}
	}
}
