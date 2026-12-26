using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg93 (SQL-176) - a medicine given in the emergency department, on the ward's own loop. Before this, an order,
	// its pharmacy delivery, the bedside scan and the MAR all hung on an admission: an emergency patient could not be given
	// a dose (case seven, step g). Now an order belongs to a ward stay OR to an emergency visit, and an emergency order is
	// ONE dose, given now:
	//   · the doctor writes it from the visit (the drug-safety check reads the visit's own running orders and the patient's
	//     allergies, as on the ward); hours, as-needed doses, infusions and controlled drugs are refused in red - not yet;
	//   · the pharmacy raises its delivery on the same board (the visit's bay where a ward shows the bed) - the stock leaves
	//     when it is prepared, through the inventory's one writer;
	//   · the nurse gives it with the same bedside scan (wristband + pack, or the reason); a received delivery is given
	//     through its delivery, and that is the only place a dose is charged - to the visit's bill (the H10 rule for a
	//     dispense: the visit's open bill, else the patient's own). A dose given from the department's own stock, with no
	//     delivery, is recorded and NOT charged;
	//   · the order stops with its dose (one answer only), and closing the visit stops any order still active.
	// ==========================================================================================

	public static class HospitalErMedicationRules
	{
		public const string OneDoseOnly = "In the emergency department an order is one dose, given now: hours, as-needed doses and infusions are not yet";
		public const string AlreadyGiven = "This emergency dose is already recorded";
		public const string NoNote = "Open the doctor's note of this visit first";
		public const string WardOnly = "This is an emergency dose: it is not reviewed on the ward";
		public const string ControlledNotYet = "A controlled drug is not yet ordered in the emergency department: its dose needs a witness at the bedside";

		/// Why an order cannot be an emergency order (null: it can).
		public static string? OrderRefusal(bool infusion, bool asNeeded, string? hours, bool controlled) =>
			infusion || asNeeded || !string.IsNullOrWhiteSpace(hours) ? OneDoseOnly : controlled ? ControlledNotYet : null;

		/// An emergency order: one dose, now - never a schedule.
		public static bool IsEr(HospitalMedOrder o) => o.ErVisitId != null;
	}

	public sealed record HospitalErMedRow(HospitalMedOrder Order, string? DrugEn, HospitalMedDelivery? Delivery, HospitalMarEntry? Answer,
		HospitalMedPerson? OrderedBy, HospitalMedPerson? AnsweredBy);

	public sealed record HospitalErMedPanel(int VisitId, bool Open, string Patient, IReadOnlyList<HospitalErMedRow> Rows);

	public sealed class HospitalErMedicationService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;

		public HospitalErMedicationService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private IQueryable<HospitalErVisit> Visits(BusinessContext ctx) => _db.Set<HospitalErVisit>().Where(v => v.CompanyId == ctx.CompanyId);

		/// Why the visit cannot take a dose now (null: it can) and its patient - the rule sg91's observation sets use.
		public async Task<(string? Refusal, int PatientId)> OpenAsync(BusinessContext ctx, int visitId, CancellationToken ct = default)
		{
			var v = await Visits(ctx).AsNoTracking().Where(x => x.ID == visitId).Select(x => new { x.Stage, x.PatientId }).FirstOrDefaultAsync(ct);
			return (HospitalObservationService.ErRefusal(v != null, v?.Stage, v?.PatientId), v?.PatientId ?? 0);
		}

		/// Whether the order is this visit's (the give door names both).
		public Task<bool> OwnsAsync(BusinessContext ctx, int visitId, int orderId, CancellationToken ct = default)
			=> _db.Set<HospitalMedOrder>().AnyAsync(o => o.ID == orderId && o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId, ct);

		/// The doctor's note of the visit (its appointment's encounter), whose bill an emergency dose is charged on.
		public async Task<int?> EncounterIdAsync(BusinessContext ctx, int visitId, CancellationToken ct = default)
			=> await (from v in Visits(ctx).AsNoTracking()
					  join e in _db.HospitalEncounters.AsNoTracking() on v.AppointmentId equals (int?)e.AppointmentId
					  where v.ID == visitId && e.CompanyId == ctx.CompanyId
					  select (int?)e.ID).FirstOrDefaultAsync(ct);

		/// The visit's doses: each order with its delivery (the newest one not cancelled) and its one answer on the MAR.
		public async Task<HospitalErMedPanel?> PanelAsync(BusinessContext ctx, int visitId, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Read, null, ct)) return null;
			var v = await Visits(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == visitId, ct);
			if (v == null) return null;
			var orders = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId).OrderBy(o => o.StartAt).ThenBy(o => o.ID).ToListAsync(ct);
			var ids = orders.Select(o => o.ID).ToList();
			var deliveries = (await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && ids.Contains(d.MedOrderId) && d.CancelledAt == null).ToListAsync(ct))
				.GroupBy(d => d.MedOrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.ID).First());
			var answers = (await _db.Set<HospitalMarEntry>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId && ids.Contains(m.OrderId)).ToListAsync(ct))
				.GroupBy(m => m.OrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.RecordedAt).First());
			var itemIds = orders.Where(o => o.ItemId != null).Select(o => o.ItemId!.Value).Distinct().ToList();
			var itemEn = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.ID) && i.CompanyID == ctx.CompanyId).ToDictionaryAsync(i => i.ID, i => i.NameEn, ct);
			var people = orders.Select(o => o.OrderedByEmployeeId).Concat(answers.Values.Select(m => m.RecordedByEmployeeId)).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
			var rows = await _db.Employee.AsNoTracking().Where(e => people.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct);
			var photos = await CrossBuy.BL.Platform.EmployeePhotos.ResolveAsync(_db, ctx, rows.Select(e => e.ID), ct);
			var who = rows.ToDictionary(e => e.ID, e => new HospitalMedPerson(e.ID, e.FullName ?? "", e.FullNameEn ?? e.FullName ?? "", photos.GetValueOrDefault(e.ID)));
			string patient = "";
			if (v.PatientId is int pid)
			{
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.ID == pid && x.CompanyId == ctx.CompanyId).Select(x => new { x.ID, x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
				if (p != null) patient = DisplayName.Of(mask.Name(p.ID, p.Name), mask.NameEn(p.ID, p.NameEn ?? p.Name));
			}
			return new HospitalErMedPanel(visitId, v.Stage != HospitalErStage.Closed, patient, orders.Select(o => new HospitalErMedRow(o, o.ItemId is int it ? itemEn.GetValueOrDefault(it) : null,
				deliveries.GetValueOrDefault(o.ID), answers.GetValueOrDefault(o.ID),
				o.OrderedByEmployeeId is int ob ? who.GetValueOrDefault(ob) : null,
				answers.GetValueOrDefault(o.ID)?.RecordedByEmployeeId is int ab ? who.GetValueOrDefault(ab) : null)).ToList());
		}

		/// Closing the visit stops every emergency order still active (the admission's discharge does the same for a stay).
		/// No save of its own beyond the update: called inside the close's transaction.
		public Task<int> StopActiveAsync(BusinessContext ctx, int visitId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
			=> _db.Set<HospitalMedOrder>().Where(o => o.CompanyId == ctx.CompanyId && o.ErVisitId == visitId && o.Status == HospitalMedOrderStatus.Active)
				.ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, HospitalMedOrderStatus.Stopped).SetProperty(o => o.StoppedAt, nowUtc).SetProperty(o => o.StoppedByEmployeeId, employeeId), ct);
	}
}
