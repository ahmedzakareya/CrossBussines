using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// Dental phase 3b — payment terms on ANY treatment plan (until now only an orthodontic contract had instalments).
	// A plan may ask a deposit before the work starts, and split the rest of the patient's share into monthly
	// instalments. The money is an H143 patient deposit taken FOR the plan (HospitalPatientDeposits.DentalPlanId):
	// it goes into the cashier's shift and the patient-deposits account, and is used on the bills the work produces.
	//   · what the plan costs the patient = the patient's share of its work not declined and not cancelled;
	//   · paid toward the plan = its deposits, less what was refunded;
	//   · expected by today = the deposit + every instalment already due; behind = expected − paid;
	//   · work is not marked done before the required deposit is paid (HospitalDentalService.CompleteLineAsync).
	// deploy/sql/hospital_dental_p3b_plan_terms.sql adds the columns.
	// ==========================================================================================

	public sealed class HospitalDentalPlanTermsInput
	{
		public decimal? DepositRequired { get; set; }
		public int? Instalments { get; set; }
		public DateTime? FirstDueOn { get; set; }
	}

	public sealed class HospitalDentalPlanPayInput
	{
		public decimal Amount { get; set; }
		public string Method { get; set; } = HospitalPaymentMethods.Cash;
	}

	public static class HospitalInstalmentState
	{
		public const string Paid = "Paid";
		public const string Partly = "Partly";
		public const string Overdue = "Overdue";
		public const string DueToday = "DueToday";
		public const string Upcoming = "Upcoming";
	}

	public sealed record HospitalPlanInstalment(int No, DateTime DueOn, decimal Amount, decimal Covered, string State);
	public sealed record HospitalPlanDepositRow(int Id, string DepositNo, DateTime ReceivedAt, decimal Amount, decimal Used, decimal Refunded, string Method);
	public sealed record HospitalDentalPlanTermsView(int PlanId, decimal PlanShare, decimal? DepositRequired, int? Instalments, DateTime? FirstDueOn,
		IReadOnlyList<HospitalPlanInstalment> Schedule, IReadOnlyList<HospitalPlanDepositRow> Deposits, decimal Paid, decimal Expected, decimal Behind,
		decimal Left, bool DepositMet, int Decimals);

	public static class HospitalDentalPlanTermsRules
	{
		public const int MaxInstalments = 60;
		public const string DepositFirst = "Take the plan's deposit before the work starts ({0} of {1} paid)";

		/// Why these terms cannot be set, or null. `share` is the patient's share of the plan's work.
		public static string? Refusal(decimal? deposit, int? instalments, DateTime? firstDue, decimal share)
		{
			if (deposit is decimal d && d < 0) return "A deposit cannot be negative";
			if (deposit is decimal d2 && d2 > share) return "The deposit is more than the patient's share of the plan";
			if (instalments is int n)
			{
				if (n < 1 || n > MaxInstalments) return "Instalments are 1 to 60";
				if (firstDue == null) return "Choose when the first instalment falls due";
				if (share - (deposit ?? 0) <= 0) return "Nothing is left to split after the deposit";
			}
			return null;
		}

		/// The instalments: equal parts of what is left after the deposit, the last one taking the rounding; monthly from the first date.
		public static IReadOnlyList<(int No, DateTime DueOn, decimal Amount)> Schedule(decimal share, decimal? deposit, int? instalments, DateTime? firstDue, int decimals)
		{
			if (instalments is not int n || n < 1 || firstDue is not DateTime first) return Array.Empty<(int, DateTime, decimal)>();
			decimal rest = Math.Max(0, share - (deposit ?? 0));
			if (rest <= 0) return Array.Empty<(int, DateTime, decimal)>();
			decimal part = Math.Round(rest / n, decimals, MidpointRounding.ToZero);
			var list = new List<(int, DateTime, decimal)>(n);
			for (int i = 0; i < n; i++) list.Add((i + 1, first.Date.AddMonths(i), i == n - 1 ? rest - part * (n - 1) : part));
			return list;
		}

		/// Each instalment's state: what was paid covers the deposit first, then the instalments in order.
		public static IReadOnlyList<HospitalPlanInstalment> States(IReadOnlyList<(int No, DateTime DueOn, decimal Amount)> schedule, decimal? deposit, decimal paid, DateTime today)
		{
			decimal pool = Math.Max(0, paid - (deposit ?? 0));
			var rows = new List<HospitalPlanInstalment>(schedule.Count);
			foreach (var (no, due, amount) in schedule)
			{
				decimal covered = Math.Min(amount, pool);
				pool -= covered;
				string state = covered >= amount ? HospitalInstalmentState.Paid
					: due.Date < today.Date ? HospitalInstalmentState.Overdue
					: due.Date == today.Date ? HospitalInstalmentState.DueToday
					: covered > 0 ? HospitalInstalmentState.Partly : HospitalInstalmentState.Upcoming;
				rows.Add(new HospitalPlanInstalment(no, due, amount, covered, state));
			}
			return rows;
		}

		/// What should have been paid by today: the deposit, and every instalment that has fallen due.
		public static decimal Expected(IReadOnlyList<(int No, DateTime DueOn, decimal Amount)> schedule, decimal? deposit, DateTime today) =>
			(deposit ?? 0) + schedule.Where(s => s.DueOn.Date <= today.Date).Sum(s => s.Amount);

		public static bool DepositMet(decimal? deposit, decimal paid) => deposit is not decimal d || d <= 0 || paid >= d;
	}

	public sealed class HospitalDentalPlanTermsService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalDentalService _dental;
		private readonly HospitalDepositService _deposits;

		public HospitalDentalPlanTermsService(CrossDbContext db, IHospitalAccessService access, HospitalDentalService dental, HospitalDepositService deposits)
		{ _db = db; _access = access; _dental = dental; _deposits = deposits; }

		/// The plan's deposits, net of refunds — what was paid toward it.
		public static async Task<decimal> PaidAsync(CrossDbContext db, int companyId, int planId, CancellationToken ct)
		{
			// summed here, not in SQL: decimals do not sum server-side on every provider
			var rows = await db.Set<HospitalPatientDeposit>().AsNoTracking().Where(d => d.CompanyId == companyId && d.DentalPlanId == planId)
				.Select(d => new { d.Amount, d.Refunded }).ToListAsync(ct);
			return rows.Sum(r => r.Amount - r.Refunded);
		}

		/// The patient's share of the plan's work that is neither declined nor cancelled.
		public static decimal PlanShare(HospitalDentalPlanView v)
		{
			var counted = HospitalDentalOptionRules.Counted(v.Phases.Select(p => p.Phase));   // plan alternatives: one option per choice
			return v.Phases.Where(p => counted.Contains(p.Phase.ID)).SelectMany(p => p.Lines)
				.Sum(l => l.Quote == null ? l.Line.Fee : Math.Max(0, l.Quote.Fee - l.Quote.PayerShare));
		}

		public async Task<HospitalDentalPlanTermsView?> TermsAsync(BusinessContext ctx, int planId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			var v = await _dental.PlanAsync(ctx, planId, nowUtc, ct);
			if (v == null) return null;
			var p = v.Row.Plan;
			int dec = v.Row.Decimals;
			decimal share = PlanShare(v);
			var deps = await _db.Set<HospitalPatientDeposit>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && d.DentalPlanId == planId).OrderBy(d => d.ReceivedAt)
				.Select(d => new HospitalPlanDepositRow(d.ID, d.DepositNo, d.ReceivedAt, d.Amount, d.Used, d.Refunded, d.Method)).ToListAsync(ct);
			decimal paid = deps.Sum(d => d.Amount - d.Refunded);
			var schedule = HospitalDentalPlanTermsRules.Schedule(share, p.DepositRequired, p.Instalments, p.FirstDueOn, dec);
			decimal expected = HospitalDentalPlanTermsRules.Expected(schedule, p.DepositRequired, today);
			return new HospitalDentalPlanTermsView(planId, share, p.DepositRequired, p.Instalments, p.FirstDueOn,
				HospitalDentalPlanTermsRules.States(schedule, p.DepositRequired, paid, today), deps, paid, expected, Math.Max(0, expected - paid),
				Math.Max(0, share - paid), HospitalDentalPlanTermsRules.DepositMet(p.DepositRequired, paid), dec);
		}

		/// Sets (or clears) the plan's terms. The desk's decision with the patient: `bill`.
		public async Task<HospitalResult> SaveAsync(BusinessContext ctx, int planId, HospitalDentalPlanTermsInput input, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Bill, null, ct)) return HospitalResult.Fail("forbidden");
			var v = await _dental.PlanAsync(ctx, planId, nowUtc, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			int dec = v.Row.Decimals;
			decimal? deposit = input.DepositRequired is decimal d && d != 0 ? Math.Round(d, dec, MidpointRounding.AwayFromZero) : input.DepositRequired;
			if (deposit == 0) deposit = null;
			int? n = input.Instalments is int k && k != 0 ? k : null;
			DateTime? first = n == null ? null : input.FirstDueOn?.Date;
			if (HospitalDentalPlanTermsRules.Refusal(deposit, n, first, PlanShare(v)) is string why) return HospitalResult.Fail(why);
			await _db.Set<HospitalDentalPlan>().Where(x => x.ID == planId && x.CompanyId == ctx.CompanyId).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.DepositRequired, deposit).SetProperty(x => x.Instalments, n).SetProperty(x => x.FirstDueOn, first), ct);
			return HospitalResult.Success(planId);
		}

		/// A payment toward the plan: an H143 deposit taken for it, into the cashier's open shift.
		public async Task<HospitalResult> PayAsync(BusinessContext ctx, int planId, HospitalDentalPlanPayInput input, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			var plan = await _db.Set<HospitalDentalPlan>().AsNoTracking().Where(x => x.ID == planId && x.CompanyId == ctx.CompanyId).Select(x => new { x.PatientId, x.PlanNo }).FirstOrDefaultAsync(ct);
			if (plan == null) return HospitalResult.Fail("not_found");
			return await _deposits.TakeAsync(ctx, plan.PatientId, input.Amount, input.Method, HospitalDepositPurpose.Procedure, plan.PlanNo, employeeId, nowUtc, ct, planId);
		}
	}
}
