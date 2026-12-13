using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// Dental phase 3c — a discount on a treatment plan, with an approval limit.
	//   · the desk (`bill`) asks a percent and a reason;
	//   · up to the billing settings' limit (DentalDiscountLimitPct) it applies at once; above it, or with no limit set,
	//     it waits for a manager (`manage`) OTHER than the one who asked (the H63 charity rule);
	//   · applying it lowers the fee of every line not yet billed, keeping the fee it had (ListFee): Fee stays what is
	//     billed, so the quote, the cover, the bill, the payment terms and the dentist's share all read it unchanged;
	//   · a new discount replaces the old one (from ListFee, never compounded); taking it off puts the lines back.
	// Work already billed keeps its price: a discount never rewrites a bill. deploy/sql/hospital_dental_p3c_discounts.sql
	// ==========================================================================================

	public sealed class HospitalDentalDiscountInput
	{
		public decimal Pct { get; set; }
		public string? Reason { get; set; }
	}

	public sealed class HospitalDentalDiscountDecideInput
	{
		public bool Approve { get; set; }
		public string? Note { get; set; }
	}

	public sealed record HospitalDentalDiscountRow(HospitalDentalDiscount Discount, string RequestedBy, string RequestedByEn, string? DecidedBy, string? DecidedByEn);
	public sealed record HospitalDentalDiscountView(decimal? InForce, decimal? Limit, IReadOnlyList<HospitalDentalDiscountRow> Rows, decimal Saved);

	public static class HospitalDentalDiscountRules
	{
		public const string SameApprover = "The discount is approved by someone other than who asked for it";

		public static string? Refusal(decimal pct, string? reason)
		{
			if (pct <= 0 || pct > 100) return "A discount is above 0 and at most 100%";
			if (string.IsNullOrWhiteSpace(reason)) return "Give the reason for the discount";
			if (reason.Trim().Length > 300) return "A text is too long";
			return null;
		}

		/// Within the limit it applies at once; with no limit set every discount waits for approval.
		public static bool NeedsApproval(decimal pct, decimal? limit) => limit is not decimal l || pct > l;

		/// The fee after the discount, from the fee before it.
		public static decimal Discounted(decimal listFee, decimal pct, int decimals) =>
			Math.Round(listFee * (100 - pct) / 100m, decimals, MidpointRounding.AwayFromZero);

		public static string? LimitRefusal(decimal? limit) => limit is decimal l && (l < 0 || l > 100) ? "The limit is 0 to 100%" : null;
	}

	public sealed class HospitalDentalDiscountService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalBillingService _billing;
		private readonly HospitalPricingService _pricing;

		public HospitalDentalDiscountService(CrossDbContext db, IHospitalAccessService access, HospitalBillingService billing, HospitalPricingService pricing)
		{ _db = db; _access = access; _billing = billing; _pricing = pricing; }

		private IQueryable<HospitalDentalDiscount> Discounts(BusinessContext ctx) => _db.Set<HospitalDentalDiscount>().Where(d => d.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDentalPlan> Plans(BusinessContext ctx) => _db.Set<HospitalDentalPlan>().Where(p => p.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalDentalPlanLine> Unbilled(BusinessContext ctx, int planId) =>
			_db.Set<HospitalDentalPlanLine>().Where(l => l.CompanyId == ctx.CompanyId && l.PlanId == planId && l.Status == HospitalDentalLineStatus.Planned && l.BillLineId == null);

		public async Task<HospitalDentalDiscountView> ViewAsync(BusinessContext ctx, int planId, CancellationToken ct = default)
		{
			var inForce = await Plans(ctx).Where(p => p.ID == planId).Select(p => p.DiscountPct).FirstOrDefaultAsync(ct);
			var limit = (await _billing.SettingsAsync(ctx, ct)).DentalDiscountLimitPct;
			var rows = await Discounts(ctx).AsNoTracking().Where(d => d.PlanId == planId).OrderByDescending(d => d.RequestedAt).ToListAsync(ct);
			var ids = rows.Select(r => r.RequestedByEmployeeId).Concat(rows.Where(r => r.DecidedByEmployeeId != null).Select(r => r.DecidedByEmployeeId!.Value)).Distinct().ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, ct);
			string Ar(int? id) => id is int i && names.TryGetValue(i, out var n) ? n.FullName ?? "" : "";
			string En(int? id) => id is int i && names.TryGetValue(i, out var n) ? n.FullNameEn ?? n.FullName ?? "" : "";
			var fees = await _db.Set<HospitalDentalPlanLine>().AsNoTracking().Where(l => l.CompanyId == ctx.CompanyId && l.PlanId == planId && l.ListFee != null && l.Status != HospitalDentalLineStatus.Cancelled)
				.Select(l => new { l.ListFee, l.Fee }).ToListAsync(ct);
			return new HospitalDentalDiscountView(inForce, limit,
				rows.Select(r => new HospitalDentalDiscountRow(r, Ar(r.RequestedByEmployeeId), En(r.RequestedByEmployeeId), r.DecidedByEmployeeId == null ? null : Ar(r.DecidedByEmployeeId), r.DecidedByEmployeeId == null ? null : En(r.DecidedByEmployeeId))).ToList(),
				fees.Sum(f => f.ListFee!.Value - f.Fee));
		}

		/// The desk asks a discount: applied at once within the limit, else waiting for a manager.
		public async Task<HospitalResult> RequestAsync(BusinessContext ctx, int planId, HospitalDentalDiscountInput input, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Bill, null, ct)) return HospitalResult.Fail("forbidden");
			decimal pct = Math.Round(input.Pct, 2, MidpointRounding.AwayFromZero);
			if (HospitalDentalDiscountRules.Refusal(pct, input.Reason) is string why) return HospitalResult.Fail(why);
			if (!await Plans(ctx).AnyAsync(p => p.ID == planId, ct)) return HospitalResult.Fail("not_found");
			if (await Discounts(ctx).AnyAsync(d => d.PlanId == planId && d.Status == HospitalDentalDiscountStatus.Pending, ct)) return HospitalResult.Fail("A discount is already waiting for approval on this plan");
			var limit = (await _billing.SettingsAsync(ctx, ct)).DentalDiscountLimitPct;
			bool wait = HospitalDentalDiscountRules.NeedsApproval(pct, limit);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var d = new HospitalDentalDiscount
			{
				CompanyId = ctx.CompanyId, PlanId = planId, Pct = pct, Reason = input.Reason!.Trim(), RequestedByEmployeeId = employeeId, RequestedAt = nowUtc,
				Status = wait ? HospitalDentalDiscountStatus.Pending : HospitalDentalDiscountStatus.Applied,
				DecidedByEmployeeId = wait ? null : employeeId, DecidedAt = wait ? null : nowUtc,
			};
			_db.Add(d);
			await _db.SaveChangesAsync(ct);
			if (!wait) await ApplyAsync(ctx, planId, pct, d.ID, ct);
			await tx.CommitAsync();
			return HospitalResult.Success(d.ID);
		}

		/// A manager decides a waiting discount; never the one who asked for it.
		public async Task<HospitalResult> DecideAsync(BusinessContext ctx, int id, HospitalDentalDiscountDecideInput input, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var d = await Discounts(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (d == null) return HospitalResult.Fail("not_found");
			if (d.Status != HospitalDentalDiscountStatus.Pending) return HospitalResult.Fail("This discount is already decided");
			if (d.RequestedByEmployeeId == employeeId) return HospitalResult.Fail(HospitalDentalDiscountRules.SameApprover);
			var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
			if (!input.Approve && note == null) return HospitalResult.Fail("Say why the discount is refused");
			if (note?.Length > 300) return HospitalResult.Fail("A text is too long");
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			int n = await Discounts(ctx).Where(x => x.ID == id && x.Status == HospitalDentalDiscountStatus.Pending).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, input.Approve ? HospitalDentalDiscountStatus.Applied : HospitalDentalDiscountStatus.Rejected)
				.SetProperty(x => x.DecidedByEmployeeId, employeeId).SetProperty(x => x.DecidedAt, nowUtc).SetProperty(x => x.DecisionNote, note), ct);
			if (n != 1) return HospitalResult.Fail("This discount is already decided");
			if (input.Approve) await ApplyAsync(ctx, d.PlanId, d.Pct, d.ID, ct);
			await tx.CommitAsync();
			return HospitalResult.Success(d.PlanId);
		}

		/// The one who asked takes back a request still waiting, so a corrected one can be made.
		public async Task<HospitalResult> WithdrawAsync(BusinessContext ctx, int id, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Bill, null, ct)) return HospitalResult.Fail("forbidden");
			var d = await Discounts(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (d == null) return HospitalResult.Fail("not_found");
			if (d.Status != HospitalDentalDiscountStatus.Pending) return HospitalResult.Fail("This discount is already decided");
			if (d.RequestedByEmployeeId != employeeId) return HospitalResult.Fail("Only the one who asked takes the request back");
			int n = await Discounts(ctx).Where(x => x.ID == id && x.Status == HospitalDentalDiscountStatus.Pending).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, HospitalDentalDiscountStatus.Withdrawn).SetProperty(x => x.DecidedByEmployeeId, employeeId).SetProperty(x => x.DecidedAt, nowUtc), ct);
			if (n != 1) return HospitalResult.Fail("This discount is already decided");
			return HospitalResult.Success(d.PlanId);
		}

		/// Takes the plan's discount off: the work not yet billed goes back to its fee before the discount.
		public async Task<HospitalResult> RemoveAsync(BusinessContext ctx, int planId, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Bill, null, ct)) return HospitalResult.Fail("forbidden");
			if (!await Plans(ctx).AnyAsync(p => p.ID == planId && p.DiscountPct != null, ct)) return HospitalResult.Fail("This plan has no discount");
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			await Unbilled(ctx, planId).Where(l => l.ListFee != null).ExecuteUpdateAsync(u => u.SetProperty(l => l.Fee, l => l.ListFee!.Value).SetProperty(l => l.ListFee, (decimal?)null), ct);
			await Plans(ctx).Where(p => p.ID == planId).ExecuteUpdateAsync(u => u.SetProperty(p => p.DiscountPct, (decimal?)null), ct);
			await Discounts(ctx).Where(d => d.PlanId == planId && d.Status == HospitalDentalDiscountStatus.Applied).ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, HospitalDentalDiscountStatus.Withdrawn), ct);
			await tx.CommitAsync();
			return HospitalResult.Success(planId);
		}

		/// The discount in force: the plan carries it, and every line not yet billed is priced from its fee before any discount.
		private async Task ApplyAsync(BusinessContext ctx, int planId, decimal pct, int discountId, CancellationToken ct)
		{
			// an earlier discount in force is replaced, not stacked
			await Discounts(ctx).Where(d => d.PlanId == planId && d.ID != discountId && d.Status == HospitalDentalDiscountStatus.Applied)
				.ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, HospitalDentalDiscountStatus.Withdrawn), ct);
			await Plans(ctx).Where(p => p.ID == planId).ExecuteUpdateAsync(u => u.SetProperty(p => p.DiscountPct, pct), ct);
			// rounded in the plan's own currency (its price list's when it was opened)
			var currencyId = await Plans(ctx).Where(p => p.ID == planId).Select(p => p.CurrencyId).FirstOrDefaultAsync(ct);
			int dec = (await _pricing.CurrencyOfAsync(ctx, currencyId, ct))?.Decimals ?? 3;
			var lines = await Unbilled(ctx, planId).ToListAsync(ct);
			foreach (var l in lines)
			{
				l.ListFee ??= l.Fee;
				l.Fee = HospitalDentalDiscountRules.Discounted(l.ListFee.Value, pct, dec);
			}
			await _db.SaveChangesAsync(ct);
		}
	}
}
