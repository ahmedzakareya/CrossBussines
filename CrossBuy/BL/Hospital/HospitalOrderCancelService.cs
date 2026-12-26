using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg94c — a test or a scan cancelled after it reached the lab or radiology, from a visit's note (clinic or
	// emergency) as a stay's (H75) already could. One rule set for both:
	//   · only before work starts - a lab test not collected, an exam the patient has not arrived for, no machine report
	//     (HospitalInpatientOrderRules.Cancellable / MachineReported, reused);
	//   · who may cancel is a company setting (HospitalBillingSettings.OrderCancelBy): null = only the doctor who ordered it,
	//     Doctors = any doctor, Clinical = doctors and nurses;
	//   · the reason is required; the department's own order is deleted; the visit's line stays, marked cancelled, and never
	//     reaches the bill. A charge already on the bill comes off an OPEN bill, or a CLOSED bill gets a credit note (H148,
	//     through the block extracted from the dental correction);
	//   · one append-only dbo.SecurityAuditLog row says who cancelled what, with the accession number, the patient's MRN,
	//     what the bill did and why (the department's row is gone, so the trail must name it).
	// ==========================================================================================
	public static class HospitalOrderCancelBy
	{
		public const string Doctors = "Doctors";
		public const string Clinical = "Clinical";
		public static readonly IReadOnlyList<string> All = new[] { Doctors, Clinical };
	}

	/// What cancelling would do, for the confirm to say before it is done.
	public static class HospitalOrderCancelEffect
	{
		public const string None = "none";      // not charged yet: it leaves the worklist only
		public const string Line = "line";      // its charge leaves the open bill
		public const string Credit = "credit";  // the bill is closed: a credit note is issued
	}

	public sealed record HospitalOrderCancelPreview(string Name, string NameEn, string PatientName, string PatientNameEn, string Department, string Effect, decimal Amount, string? BillNo);

	public static class HospitalOrderCancelRules
	{
		public const string AuditScope = "HospitalOrderCancel";
		public const string OrdererOnly = "Only the doctor who ordered it can cancel it";
		public const string DoctorsOnly = "Only a doctor can cancel a test or a scan";
		public const string DoctorOrNurse = "Only a doctor or a nurse can cancel a test or a scan";
		public const string SettingRange = "Choose who may cancel a test or a scan";
		public const string NotTest = "Only a test or a scan can be cancelled here";
		public const string NotSent = "This line has not been sent to the department yet: take it off the note instead";
		public const string NoCharge = "The charge for {0} could not be found on the bill: correct it at billing";
		public const string Paid = "The patient has already paid this bill: the cashier settles the amount first, then cancel the order";
		public const string Reason = "Write why it is cancelled";
		public const string Already = "This order is already cancelled";
		public const string Started = "Work has started on this order: it can no longer be cancelled";

		/// Who may cancel, by the setting: null (and anything unknown) = the ordering doctor; Doctors = any doctor; Clinical =
		/// doctors and nurses. Null = allowed.
		public static string? WhoRefusal(string? cancelBy, bool isOrderer, bool canConsult, bool canAdmit) => cancelBy switch
		{
			HospitalOrderCancelBy.Clinical => canConsult || canAdmit ? null : DoctorOrNurse,
			HospitalOrderCancelBy.Doctors => canConsult ? null : DoctorsOnly,
			_ => canConsult && isOrderer ? null : OrdererOnly,
		};

		public static string? SettingRefusal(string? cancelBy) => cancelBy == null || HospitalOrderCancelBy.All.Contains(cancelBy) ? null : SettingRange;

		public static string? ReasonRefusal(string? reason) => string.IsNullOrWhiteSpace(reason) ? Reason : null;

		public static string Clip(string reason) { var r = reason.Trim(); return r.Length <= 300 ? r : r[..300]; }

		/// A visit's line can be cancelled here once it is with the department: sent before signing (an emergency Urgent/Stat
		/// line) or on a signed note. A draft line never sent is simply taken off the note.
		public static bool Sent(string encounterStatus, DateTime? releasedAt) => encounterStatus == HospitalEncounterStatus.Signed || releasedAt != null;

		/// The kind the inpatient rule takes for a visit's line (Lab, or Imaging for a radiology service), null when neither.
		public static string? Kind(string category) =>
			category == HospitalServiceCategories.Lab ? HospitalInpatientOrderKind.Lab : category == HospitalServiceCategories.Radiology ? HospitalInpatientOrderKind.Imaging : null;

		/// Where it stands: a department row in another state than its first refuses; no row yet (the queue has not taken it) allows.
		public static bool Cancellable(string kind, string? stage) => stage == null || HospitalInpatientOrderRules.Cancellable(kind, stage);

		/// The audit row's changes: the order (accession, MRN, test), the bill's effect and the reason.
		public static IReadOnlyList<CrossBuy.BL.Platform.ControlChangeAudit.Change> Changes(string? accession, string mrn, string code, string effect) => new[]
		{
			new CrossBuy.BL.Platform.ControlChangeAudit.Change("Order " + (accession ?? "(not queued)") + " " + mrn + " " + code, "Active", "Cancelled"),
			new CrossBuy.BL.Platform.ControlChangeAudit.Change("Bill", null, effect),
		};
	}

	public sealed class HospitalOrderCancelService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalBillingService _billing;
		public HospitalOrderCancelService(CrossDbContext db, IHospitalAccessService access, HospitalBillingService billing) { _db = db; _access = access; _billing = billing; }

		/// Who may cancel, by the company's setting (shared with the stay's cancel, HospitalInpatientOrderService).
		public static async Task<string?> WhoRefusalAsync(IHospitalAccessService access, HospitalBillingService billing, BusinessContext ctx, bool isOrderer, CancellationToken ct)
		{
			var by = (await billing.SettingsAsync(ctx, ct)).OrderCancelBy;
			return HospitalOrderCancelRules.WhoRefusal(by, isOrderer, await access.CanAsync(ctx, HospitalActions.Consult, null, ct), await access.CanAsync(ctx, HospitalActions.Admit, null, ct));
		}

		/// The order behind a lab row: a visit's line (its id, the encounter's) or a stay's order (its id).
		public async Task<(int? EncounterOrderId, int? InpatientOrderId)> BehindLabAsync(BusinessContext ctx, int labOrderId, CancellationToken ct = default)
		{
			var eo = await _db.HospitalLabOrders.AsNoTracking().Where(o => o.ID == labOrderId && o.CompanyId == ctx.CompanyId).Select(o => new { o.EncounterOrderId }).FirstOrDefaultAsync(ct);
			if (eo == null) return (null, null);
			if (eo.EncounterOrderId is int id) return (id, null);
			return (null, await _db.Set<HospitalInpatientOrder>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.LabOrderId == labOrderId).Select(x => (int?)x.ID).FirstOrDefaultAsync(ct));
		}

		public async Task<(int? EncounterOrderId, int? InpatientOrderId)> BehindRadAsync(BusinessContext ctx, int radOrderId, CancellationToken ct = default)
		{
			var eo = await _db.HospitalRadOrders.AsNoTracking().Where(o => o.ID == radOrderId && o.CompanyId == ctx.CompanyId).Select(o => new { o.EncounterOrderId }).FirstOrDefaultAsync(ct);
			if (eo == null) return (null, null);
			if (eo.EncounterOrderId is int id) return (id, null);
			return (null, await _db.Set<HospitalInpatientOrder>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == radOrderId).Select(x => (int?)x.ID).FirstOrDefaultAsync(ct));
		}

		/// The encounter a visit's line belongs to (the screen's record check names the visit).
		public Task<int?> EncounterOfAsync(BusinessContext ctx, int encounterOrderId, CancellationToken ct = default) =>
			_db.HospitalEncounterOrders.AsNoTracking().Where(o => o.ID == encounterOrderId && o.CompanyId == ctx.CompanyId).Select(o => (int?)o.EncounterId).FirstOrDefaultAsync(ct);

		// ---------------- a visit's line ----------------

		private sealed record Target(HospitalEncounterOrder Order, HospitalEncounter Encounter, string Kind, HospitalLabOrder? Lab, HospitalRadOrder? Rad, HospitalBillLine? Line, string Mrn, string PatientName, string PatientNameEn);

		/// Everything a cancel reads, with the first refusal (by the order of the rules) when there is one.
		private async Task<(HospitalResult? Refusal, Target? T)> ReadAsync(BusinessContext ctx, int encounterOrderId, int? employeeId, CancellationToken ct)
		{
			var o = await _db.HospitalEncounterOrders.FirstOrDefaultAsync(x => x.ID == encounterOrderId && x.CompanyId == ctx.CompanyId, ct);
			if (o == null) return (HospitalResult.Fail("not_found"), null);
			var e = await _db.HospitalEncounters.AsNoTracking().FirstOrDefaultAsync(x => x.ID == o.EncounterId && x.CompanyId == ctx.CompanyId, ct);
			if (e == null) return (HospitalResult.Fail("not_found"), null);
			if (o.CancelledAt != null) return (HospitalResult.Fail(HospitalOrderCancelRules.Already), null);
			if (HospitalOrderCancelRules.Kind(o.Category) is not string kind) return (HospitalResult.Fail(HospitalOrderCancelRules.NotTest), null);
			if (!HospitalOrderCancelRules.Sent(e.Status, o.ReleasedAt)) return (HospitalResult.Fail(HospitalOrderCancelRules.NotSent), null);
			int? doctor = await _db.HospitalPractitioners.AsNoTracking().Where(p => p.ID == e.PractitionerId && p.CompanyId == ctx.CompanyId).Select(p => p.EmployeeId).FirstOrDefaultAsync(ct);
			if (await WhoRefusalAsync(_access, _billing, ctx, employeeId != null && doctor == employeeId, ct) is string who) return (HospitalResult.Fail(who), null);
			HospitalLabOrder? lab = kind == HospitalInpatientOrderKind.Lab ? await _db.HospitalLabOrders.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.EncounterOrderId == o.ID, ct) : null;
			HospitalRadOrder? rad = kind == HospitalInpatientOrderKind.Imaging ? await _db.HospitalRadOrders.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.EncounterOrderId == o.ID, ct) : null;
			if (!HospitalOrderCancelRules.Cancellable(kind, lab?.Status ?? rad?.Status)) return (HospitalResult.Fail(HospitalOrderCancelRules.Started), null);
			if (rad != null && await _db.Set<HospitalRadPerformedStep>().AnyAsync(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == rad.ID, ct))
				return (HospitalResult.Fail(HospitalInpatientOrderRules.MachineReported), null);
			HospitalBillLine? line = null;
			if (e.Status == HospitalEncounterStatus.Signed)
			{
				// the line it was charged on; one signed before sg94c is matched by service on the visit's own bill, and only
				// when exactly one line answers - never a guess
				if (o.BillLineId is int bl) line = await _db.HospitalBillLines.FirstOrDefaultAsync(x => x.ID == bl && x.CompanyId == ctx.CompanyId, ct);
				else
				{
					var hits = await (from l in _db.HospitalBillLines
									  join b in _db.HospitalBills on l.BillId equals b.ID
									  where b.CompanyId == ctx.CompanyId && b.EncounterId == e.ID && l.Source == HospitalBillLineSources.Order && l.ServiceId == o.ServiceId
									  select l).Take(2).ToListAsync(ct);
					line = hits.Count == 1 ? hits[0] : null;
				}
				if (line == null) return (HospitalResult.Fail(HospitalOrderCancelRules.NoCharge, DisplayName.Of(o.Name, o.NameEn)), null);
			}
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.ID == e.PatientId && x.CompanyId == ctx.CompanyId).Select(x => new { x.Mrn, x.Name, x.NameEn }).FirstAsync(ct);
			return (null, new Target(o, e, kind, lab, rad, line, p.Mrn, p.Name, string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn));
		}

		/// What cancelling this line would do (the confirm names it), or the refusal it would meet.
		public async Task<(HospitalResult? Refusal, HospitalOrderCancelPreview? Preview)> PreviewAsync(BusinessContext ctx, int encounterOrderId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var (refused, t) = await ReadAsync(ctx, encounterOrderId, employeeId, ct);
			if (refused != null) return (refused, null);
			var (billRefused, plan) = await _billing.PlanLineReversalAsync(ctx, t!.Line, nowUtc, ct);
			if (billRefused != null) return (billRefused, null);
			return (null, Preview(t, plan));
		}

		private static HospitalOrderCancelPreview Preview(Target t, HospitalLineReversal? plan)
		{
			string effect = plan == null ? HospitalOrderCancelEffect.None : plan.Closed ? HospitalOrderCancelEffect.Credit : HospitalOrderCancelEffect.Line;
			decimal amount = plan == null ? 0 : plan.Closed ? Credit(plan) : Math.Round(plan.Line.Quantity * plan.Line.UnitPrice, 4);
			return new HospitalOrderCancelPreview(t.Order.Name, t.Order.NameEn, t.PatientName, t.PatientNameEn, t.Kind == HospitalInpatientOrderKind.Lab ? "lab" : "rad", effect, amount, plan?.Bill.BillNo);
		}

		/// A credit note's total for what is left of the line (net + VAT), as ReverseLineInTxAsync will issue it.
		private static decimal Credit(HospitalLineReversal plan)
		{
			if (plan.CreditQty <= 0) return 0;
			var (net, vat) = HospitalReturnRules.Money(plan.CreditQty, plan.Line.UnitPrice, plan.Line.Taxable, plan.Line.VatRatePercent);
			return net + vat;
		}

		/// Cancels a visit's test or scan that is with the department: its own order goes, the line stays marked cancelled
		/// (why, when, by whom), its charge comes off the open bill or is credited on the closed one, and one audit row says so.
		public async Task<HospitalResult> CancelAsync(BusinessContext ctx, int encounterOrderId, string? reason, int? employeeId, string? ip, DateTime nowUtc, CancellationToken ct = default)
		{
			if (employeeId is not int me) return HospitalResult.Fail("forbidden");
			if (HospitalOrderCancelRules.ReasonRefusal(reason) is string why) return HospitalResult.Fail(why);
			var said = HospitalOrderCancelRules.Clip(reason!);
			var (refused, t) = await ReadAsync(ctx, encounterOrderId, employeeId, ct);
			if (refused != null) return refused;
			var (billRefused, plan) = await _billing.PlanLineReversalAsync(ctx, t!.Line, nowUtc, ct);
			if (billRefused != null) return billRefused;
			try
			{
				await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
				// the department's order goes only as it was read - one collected or arrived meanwhile is refused, never deleted
				string? accession = t.Lab?.AccessionNo ?? t.Rad?.AccessionNo;
				if (t.Lab != null && await _db.HospitalLabOrders.Where(x => x.ID == t.Lab.ID && x.CompanyId == ctx.CompanyId && x.Status == HospitalLabStatus.Ordered).ExecuteDeleteAsync(ct) != 1)
				{ await tx.RollbackAsync(); return HospitalResult.Fail(HospitalOrderCancelRules.Started); }
				if (t.Rad != null && await _db.HospitalRadOrders.Where(x => x.ID == t.Rad.ID && x.CompanyId == ctx.CompanyId && x.Status == HospitalRadStatus.Scheduled).ExecuteDeleteAsync(ct) != 1)
				{ await tx.RollbackAsync(); return HospitalResult.Fail(HospitalOrderCancelRules.Started); }
				var o = t.Order;
				o.CancelledAt = nowUtc; o.CancelledByEmployeeId = me; o.CancelReason = said;
				string effect = "not on a bill";
				if (plan != null)
				{
					var bill = plan.Bill;
					var failed = await _billing.ReverseLineInTxAsync(ctx, plan, HospitalCreditNoteSource.EncounterOrder, o.ID, t.Encounter.PatientId, said, me, nowUtc,
						no => ("إشعار دائن " + no + " — إلغاء " + o.Name + " على الفاتورة " + bill.BillNo, "Credit note " + no + " — " + (string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn) + " cancelled on bill " + bill.BillNo),
						(reversed, note) =>
						{
							effect = note == null ? bill.BillNo + " line removed (" + reversed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ")" : note.NoteNo + " on " + bill.BillNo;
							if (note == null) o.BillLineId = null;   // the line is gone: no dangling link
						}, ct);
					if (failed != null) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return failed; }
					// money already taken stays with the cashier: an overpaid bill is settled there first
					var after = (await _billing.BillAsync(ctx, bill.ID, nowUtc, ct))!;
					if (after.Totals.Due < 0) { await tx.RollbackAsync(); _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalOrderCancelRules.Paid); }
				}
				_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalOrderCancelRules.AuditScope, me, null,
					HospitalOrderCancelRules.Changes(accession, t.Mrn, o.Code, effect), said, ip));
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
				return HospitalResult.Success(o.ID);
			}
			// p114 B1c: a machine's step that arrived between the check and the delete is refused by its key - a refusal, never a 500
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail("The change could not be saved"); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 547) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInpatientOrderRules.MachineReported); }
		}
	}
}
