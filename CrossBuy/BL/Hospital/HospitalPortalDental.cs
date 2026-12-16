using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// Dental phase 3f — the treatment plan in the patient portal.
	//
	//   · The patient (or a proxy of full scope, H251) sees each plan of theirs: the phases, the work on each tooth, the
	//     fee, what the insurer pays and what is theirs, and the payment terms (3b).
	//   · A phase still waiting is ACCEPTED online with an electronic signature: the full name typed, the agreement
	//     ticked. The signature keeps the portal account and the address it came from (SignedPortalAccountId,
	//     SignedFromIp) beside the name, so the staff plan shows it was signed online.
	//   · Declining stays with the clinic: it takes marks off the chart, which is the dentist's conversation.
	//   · A phase whose work needs the insurer's approval is NOT accepted online when the patient is insured today —
	//     the approvals are filed by the desk (Bill) and the portal never files them silently or skips them: it says so.
	//   · The deposit still missing, else the instalments fallen behind, are paid through the administrator's payment
	//     link (H251). The cashier posts the money from the provider's statement; the portal never marks anything paid.
	//
	// Authority: the portal context has no employee, so no staff permission is asked. The gate is the account's own
	// people (ClinicalPeopleAsync): a plan of anyone else is "not_found".
	// ==========================================================================================

	public sealed record HospitalPortalDentalPlan(HospitalPortalPerson Person, HospitalDentalPlanView View, HospitalDentalPlanTermsView? Terms, decimal PayNow, string? PayFor, string? PayLink);

	public static class HospitalPortalDentalRules
	{
		public const int MaxSignature = 150;
		public const int MaxIp = 45;
		public const string PayDeposit = "Deposit";
		public const string PayInstalment = "Instalment";
		public const string SignYourName = "Type your full name to sign";
		public const string TickAgree = "Tick that you agree to the work and its cost";
		public const string NeedsApproval = "Part of this phase needs your insurer's approval first: the clinic completes your acceptance with you";
		public const string AlreadyDecided = "The patient has already decided this phase";
		public const string NothingToAccept = "This phase has no work to accept";

		/// What the patient may pay now: the deposit still missing comes first, then what has fallen behind.
		public static (decimal Amount, string? For) PayNow(HospitalDentalPlanTermsView? t)
		{
			if (t == null) return (0, null);
			if (t.DepositRequired is decimal d && d > 0 && !t.DepositMet)
				return (Math.Round(Math.Max(0, d - t.Paid), t.Decimals, MidpointRounding.AwayFromZero), PayDeposit);
			return t.Behind > 0 ? (Math.Round(t.Behind, t.Decimals, MidpointRounding.AwayFromZero), PayInstalment) : (0, null);
		}

		/// The signature: the typed name, trimmed and clipped; null = not signed.
		public static string? Signature(string? typed)
		{
			if (string.IsNullOrWhiteSpace(typed)) return null;
			var s = string.Join(' ', typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
			return s.Length < 3 ? null : s[..Math.Min(MaxSignature, s.Length)];
		}

		public static string? Ip(string? ip) => string.IsNullOrWhiteSpace(ip) ? null : ip.Trim()[..Math.Min(MaxIp, ip.Trim().Length)];
	}

	public sealed class HospitalPortalDentalService
	{
		private readonly CrossDbContext _db;
		private readonly HospitalDentalService _dental;
		private readonly HospitalDentalPlanTermsService _terms;
		private readonly HospitalInsuranceService _insurance;
		private readonly HospitalPortalBookingService _booking;
		private readonly HospitalPortalRulesService _rules;

		public HospitalPortalDentalService(CrossDbContext db, IHospitalAccessService access, HospitalDentalService dental, HospitalDentalPlanTermsService terms, HospitalInsuranceService insurance)
		{
			_db = db; _dental = dental; _terms = terms; _insurance = insurance;
			_booking = new HospitalPortalBookingService(db, access);
			_rules = new HospitalPortalRulesService(db, access);
		}

		/// The plans of the people this account may see, newest first (20 at most).
		public async Task<IReadOnlyList<HospitalPortalDentalPlan>> PlansAsync(BusinessContext ctx, int accountId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			var people = await _booking.ClinicalPeopleAsync(ctx, accountId, ct);
			if (people.Count == 0) return Array.Empty<HospitalPortalDentalPlan>();
			var ids = people.Select(p => p.PatientId).ToList();
			var plans = await _db.Set<HospitalDentalPlan>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && ids.Contains(p.PatientId))
				.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.ID).Select(p => new { p.ID, p.PatientId, p.PlanNo }).Take(20).ToListAsync(ct);
			var template = (await _rules.SettingsAsync(ctx, ct)).PayLinkTemplate;
			var list = new List<HospitalPortalDentalPlan>();
			foreach (var p in plans)
			{
				var v = await _dental.PlanAsync(ctx, p.ID, nowUtc, ct);
				if (v == null || v.Phases.All(h => h.Lines.Count == 0)) continue;   // an empty draft is not shown
				var t = await _terms.TermsAsync(ctx, p.ID, nowUtc, today, ct);
				var (amount, why) = HospitalPortalDentalRules.PayNow(t);
				list.Add(new HospitalPortalDentalPlan(people.First(x => x.PatientId == p.PatientId), v, t, amount, why,
					HospitalPortalPayLink.Build(template, p.PlanNo, amount, v.Row.Currency ?? "", v.Row.Decimals)));
			}
			return list;
		}

		/// The patient accepts a phase, signing with their typed name.
		public async Task<HospitalResult> AcceptAsync(BusinessContext ctx, int accountId, int phaseId, string? signature, bool agreed, string? ip, DateTime nowUtc, CancellationToken ct = default)
		{
			var phase = await _db.Set<HospitalDentalPlanPhase>().AsNoTracking().FirstOrDefaultAsync(p => p.ID == phaseId && p.CompanyId == ctx.CompanyId, ct);
			if (phase == null) return HospitalResult.Fail("not_found");
			var plan = await _db.Set<HospitalDentalPlan>().AsNoTracking().FirstOrDefaultAsync(p => p.ID == phase.PlanId && p.CompanyId == ctx.CompanyId, ct);
			var people = await _booking.ClinicalPeopleAsync(ctx, accountId, ct);
			if (plan == null || people.All(x => x.PatientId != plan.PatientId)) return HospitalResult.Fail("not_found");
			// dental phase 1 — plan alternatives: one option of a choice; accepting it sets the other pending options aside
			var planPhases = await _db.Set<HospitalDentalPlanPhase>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.PlanId == phase.PlanId).ToListAsync(ct);
			if (phase.Decision != HospitalDentalDecision.Pending)
				return HospitalResult.Fail(HospitalDentalOptionRules.SetAside(phase, planPhases) ? HospitalDentalOptionRules.AlreadyChosen : HospitalPortalDentalRules.AlreadyDecided);
			if (HospitalDentalOptionRules.AcceptRefusal(phase, planPhases) is string chosen) return HospitalResult.Fail(chosen);
			var aside = HospitalDentalOptionRules.ToSetAside(phase, planPhases).Select(p => p.ID).ToList();
			var who = HospitalPortalDentalRules.Signature(signature);
			if (who == null) return HospitalResult.Fail(HospitalPortalDentalRules.SignYourName);
			if (!agreed) return HospitalResult.Fail(HospitalPortalDentalRules.TickAgree);
			var lines = await _db.Set<HospitalDentalPlanLine>().AsNoTracking()
				.Where(l => l.CompanyId == ctx.CompanyId && l.PhaseId == phaseId && l.Status == HospitalDentalLineStatus.Planned).ToListAsync(ct);
			if (lines.Count == 0) return HospitalResult.Fail(HospitalPortalDentalRules.NothingToAccept);
			// insured today and part of the work needs an approval not yet asked: the desk files it, with the patient
			var (_, payer, ineligible) = await _insurance.EligibilityAsync(ctx, plan.PatientId, nowUtc, null, ct);
			if (ineligible == null && payer != null)
			{
				var services = lines.Select(l => l.ServiceId).Distinct().ToList();
				var needs = await _db.Set<HospitalDentalProcedure>().AsNoTracking()
					.Where(p => p.CompanyId == ctx.CompanyId && services.Contains(p.ServiceId) && p.NeedsPreauth && !p.NotCovered).Select(p => p.ServiceId).ToListAsync(ct);
				if (lines.Any(l => l.PreauthId == null && needs.Contains(l.ServiceId))) return HospitalResult.Fail(HospitalPortalDentalRules.NeedsApproval);
			}
			var addr = HospitalPortalDentalRules.Ip(ip);
			await using var tx = aside.Count > 0 && _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
			int n = await _db.Set<HospitalDentalPlanPhase>().Where(p => p.ID == phaseId && p.CompanyId == ctx.CompanyId && p.Decision == HospitalDentalDecision.Pending)
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.Decision, HospitalDentalDecision.Accepted).SetProperty(p => p.Signatory, who)
					.SetProperty(p => p.DecidedAt, nowUtc).SetProperty(p => p.DecidedByEmployeeId, (int?)null)
					.SetProperty(p => p.SignedPortalAccountId, (int?)accountId).SetProperty(p => p.SignedFromIp, addr), ct);
			if (n != 1) return HospitalResult.Fail(HospitalPortalDentalRules.AlreadyDecided);
			if (aside.Count > 0)
			{
				await _db.Set<HospitalDentalPlanPhase>().Where(p => p.CompanyId == ctx.CompanyId && aside.Contains(p.ID) && p.Decision == HospitalDentalDecision.Pending)
					.ExecuteUpdateAsync(u => u.SetProperty(p => p.Decision, HospitalDentalDecision.Declined).SetProperty(p => p.Signatory, who)
						.SetProperty(p => p.DecidedAt, nowUtc).SetProperty(p => p.DecidedByEmployeeId, (int?)null)
						.SetProperty(p => p.SignedPortalAccountId, (int?)accountId).SetProperty(p => p.SignedFromIp, addr), ct);
				var asideLines = await _db.Set<HospitalDentalPlanLine>().Where(l => l.CompanyId == ctx.CompanyId && aside.Contains(l.PhaseId)).Select(l => l.ID).ToListAsync(ct);
				await _db.Set<HospitalDentalFinding>().Where(f => f.CompanyId == ctx.CompanyId && f.PlanLineId != null && asideLines.Contains(f.PlanLineId.Value) && f.VoidedAt == null)
					.ExecuteUpdateAsync(u => u.SetProperty(f => f.VoidedAt, nowUtc), ct);
				if (tx != null) await tx.CommitAsync(ct);
			}
			return HospitalResult.Success(plan.ID);
		}
	}
}
