using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// sg107 — the digital-maturity (HIMSS EMRAM) reads. ONE reader for the screen (/Hospital/Quality/DigitalMaturity)
	// and the Report Studio dataset (Hospital.HimssEvidence), so the screen and the printout never disagree; the counting
	// is HospitalHimssRules'. Read-only, company-filtered, aggregates only: no patient's name or file number leaves here.
	//
	// The ward of an act is the bed the patient lay in at that moment (HospitalBedStays → HospitalRooms.WardId), the same
	// rule as the bedside-scanning screen; no bed at that moment is "not on a ward" (outpatient, emergency, or an act
	// before bed stays were recorded), counted, never dropped.
	// "Prescriber" is a member of staff with an active practitioner row today; the screen says "today".
	// ==========================================================================================
	public sealed record HospitalDigitalMaturityData(IReadOnlyList<HospitalHimssAct> Acts, IReadOnlyList<HospitalHimssNearMiss> NearMisses,
		IReadOnlyList<HospitalWardOption> Wards, int WardStockOrders);

	public sealed class HospitalDigitalMaturityService
	{
		private readonly CrossDbContext _db;
		public HospitalDigitalMaturityService(CrossDbContext db) { _db = db; }

		private sealed record Stay(int PatientId, int AdmissionId, DateTime From, DateTime? To, int WardId);

		/// Every act of [fromUtc, toUtc), each with its local time and ward, ready for HospitalHimssRules.Build.
		public async Task<HospitalDigitalMaturityData> ReadAsync(BusinessContext ctx, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
		{
			int c = ctx.CompanyId;
			var wards = await _db.HospitalWards.AsNoTracking().Where(w => w.CompanyId == c && w.IsActive).OrderBy(w => w.Code)
				.Select(w => new HospitalWardOption(w.ID, w.Code, w.Name, w.NameEn)).ToListAsync(ct);

			var stays = await (from s in _db.HospitalBedStays.AsNoTracking()
							   join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							   where s.CompanyId == c && r.WardId != null && s.StartedAt < toUtc && (s.EndedAt == null || s.EndedAt > fromUtc)
							   select new Stay(s.PatientId, s.AdmissionId, s.StartedAt, s.EndedAt, r.WardId!.Value)).ToListAsync(ct);
			var byPatient = stays.GroupBy(s => s.PatientId).ToDictionary(g => g.Key, g => g.ToList());
			int WardAt(int patientId, int? admissionId, DateTime atUtc) =>
				byPatient.TryGetValue(patientId, out var list)
					? list.FirstOrDefault(s => (admissionId == null || s.AdmissionId == admissionId) && s.From <= atUtc && (s.To == null || s.To > atUtc))?.WardId ?? HospitalHimssRules.NotOnAWard
					: HospitalHimssRules.NotOnAWard;

			var acts = new List<HospitalHimssAct>();
			// the scans of the period, a day either side (a dose is scanned when it is given): matched or overridden, by act
			var scans = await _db.Set<HospitalBedsideScan>().AsNoTracking()
				.Where(s => s.CompanyId == c && s.DoneId != null && s.At >= fromUtc.AddDays(-1) && s.At < toUtc.AddDays(1)
					&& (s.Outcome == HospitalBedsideScanOutcome.Matched || s.Outcome == HospitalBedsideScanOutcome.Override))
				.Select(s => new { s.Kind, Done = s.DoneId!.Value, s.Outcome }).ToListAsync(ct);
			var scanned = scans.GroupBy(s => (s.Kind, s.Done)).ToDictionary(g => g.Key, g => (Matched: g.Any(x => x.Outcome == HospitalBedsideScanOutcome.Matched), Overridden: g.Any(x => x.Outcome == HospitalBedsideScanOutcome.Override)));
			string Scan(string kind, int id) => scanned.TryGetValue((kind, id), out var s) ? HospitalHimssRules.Scanned(s.Matched, s.Overridden) : HospitalHimssOutcome.Missing;

			// 1. medication doses given
			var doses = await (from m in _db.Set<HospitalMarEntry>().AsNoTracking()
							   join o in _db.Set<HospitalMedOrder>().AsNoTracking() on m.OrderId equals o.ID
							   where m.CompanyId == c && o.CompanyId == c && m.Status == HospitalMarStatus.Given && m.RecordedAt >= fromUtc && m.RecordedAt < toUtc
							   select new { m.ID, m.PatientId, o.AdmissionId, m.RecordedAt }).ToListAsync(ct);
			acts.AddRange(doses.Select(d => new HospitalHimssAct(HospitalBedsideScanKind.Medication, Local(d.RecordedAt), WardAt(d.PatientId, d.AdmissionId, d.RecordedAt),
				Scan(HospitalBedsideScanKind.Medication, d.ID))));

			// 2. blood units transfused
			var units = await (from u in _db.Set<HospitalBloodUnit>().AsNoTracking()
							   join r in _db.Set<HospitalTransfusionRequest>().AsNoTracking() on u.RequestId equals r.ID
							   where u.CompanyId == c && r.CompanyId == c && u.TransfusedAt >= fromUtc && u.TransfusedAt < toUtc
							   select new { u.ID, r.PatientId, At = u.TransfusedAt!.Value }).ToListAsync(ct);
			acts.AddRange(units.Select(u => new HospitalHimssAct(HospitalBedsideScanKind.Blood, Local(u.At), WardAt(u.PatientId, null, u.At), Scan(HospitalBedsideScanKind.Blood, u.ID))));

			// 3. specimens collected
			var specimens = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.CollectedAt >= fromUtc && o.CollectedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, At = o.CollectedAt!.Value }).ToListAsync(ct);
			acts.AddRange(specimens.Select(o => new HospitalHimssAct(HospitalBedsideScanKind.Specimen, Local(o.At), WardAt(o.PatientId, null, o.At), Scan(HospitalBedsideScanKind.Specimen, o.ID))));

			// 4. births: mother and baby banded
			var births = await _db.Set<HospitalBirth>().AsNoTracking().Where(b => b.CompanyId == c && b.VoidedAt == null && b.BornAt >= fromUtc && b.BornAt < toUtc)
				.Select(b => new { b.ID, b.MotherPatientId, b.MotherAdmissionId, b.BornAt }).ToListAsync(ct);
			acts.AddRange(births.Select(b => new HospitalHimssAct(HospitalBedsideScanKind.Baby, Local(b.BornAt), WardAt(b.MotherPatientId, b.MotherAdmissionId, b.BornAt), Scan(HospitalBedsideScanKind.Baby, b.ID))));

			// 4b. sg115: bags of breast milk fed at the cot (a bag fed is one act; its scan is the bag's)
			var milk = await _db.Set<HospitalMilkBag>().AsNoTracking().Where(m => m.CompanyId == c && m.Status == HospitalMilkBagStatus.Fed && m.FedAt >= fromUtc && m.FedAt < toUtc)
				.Select(m => new { m.ID, m.BabyPatientId, At = m.FedAt!.Value }).ToListAsync(ct);
			acts.AddRange(milk.Select(m => new HospitalHimssAct(HospitalBedsideScanKind.HumanMilk, Local(m.At), WardAt(m.BabyPatientId, null, m.At), Scan(HospitalBedsideScanKind.HumanMilk, m.ID))));

			// 5. orders: entered by a prescriber (an active practitioner today), a medication not taken verbally
			var prescribers = (await _db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == c && p.IsActive && p.EmployeeId != null)
				.Select(p => p.EmployeeId!.Value).ToListAsync(ct)).ToHashSet();
			bool Prescriber(int? e) => e is int x && prescribers.Contains(x);
			var medOrders = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.CreatedAt >= fromUtc && o.CreatedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, o.AdmissionId, o.CreatedAt, o.OrderedByEmployeeId, o.OrderMode }).ToListAsync(ct);
			acts.AddRange(medOrders.Select(o => new HospitalHimssAct(HospitalHimssRules.CpoeMedication, Local(o.CreatedAt), WardAt(o.PatientId, o.AdmissionId, o.CreatedAt),
				HospitalHimssRules.Ordered(Prescriber(o.OrderedByEmployeeId), o.OrderMode != null))));
			var inpatient = await _db.Set<HospitalInpatientOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.OrderedAt >= fromUtc.AddDays(-1) && o.OrderedAt < toUtc.AddDays(1))
				.Select(o => new { o.AdmissionId, o.LabOrderId, o.RadOrderId }).ToListAsync(ct);
			var labAdm = inpatient.Where(o => o.LabOrderId != null).GroupBy(o => o.LabOrderId!.Value).ToDictionary(g => g.Key, g => g.First().AdmissionId);
			var radAdm = inpatient.Where(o => o.RadOrderId != null).GroupBy(o => o.RadOrderId!.Value).ToDictionary(g => g.Key, g => g.First().AdmissionId);
			var labOrders = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.OrderedAt >= fromUtc && o.OrderedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, o.OrderedAt, o.OrderedByEmployeeId }).ToListAsync(ct);
			acts.AddRange(labOrders.Select(o => new HospitalHimssAct(HospitalHimssRules.CpoeLab, Local(o.OrderedAt),
				WardAt(o.PatientId, labAdm.TryGetValue(o.ID, out var a) ? a : null, o.OrderedAt), HospitalHimssRules.Ordered(Prescriber(o.OrderedByEmployeeId), false))));
			var radOrders = await _db.Set<HospitalRadOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.OrderedAt >= fromUtc && o.OrderedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, o.OrderedAt, o.OrderedByEmployeeId }).ToListAsync(ct);
			acts.AddRange(radOrders.Select(o => new HospitalHimssAct(HospitalHimssRules.CpoeRad, Local(o.OrderedAt),
				WardAt(o.PatientId, radAdm.TryGetValue(o.ID, out var a) ? a : null, o.OrderedAt), HospitalHimssRules.Ordered(Prescriber(o.OrderedByEmployeeId), false))));

			// 6. the pharmacy's verification of each delivery; an inpatient order with no delivery went from ward stock
			var deliveries = await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.CompanyId == c && d.CancelledAt == null && d.PrescribedAt >= fromUtc && d.PrescribedAt < toUtc)
				.Select(d => new { d.PatientId, d.AdmissionId, d.PrescribedAt, d.PrescribedByEmployeeId, d.VerifiedAt, d.VerifiedByEmployeeId, d.AdministeredAt }).ToListAsync(ct);
			acts.AddRange(deliveries.Select(d => new HospitalHimssAct(HospitalHimssRules.Verification, Local(d.PrescribedAt), WardAt(d.PatientId, d.AdmissionId, d.PrescribedAt),
				HospitalHimssRules.Verified(d.VerifiedAt, d.VerifiedByEmployeeId, d.PrescribedByEmployeeId, d.AdministeredAt))));
			var inpatientMedIds = medOrders.Where(o => o.AdmissionId != null).Select(o => o.ID).ToList();
			var delivered = (await _db.Set<HospitalMedDelivery>().AsNoTracking().Where(d => d.CompanyId == c && inpatientMedIds.Contains(d.MedOrderId))
				.Select(d => d.MedOrderId).Distinct().ToListAsync(ct)).ToHashSet();
			int wardStock = inpatientMedIds.Count(id => !delivered.Contains(id));

			// 7. results released: lab verified, radiology signed; reviewed (or a critical one acknowledged), and on time
			var labs = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.Status == HospitalLabStatus.Verified && o.VerifiedAt >= fromUtc && o.VerifiedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, At = o.VerifiedAt!.Value, o.IsCritical, o.CriticalAcknowledgedAt }).ToListAsync(ct);
			var labIds = labs.Select(l => l.ID).ToList();
			var flags = (await _db.Set<HospitalLabResult>().AsNoTracking().Where(r => r.CompanyId == c && labIds.Contains(r.LabOrderId))
				.Select(r => new { r.LabOrderId, r.Flag }).ToListAsync(ct)).GroupBy(r => r.LabOrderId).ToDictionary(g => g.Key, g => g.Select(x => x.Flag).ToList());
			var rads = await _db.Set<HospitalRadOrder>().AsNoTracking().Where(o => o.CompanyId == c && o.Status == HospitalRadStatus.Signed && o.SignedAt >= fromUtc && o.SignedAt < toUtc)
				.Select(o => new { o.ID, o.PatientId, At = o.SignedAt!.Value, o.ImpressionCategory, o.CriticalAcknowledgedAt }).ToListAsync(ct);
			var radIds = rads.Select(r => r.ID).ToList();
			var reviews = (await _db.Set<HospitalResultReview>().AsNoTracking()
				.Where(r => r.CompanyId == c && r.ReviewedAt != null && ((r.Kind == HospitalResultKind.Lab && labIds.Contains(r.OrderId)) || (r.Kind == HospitalResultKind.Rad && radIds.Contains(r.OrderId))))
				.Select(r => new { r.Kind, r.OrderId, At = r.ReviewedAt!.Value }).ToListAsync(ct))
				.GroupBy(r => (r.Kind, r.OrderId)).ToDictionary(g => g.Key, g => g.Min(x => x.At));
			foreach (var l in labs)
			{
				var sev = HospitalResultReviewRules.LabSeverity(l.IsCritical, flags.TryGetValue(l.ID, out var f) ? f : new List<string>());
				var (outcome, onTime) = HospitalHimssRules.Reviewed(l.At, reviews.TryGetValue((HospitalResultKind.Lab, l.ID), out var r) ? r : null, l.CriticalAcknowledgedAt, sev);
				acts.Add(new HospitalHimssAct(HospitalHimssRules.Review, Local(l.At), WardAt(l.PatientId, null, l.At), outcome, onTime));
			}
			foreach (var x in rads)
			{
				var sev = HospitalResultReviewRules.RadSeverity(x.ImpressionCategory);
				var (outcome, onTime) = HospitalHimssRules.Reviewed(x.At, reviews.TryGetValue((HospitalResultKind.Rad, x.ID), out var r) ? r : null, x.CriticalAcknowledgedAt, sev);
				acts.Add(new HospitalHimssAct(HospitalHimssRules.Review, Local(x.At), WardAt(x.PatientId, null, x.At), outcome, onTime));
			}

			// the near misses: scans that stopped the act
			var refused = await _db.Set<HospitalBedsideScan>().AsNoTracking()
				.Where(s => s.CompanyId == c && s.Outcome == HospitalBedsideScanOutcome.Refused && s.At >= fromUtc && s.At < toUtc)
				.Select(s => new { s.Kind, s.PatientId, s.AdmissionId, s.At }).ToListAsync(ct);
			var near = refused.Select(s => new HospitalHimssNearMiss(s.Kind, Local(s.At), WardAt(s.PatientId, s.AdmissionId, s.At))).ToList();

			return new HospitalDigitalMaturityData(acts, near, wards, wardStock);
		}

		/// The rows for a period given in local dates, [fromLocal, toExclusiveLocal).
		public async Task<(IReadOnlyList<HospitalHimssRow> Rows, HospitalDigitalMaturityData Data)> RowsAsync(BusinessContext ctx, DateTime fromLocal, DateTime toExclusiveLocal, CancellationToken ct = default)
		{
			var data = await ReadAsync(ctx, Utc(fromLocal), Utc(toExclusiveLocal), ct);
			return (HospitalHimssRules.Build(fromLocal, toExclusiveLocal, data.Acts, data.NearMisses, data.Wards.Select(w => w.Id)), data);
		}

		private static DateTime Local(DateTime utc) => HospitalNursingService.UtcToWard(utc);
		private static DateTime Utc(DateTime local) => HospitalNursingService.WardToUtc(local);
	}
}
