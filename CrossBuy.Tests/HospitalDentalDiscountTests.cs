using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3c: a plan discount — within the limit at once, above it a manager's approval; priced from the fee before it.
	public class HospitalDentalDiscountTests
	{
		[Theory]
		[InlineData(0.0, "ok", "A discount is above 0 and at most 100%")]
		[InlineData(100.01, "ok", "A discount is above 0 and at most 100%")]
		[InlineData(10.0, " ", "Give the reason for the discount")]
		[InlineData(10.0, "loyal patient", null)]
		[InlineData(100.0, "staff", null)]
		public void A_discount_needs_a_percent_and_a_reason(double pct, string reason, string? why)
			=> Assert.Equal(why, HospitalDentalDiscountRules.Refusal((decimal)pct, reason));

		[Theory]
		[InlineData(10.0, 10.0, false)]   // at the limit: at once
		[InlineData(10.01, 10.0, true)]   // above it: a manager
		[InlineData(5.0, null, true)]     // no limit set: every discount waits
		[InlineData(5.0, 0.0, true)]      // a limit of 0: the desk gives none alone
		public void Above_the_limit_a_manager_approves(double pct, double? limit, bool waits)
			=> Assert.Equal(waits, HospitalDentalDiscountRules.NeedsApproval((decimal)pct, limit is double l ? (decimal)l : null));

		[Fact]
		public void The_fee_is_taken_from_the_fee_before_the_discount_in_the_plan_currency()
		{
			Assert.Equal(198.000m, HospitalDentalDiscountRules.Discounted(220m, 10m, 3));
			Assert.Equal(186.668m, HospitalDentalDiscountRules.Discounted(280m, 33.333m, 3));
			Assert.Equal(187m, HospitalDentalDiscountRules.Discounted(280m, 33.333m, 0));
			Assert.Equal(0m, HospitalDentalDiscountRules.Discounted(220m, 100m, 3));
			// a second discount replaces the first: priced from the list fee, never compounded
			Assert.Equal(176.000m, HospitalDentalDiscountRules.Discounted(220m, 20m, 3));
		}

		[Theory]
		[InlineData(null, null)]
		[InlineData(0.0, null)]
		[InlineData(100.0, null)]
		[InlineData(-1.0, "The limit is 0 to 100%")]
		[InlineData(101.0, "The limit is 0 to 100%")]
		public void The_limit_is_a_percent(double? limit, string? why)
			=> Assert.Equal(why, HospitalDentalDiscountRules.LimitRefusal(limit is double l ? (decimal)l : null));
	}
}

namespace CrossBuy.Tests
{
	using CrossBuy.BL;
	using CrossBuy.BL.Platform;
	using CrossBuy.Models.Context.Hospital;
	using CrossBuy.Models.Platform;
	using Microsoft.EntityFrameworkCore;
	using Microsoft.Extensions.Logging.Abstractions;

	/// Dental phase 3c through the service, on a real (SQLite) model: at once within the limit, a second person
	/// approves above it, the fee is taken from the fee before any discount, billed work keeps its price.
	public class HospitalDentalDiscountServiceTests
	{
		private static readonly DateTime Now = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
		private static BusinessContext Ctx(int employee) => new() { CompanyId = 1, EmployeeId = employee, UserId = "u" + employee, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		private sealed record World(PlatformTestHost Host, HospitalBillingService Billing, HospitalDentalDiscountService Discounts, int Plan, int Crown, int Filling, int Done);

		private static async Task<World> Make(PlatformTestHost host, decimal? limit)
		{
			var access = new HospitalAccessService(new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var billing = new HospitalBillingService(host.Db, access, null!);
			Assert.True((await billing.SaveSettingsAsync(Ctx(7), new HospitalBillingSettingsInput { VatRatePercent = 0, DentalDiscountLimitPct = limit }, 7)).Ok);
			var svc = (await billing.SaveServiceAsync(Ctx(7), new HospitalServiceInput { Code = "DEN-1", Name = "ت", NameEn = "Crown", Category = HospitalServiceCategories.Procedure, Price = 220m }, 7)).Id!.Value;
			var pat = (await new HospitalPatientService(host.Db, access).SaveAsync(Ctx(7), new HospitalPatientInput { Name = "م", NameEn = "P", Sex = "M" }, 7, Now)).Id!.Value;
			var plan = new HospitalDentalPlan { CompanyId = 1, PlanNo = "TP-T-1", PatientId = pat, CreatedAt = Now };
			host.Db.Add(plan); await host.Db.SaveChangesAsync();
			var phase = new HospitalDentalPlanPhase { CompanyId = 1, PlanId = plan.ID, Seq = 1, Title = "ف", TitleEn = "Phase", Decision = HospitalDentalDecision.Accepted };
			host.Db.Add(phase); await host.Db.SaveChangesAsync();
			HospitalDentalPlanLine L(decimal fee, string status) => new() { CompanyId = 1, PlanId = plan.ID, PhaseId = phase.ID, ServiceId = svc, Fee = fee, Status = status, CreatedAt = Now };
			var crown = L(220m, HospitalDentalLineStatus.Planned); var filling = L(30m, HospitalDentalLineStatus.Planned); var done = L(40m, HospitalDentalLineStatus.Completed);
			host.Db.AddRange(crown, filling, done); await host.Db.SaveChangesAsync();
			return new World(host, billing, new HospitalDentalDiscountService(host.Db, access, billing, new HospitalPricingService(host.Db, access)), plan.ID, crown.ID, filling.ID, done.ID);
		}

		private static async Task<(decimal Fee, decimal? List)> Line(World w, int id)
		{
			var l = await w.Host.Db.Set<HospitalDentalPlanLine>().AsNoTracking().FirstAsync(x => x.ID == id);
			return (l.Fee, l.ListFee);
		}

		[Fact]
		public async Task Within_the_limit_it_applies_at_once_and_billed_work_keeps_its_price()
		{
			using var host = new PlatformTestHost(); var w = await Make(host, 10m);
			var r = await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 10m, Reason = "loyal" }, 7, Now);
			Assert.True(r.Ok, r.Error);
			Assert.Equal((198.000m, (decimal?)220m), await Line(w, w.Crown));
			Assert.Equal((27.000m, (decimal?)30m), await Line(w, w.Filling));
			Assert.Equal((40m, (decimal?)null), await Line(w, w.Done));
			Assert.Equal(10m, await host.Db.Set<HospitalDentalPlan>().Where(p => p.ID == w.Plan).Select(p => p.DiscountPct).FirstAsync());
		}

		[Fact]
		public async Task Above_the_limit_another_manager_approves_and_the_new_discount_replaces_the_old()
		{
			using var host = new PlatformTestHost(); var w = await Make(host, 10m);
			Assert.True((await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 5m, Reason = "first" }, 7, Now)).Ok);
			var big = await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 20m, Reason = "hardship" }, 7, Now);
			Assert.True(big.Ok, big.Error);
			Assert.Equal(209.000m, (await Line(w, w.Crown)).Fee);   // still the 5%: the 20% waits
			var again = await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 15m, Reason = "x" }, 7, Now);
			Assert.Equal("A discount is already waiting for approval on this plan", again.Error);
			var self = await w.Discounts.DecideAsync(Ctx(7), big.Id!.Value, new HospitalDentalDiscountDecideInput { Approve = true }, 7, Now);
			Assert.Equal(HospitalDentalDiscountRules.SameApprover, self.Error);
			var ok = await w.Discounts.DecideAsync(Ctx(8), big.Id!.Value, new HospitalDentalDiscountDecideInput { Approve = true }, 8, Now);
			Assert.True(ok.Ok, ok.Error);
			Assert.Equal((176.000m, (decimal?)220m), await Line(w, w.Crown));   // 20% of the list fee, never 20% of 209
			var statuses = await host.Db.Set<HospitalDentalDiscount>().AsNoTracking().OrderBy(d => d.ID).Select(d => d.Status).ToListAsync();
			Assert.Equal(new[] { HospitalDentalDiscountStatus.Withdrawn, HospitalDentalDiscountStatus.Applied }, statuses);
		}

		[Fact]
		public async Task With_no_limit_every_discount_waits_and_a_refusal_needs_a_reason()
		{
			using var host = new PlatformTestHost(); var w = await Make(host, null);
			var r = await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 1m, Reason = "small" }, 7, Now);
			Assert.Equal(HospitalDentalDiscountStatus.Pending, await host.Db.Set<HospitalDentalDiscount>().Where(d => d.ID == r.Id).Select(d => d.Status).FirstAsync());
			Assert.Equal("Say why the discount is refused", (await w.Discounts.DecideAsync(Ctx(8), r.Id!.Value, new HospitalDentalDiscountDecideInput { Approve = false }, 8, Now)).Error);
			Assert.True((await w.Discounts.DecideAsync(Ctx(8), r.Id!.Value, new HospitalDentalDiscountDecideInput { Approve = false, Note = "not policy" }, 8, Now)).Ok);
			Assert.Equal((220m, (decimal?)null), await Line(w, w.Crown));
		}

		[Fact]
		public async Task Only_the_one_who_asked_takes_a_waiting_request_back_and_then_may_ask_again()
		{
			using var host = new PlatformTestHost(); var w = await Make(host, null);
			var r = await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 30m, Reason = "typo" }, 7, Now);
			Assert.Equal("Only the one who asked takes the request back", (await w.Discounts.WithdrawAsync(Ctx(8), r.Id!.Value, 8, Now)).Error);
			Assert.True((await w.Discounts.WithdrawAsync(Ctx(7), r.Id!.Value, 7, Now)).Ok);
			Assert.Equal(HospitalDentalDiscountStatus.Withdrawn, await host.Db.Set<HospitalDentalDiscount>().AsNoTracking().Where(d => d.ID == r.Id).Select(d => d.Status).FirstAsync());
			Assert.Equal("This discount is already decided", (await w.Discounts.DecideAsync(Ctx(8), r.Id!.Value, new HospitalDentalDiscountDecideInput { Approve = true }, 8, Now)).Error);
			Assert.Equal((220m, (decimal?)null), await Line(w, w.Crown));
			Assert.True((await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 3m, Reason = "corrected" }, 7, Now)).Ok);
		}

		[Fact]
		public async Task Taking_it_off_puts_the_unbilled_work_back_at_its_price()
		{
			using var host = new PlatformTestHost(); var w = await Make(host, 50m);
			Assert.True((await w.Discounts.RequestAsync(Ctx(7), w.Plan, new HospitalDentalDiscountInput { Pct = 25m, Reason = "staff" }, 7, Now)).Ok);
			Assert.True((await w.Discounts.RemoveAsync(Ctx(7), w.Plan, 7, Now)).Ok);
			Assert.Equal((220m, (decimal?)null), await Line(w, w.Crown));
			Assert.Equal((30m, (decimal?)null), await Line(w, w.Filling));
			Assert.Null(await host.Db.Set<HospitalDentalPlan>().Where(p => p.ID == w.Plan).Select(p => p.DiscountPct).FirstAsync());
			Assert.Equal("This plan has no discount", (await w.Discounts.RemoveAsync(Ctx(7), w.Plan, 7, Now)).Error);
		}
	}
}
