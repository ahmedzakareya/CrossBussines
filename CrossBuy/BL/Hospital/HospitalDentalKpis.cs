using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 3 — the dental practice's indicators over a chosen period (30, 90, 180 or 365 days).
	//
	//   · Production: the plan work completed in the period, at the fee charged (after any plan discount); with the
	//     part already billed and the discount given away. Per dentist (the line's dentist, else the plan's) and per
	//     chair (the chair of the visit the work was done in).
	//   · Paid toward plans: deposits and instalments taken against a dental plan in the period, less refunds.
	//   · Chair utilisation: the minutes booked on the chairs, a missed or cancelled visit not counted, over the open
	//     time — 8 hours a chair (HospitalDentalPracticeRules.OpenMinutesPerChair) on each day the clinic booked anyone.
	//   · No-show: the chair visits the patient missed, out of the visits that fell due (came, in the chair, done or
	//     missed). A booking still waiting is not counted either way.
	//   · Recall: preventive visits done in the period, and now: the share of recalls due within a month that already
	//     have a booking, and the recalls overdue.
	//   · Case acceptance: the phases the patients decided in the period — accepted out of accepted plus declined, by
	//     count and by value (the fee before any discount).
	// Times: work, decisions and payments are stamped in UTC; appointments carry the clinic's local date.
	// ==========================================================================================

	public static class HospitalDentalKpiRules
	{
		public static readonly IReadOnlyList<int> Periods = new[] { 30, 90, 180, 365 };
		public static int Period(int days) => Periods.Contains(days) ? days : 30;

		/// A share in whole percent; none when there is nothing to divide by.
		public static int? Pct(decimal part, decimal whole) => whole <= 0 ? null : (int)Math.Round(Math.Min(100m, Math.Max(0m, part * 100m / whole)), MidpointRounding.AwayFromZero);

		/// Booked minutes over the open time of the chairs on the days the clinic worked.
		public static int? Utilisation(int bookedMinutes, int chairs, int openDays) => Pct(bookedMinutes, (decimal)chairs * openDays * HospitalDentalPracticeRules.OpenMinutesPerChair);

		/// A visit that fell due: the patient came (or is coming through) or missed it.
		public static bool FellDue(string status) => status is HospitalAppointmentStatus.Arrived or HospitalAppointmentStatus.InRoom or HospitalAppointmentStatus.Done or HospitalAppointmentStatus.NoShow;

		/// A visit that used the chair's time.
		public static bool UsedChair(string status) => status is not (HospitalAppointmentStatus.Cancelled or HospitalAppointmentStatus.NoShow);
	}

	public sealed record HospitalDentistKpi(int? DentistId, string Name, string NameEn, string? Photo, decimal Production, int Procedures, int Patients, int Visits, int NoShows, int? NoShowPct, int Accepted, int Declined, int? AcceptancePct);
	public sealed record HospitalChairKpi(int ChairId, string Name, string NameEn, decimal Production, int Visits, int BookedMinutes, int? UtilisationPct, int NoShows);
	/// Dental phase 3i: one branch of a clinic chain (BranchId null = work on the facility's own chairs).
	public sealed record HospitalBranchKpi(int? BranchId, string Name, string NameEn, int Chairs, decimal Production, int Visits, int BookedMinutes, int? UtilisationPct, int NoShows, int? NoShowPct);

	public sealed record HospitalDentalKpis(
		int Days, DateTime FromLocal, DateTime ToLocal,
		decimal Production, int Procedures, int Patients, decimal Billed, decimal DiscountGiven, decimal Collected,
		int? UtilisationPct, int BookedMinutes, int OpenDays, int Chairs,
		int Due, int NoShows, int? NoShowPct,
		int PreventiveDone, int? RecallBookedPct, int RecallOverdue,
		int Accepted, int Declined, int? AcceptancePct, decimal AcceptedValue, decimal ProposedValue, int? AcceptedValuePct,
		IReadOnlyList<HospitalDentistKpi> Dentists, IReadOnlyList<HospitalChairKpi> ChairRows, IReadOnlyList<HospitalBranchKpi> Branches);

	public sealed class HospitalDentalKpiService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalDentalService _dental;
		public HospitalDentalKpiService(CrossDbContext db, IHospitalAccessService access, HospitalDentalService dental) { _db = db; _access = access; _dental = dental; }

		public async Task<HospitalDentalKpis?> KpisAsync(BusinessContext ctx, int days, DateTime nowUtc, DateTime todayLocal, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Read, null, ct)) return null;
			int cid = ctx.CompanyId;
			days = HospitalDentalKpiRules.Period(days);
			DateTime fromUtc = nowUtc.AddDays(-days), today = todayLocal.Date, fromLocal = today.AddDays(1 - days);

			// ---- the work done
			var work = await (from l in _db.Set<HospitalDentalPlanLine>().AsNoTracking()
							  join p in _db.Set<HospitalDentalPlan>().AsNoTracking() on l.PlanId equals p.ID
							  where l.CompanyId == cid && l.Status == HospitalDentalLineStatus.Completed && l.CompletedAt >= fromUtc && l.CompletedAt <= nowUtc
							  select new { l.ID, l.Fee, l.ListFee, l.BillLineId, Dentist = l.ProviderId ?? p.PractitionerId, p.PatientId }).ToListAsync(ct);
			var workIds = work.Select(w => w.ID).ToList();
			var chairOfLine = (await _db.Set<HospitalDentalVisit>().AsNoTracking().Where(v => v.CompanyId == cid && v.PlanLineId != null && workIds.Contains(v.PlanLineId.Value))
				.Select(v => new { Line = v.PlanLineId!.Value, v.ChairId, v.BranchId, v.ID }).ToListAsync(ct))
				.GroupBy(x => x.Line).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ID).First());

			// ---- paid toward plans
			decimal collected = await _db.Set<HospitalPatientDeposit>().AsNoTracking()
				.Where(d => d.CompanyId == cid && d.DentalPlanId != null && d.ReceivedAt >= fromUtc && d.ReceivedAt <= nowUtc)
				.SumAsync(d => (decimal?)(d.Amount - d.Refunded), ct) ?? 0m;

			// ---- the chair visits of the period, up to today
			var visits = await (from v in _db.Set<HospitalDentalVisit>().AsNoTracking()
								join a in _db.HospitalAppointments.AsNoTracking() on v.AppointmentId equals a.ID
								where v.CompanyId == cid && a.AppointmentDate >= fromLocal && a.AppointmentDate <= today
								select new { v.ChairId, v.BranchId, v.ServiceId, a.PractitionerId, a.Status, a.DurationMinutes, a.AppointmentDate }).ToListAsync(ct);
			var usedChairs = visits.Select(v => v.ChairId).Distinct().ToList();
			var chairs = await _db.Set<HospitalDentalChair>().AsNoTracking().Where(c => c.CompanyId == cid && (c.IsActive || usedChairs.Contains(c.ID)))
				.OrderBy(c => c.SortOrder).ThenBy(c => c.Code).ToListAsync(ct);
			int openDays = visits.Select(v => v.AppointmentDate.Date).Distinct().Count();
			int activeChairs = chairs.Count(c => c.IsActive);
			int booked = visits.Where(v => HospitalDentalKpiRules.UsedChair(v.Status)).Sum(v => v.DurationMinutes);
			int due = visits.Count(v => HospitalDentalKpiRules.FellDue(v.Status)), noShows = visits.Count(v => v.Status == HospitalAppointmentStatus.NoShow);

			// ---- recall
			var preventive = await _db.Set<HospitalDentalProcedure>().AsNoTracking().Where(p => p.CompanyId == cid && p.Category == HospitalDentalCategory.Preventive).Select(p => p.ServiceId).ToListAsync(ct);
			int preventiveDone = visits.Count(v => v.Status == HospitalAppointmentStatus.Done && v.ServiceId is int s && preventive.Contains(s));
			var dueSoon = await _db.Set<HospitalDentalRecall>().AsNoTracking().Where(r => r.CompanyId == cid && r.DueDate <= today.AddMonths(1)).Select(r => new { r.PatientId, r.DueDate }).ToListAsync(ct);
			var soonIds = dueSoon.Select(r => r.PatientId).ToList();
			var bookedAhead = (await (from v in _db.Set<HospitalDentalVisit>().AsNoTracking()
									  join a in _db.HospitalAppointments.AsNoTracking() on v.AppointmentId equals a.ID
									  where v.CompanyId == cid && a.AppointmentDate >= today && a.Status == HospitalAppointmentStatus.Booked && soonIds.Contains(a.PatientId)
									  select a.PatientId).Distinct().ToListAsync(ct)).ToHashSet();
			int overdue = dueSoon.Count(r => r.DueDate < today && !bookedAhead.Contains(r.PatientId));

			// ---- case acceptance
			var decided = await (from ph in _db.Set<HospitalDentalPlanPhase>().AsNoTracking()
								 join p in _db.Set<HospitalDentalPlan>().AsNoTracking() on ph.PlanId equals p.ID
								 where ph.CompanyId == cid && ph.DecidedAt >= fromUtc && ph.DecidedAt <= nowUtc
									&& (ph.Decision == HospitalDentalDecision.Accepted || ph.Decision == HospitalDentalDecision.Declined)
								 select new { ph.ID, ph.PlanId, ph.Decision, p.PractitionerId }).ToListAsync(ct);
			// dental phase 1 — plan alternatives: an option declined because another option of its choice was accepted was set
			// aside, not refused; it is neither an acceptance nor a refusal
			var choicePlans = decided.Where(d => d.Decision == HospitalDentalDecision.Declined).Select(d => d.PlanId).Distinct().ToList();
			var choicePhases = choicePlans.Count == 0 ? new List<HospitalDentalPlanPhase>() : await _db.Set<HospitalDentalPlanPhase>().AsNoTracking().Where(x => x.CompanyId == cid && choicePlans.Contains(x.PlanId)).ToListAsync(ct);
			var setAside = choicePhases.Where(x => HospitalDentalOptionRules.SetAside(x, choicePhases)).Select(x => x.ID).ToHashSet();
			decided = decided.Where(d => !setAside.Contains(d.ID)).ToList();
			var phaseIds = decided.Select(d => d.ID).ToList();
			var phaseValue = (await _db.Set<HospitalDentalPlanLine>().AsNoTracking().Where(l => l.CompanyId == cid && phaseIds.Contains(l.PhaseId))
				.Select(l => new { l.PhaseId, V = l.ListFee ?? l.Fee }).ToListAsync(ct)).GroupBy(x => x.PhaseId).ToDictionary(g => g.Key, g => g.Sum(x => x.V));
			int accepted = decided.Count(d => d.Decision == HospitalDentalDecision.Accepted), declined = decided.Count - accepted;
			decimal acceptedValue = decided.Where(d => d.Decision == HospitalDentalDecision.Accepted).Sum(d => phaseValue.GetValueOrDefault(d.ID));
			decimal proposedValue = decided.Sum(d => phaseValue.GetValueOrDefault(d.ID));

			// ---- per dentist: everyone who did work, saw patients or had a case decided
			var people = await _dental.DentistsAsync(ctx, ct);
			var ids = work.Select(w => w.Dentist).Concat(visits.Select(v => (int?)v.PractitionerId)).Concat(decided.Select(d => d.PractitionerId)).Distinct().ToList();
			var dentists = ids.Select(id =>
			{
				var who = id is int i ? people.FirstOrDefault(p => p.Id == i) : null;
				var w = work.Where(x => x.Dentist == id).ToList();
				var vs = visits.Where(x => (int?)x.PractitionerId == id).ToList();
				var ds = decided.Where(x => x.PractitionerId == id).ToList();
				int a = ds.Count(x => x.Decision == HospitalDentalDecision.Accepted), d = ds.Count - a, due1 = vs.Count(x => HospitalDentalKpiRules.FellDue(x.Status)), ns = vs.Count(x => x.Status == HospitalAppointmentStatus.NoShow);
				return new HospitalDentistKpi(id, who?.Name ?? "", who?.NameEn ?? "", who?.Photo, w.Sum(x => x.Fee), w.Count, w.Select(x => x.PatientId).Distinct().Count(),
					vs.Count(x => HospitalDentalKpiRules.UsedChair(x.Status)), ns, HospitalDentalKpiRules.Pct(ns, due1), a, d, HospitalDentalKpiRules.Pct(a, a + d));
			}).Where(x => x.DentistId != null || x.Production > 0).OrderByDescending(x => x.Production).ThenBy(x => x.Name).ToList();

			var chairRows = chairs.Select(c =>
			{
				var vs = visits.Where(v => v.ChairId == c.ID).ToList();
				int mins = vs.Where(v => HospitalDentalKpiRules.UsedChair(v.Status)).Sum(v => v.DurationMinutes);
				return new HospitalChairKpi(c.ID, c.Name, c.NameEn, work.Where(w => chairOfLine.TryGetValue(w.ID, out var cl) && cl.ChairId == c.ID).Sum(w => w.Fee), vs.Count(v => HospitalDentalKpiRules.UsedChair(v.Status)),
					mins, HospitalDentalKpiRules.Utilisation(mins, 1, openDays), vs.Count(v => v.Status == HospitalAppointmentStatus.NoShow));
			}).ToList();

			// ---- dental phase 3i: per branch, once any chair stands in one (each visit in the branch it was booked in)
			var branchRows = new List<HospitalBranchKpi>();
			var branchIds = chairs.Where(c => c.BranchId != null).Select(c => c.BranchId).Concat(visits.Where(v => v.BranchId != null).Select(v => v.BranchId)).Distinct().ToList();
			if (branchIds.Count > 0)
			{
				var names = (await HospitalDentalBranchRules.OptionsAsync(_db, cid, ct)).ToDictionary(b => b.Id);
				foreach (var b in branchIds.Append(null))
				{
					var vs = visits.Where(v => v.BranchId == b).ToList();
					var ws = work.Where(w => (chairOfLine.TryGetValue(w.ID, out var cl) ? cl.BranchId : null) == b).ToList();
					int n = chairs.Count(c => c.IsActive && c.BranchId == b);
					if (b == null && n == 0 && vs.Count == 0 && ws.Count == 0) continue;
					int mins = vs.Where(v => HospitalDentalKpiRules.UsedChair(v.Status)).Sum(v => v.DurationMinutes);
					int days1 = vs.Select(v => v.AppointmentDate.Date).Distinct().Count(), due1 = vs.Count(v => HospitalDentalKpiRules.FellDue(v.Status)), ns = vs.Count(v => v.Status == HospitalAppointmentStatus.NoShow);
					var who = b is int id ? names.GetValueOrDefault(id) : null;
					branchRows.Add(new HospitalBranchKpi(b, who?.Name ?? "", who?.NameEn ?? "", n, ws.Sum(w => w.Fee), vs.Count(v => HospitalDentalKpiRules.UsedChair(v.Status)), mins,
						HospitalDentalKpiRules.Utilisation(mins, n, days1), ns, HospitalDentalKpiRules.Pct(ns, due1)));
				}
				branchRows = branchRows.OrderBy(r => r.BranchId == null).ThenByDescending(r => r.Production).ThenBy(r => r.NameEn).ToList();
			}

			return new HospitalDentalKpis(days, fromLocal, today,
				work.Sum(w => w.Fee), work.Count, work.Select(w => w.PatientId).Distinct().Count(), work.Where(w => w.BillLineId != null).Sum(w => w.Fee),
				work.Where(w => w.ListFee != null).Sum(w => w.ListFee!.Value - w.Fee), collected,
				HospitalDentalKpiRules.Utilisation(booked, activeChairs, openDays), booked, openDays, activeChairs,
				due, noShows, HospitalDentalKpiRules.Pct(noShows, due),
				preventiveDone, dueSoon.Count == 0 ? null : HospitalDentalKpiRules.Pct(dueSoon.Count(r => bookedAhead.Contains(r.PatientId)), dueSoon.Count), overdue,
				accepted, declined, HospitalDentalKpiRules.Pct(accepted, accepted + declined), acceptedValue, proposedValue, HospitalDentalKpiRules.Pct(acceptedValue, proposedValue),
				dentists, chairRows, branchRows);
		}
	}
}
