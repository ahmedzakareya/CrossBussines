using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3f: the treatment plan in the patient portal — what is paid now, the typed signature.
	public class HospitalPortalDentalRulesTests
	{
		private static HospitalDentalPlanTermsView T(decimal? deposit, decimal paid, decimal behind, int dec = 3) =>
			new(1, 500m, deposit, null, null, Array.Empty<HospitalPlanInstalment>(), Array.Empty<HospitalPlanDepositRow>(), paid, 0m, behind, 500m - paid,
				HospitalDentalPlanTermsRules.DepositMet(deposit, paid), dec);

		[Fact]
		public void The_deposit_still_missing_comes_first_then_what_has_fallen_behind()
		{
			Assert.Equal((0m, (string?)null), HospitalPortalDentalRules.PayNow(null));
			Assert.Equal((100m, HospitalPortalDentalRules.PayDeposit), HospitalPortalDentalRules.PayNow(T(100m, 0m, 0m)));
			Assert.Equal((40m, HospitalPortalDentalRules.PayDeposit), HospitalPortalDentalRules.PayNow(T(100m, 60m, 25m)));   // the deposit before the instalment
			Assert.Equal((25m, HospitalPortalDentalRules.PayInstalment), HospitalPortalDentalRules.PayNow(T(100m, 100m, 25m)));
			Assert.Equal((0m, (string?)null), HospitalPortalDentalRules.PayNow(T(null, 0m, 0m)));   // paid as the work is done: nothing now
			Assert.Equal((33.33m, HospitalPortalDentalRules.PayInstalment), HospitalPortalDentalRules.PayNow(T(null, 0m, 33.333m, 2)));
		}

		[Theory]
		[InlineData(null, null)]
		[InlineData("   ", null)]
		[InlineData("Al", null)]                       // two letters are not a name
		[InlineData("  Mona   Adel  ", "Mona Adel")]   // spaces folded
		[InlineData("منى عادل", "منى عادل")]
		public void The_signature_is_the_typed_full_name(string? typed, string? signed)
			=> Assert.Equal(signed, HospitalPortalDentalRules.Signature(typed));

		[Fact]
		public void A_long_name_and_address_are_clipped_to_their_columns()
		{
			Assert.Equal(HospitalPortalDentalRules.MaxSignature, HospitalPortalDentalRules.Signature(new string('x', 400))!.Length);
			Assert.Equal(HospitalPortalDentalRules.MaxIp, HospitalPortalDentalRules.Ip(new string('1', 80))!.Length);
			Assert.Null(HospitalPortalDentalRules.Ip(" "));
		}
	}

	/// Dental phase 3f through the service on a real (SQLite) model: only the account's own people, a signature and the
	/// agreement before acceptance, the portal account and address kept, and a second acceptance refused.
	public class HospitalPortalDentalServiceTests
	{
		private static readonly DateTime Now = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Today = new(2026, 12, 14);
		private static BusinessContext Staff() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };
		private static BusinessContext Portal(string user) => new() { CompanyId = 1, EmployeeId = null, UserId = user, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		[Fact]
		public async Task The_patient_signs_a_waiting_phase_and_no_one_else_reaches_it()
		{
			using var host = new PlatformTestHost();
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var billing = new HospitalBillingService(db, access, null!);
			var insurance = new HospitalInsuranceService(db, access);
			var dental = new HospitalDentalService(db, access, insurance, new HospitalPricingService(db, access));
			var svc = new HospitalPortalDentalService(db, access, dental, new HospitalDentalPlanTermsService(db, access, dental, new HospitalDepositService(db, access, null!, billing)), insurance);

			var service = (await billing.SaveServiceAsync(Staff(), new HospitalServiceInput { Code = "DEN-P", Name = "ح", NameEn = "Crown", Category = HospitalServiceCategories.Procedure, Price = 220m }, 7)).Id!.Value;
			db.Add(new HospitalDentalProcedure { CompanyId = 1, ServiceId = service, Category = HospitalDentalCategory.Restorative });
			var patients = new HospitalPatientService(db, access);
			var mine = (await patients.SaveAsync(Staff(), new HospitalPatientInput { Name = "م", NameEn = "Mona", Sex = "F" }, 7, Now)).Id!.Value;
			var other = (await patients.SaveAsync(Staff(), new HospitalPatientInput { Name = "س", NameEn = "Sami", Sex = "M" }, 7, Now)).Id!.Value;
			var me = new HospitalPortalAccount { CompanyId = 1, UserId = "p1", PatientId = mine, Status = HospitalPortalAccountStatus.Verified, Name = "م", NameEn = "Mona", CreatedAt = Now };
			var stranger = new HospitalPortalAccount { CompanyId = 1, UserId = "p2", PatientId = other, Status = HospitalPortalAccountStatus.Verified, Name = "س", NameEn = "Sami", CreatedAt = Now };
			db.Add(new HospitalPortalSettings { CompanyId = 1, PayLinkTemplate = "https://pay.example/c?r={ref}&a={amount}" });
			db.AddRange(me, stranger);
			var plan = new HospitalDentalPlan { CompanyId = 1, PlanNo = "TP-P-1", PatientId = mine, CreatedAt = Now, DepositRequired = 50m };
			db.Add(plan); await db.SaveChangesAsync();
			var phase = new HospitalDentalPlanPhase { CompanyId = 1, PlanId = plan.ID, Seq = 1, Title = "ف", TitleEn = "Phase 1" };
			db.Add(phase); await db.SaveChangesAsync();
			db.Add(new HospitalDentalPlanLine { CompanyId = 1, PlanId = plan.ID, PhaseId = phase.ID, Tooth = 16, ServiceId = service, Fee = 220m, Status = HospitalDentalLineStatus.Planned, CreatedAt = Now });
			await db.SaveChangesAsync();

			// the patient sees the plan, the deposit to pay, and the provider's link for it
			var list = await svc.PlansAsync(Portal("p1"), me.ID, Now, Today);
			var p = Assert.Single(list);
			Assert.Equal((plan.ID, mine, 50m, HospitalPortalDentalRules.PayDeposit), (p.View.Row.Plan.ID, p.Person.PatientId, p.PayNow, p.PayFor));
			Assert.StartsWith("https://pay.example/c?r=TP-P-1&a=50", p.PayLink);
			Assert.Empty(await svc.PlansAsync(Portal("p2"), stranger.ID, Now, Today));   // another patient's plan is not shown

			// the portal assistant answers from the same list: the plan, the phase waiting for her, the deposit; it accepts nothing
			var said = HospitalPortalAssistantRules.Answer(HospitalPortalAssistantIntent.TreatmentPlan, [], [], [], [], false, Now, list);
			Assert.Equal(("TreatmentPlans", "Your treatment plans"), (said.Link, said.TitleKey));
			Assert.Contains(said.Lines, l => l.Key.StartsWith("{0} — plan {1}") && (string)l.Args[1] == "TP-P-1");
			Assert.Contains(said.Lines, l => l.Key.StartsWith("{0} phase(s) wait for your decision") && (int)l.Args[0] == 1);
			Assert.Contains(said.Lines, l => l.Key == "The deposit to pay now: {0}" && ((string)l.Args[0]).StartsWith("50"));

			// another account cannot sign it; without a name or the agreement it is not signed
			Assert.Equal("not_found", (await svc.AcceptAsync(Portal("p2"), stranger.ID, phase.ID, "Sami Ali", true, "10.0.0.2", Now)).Error);
			Assert.Equal(HospitalPortalDentalRules.SignYourName, (await svc.AcceptAsync(Portal("p1"), me.ID, phase.ID, " ", true, "10.0.0.1", Now)).Error);
			Assert.Equal(HospitalPortalDentalRules.TickAgree, (await svc.AcceptAsync(Portal("p1"), me.ID, phase.ID, "Mona Adel", false, "10.0.0.1", Now)).Error);
			Assert.Equal(HospitalDentalDecision.Pending, (await db.Set<HospitalDentalPlanPhase>().AsNoTracking().FirstAsync(x => x.ID == phase.ID)).Decision);

			var r = await svc.AcceptAsync(Portal("p1"), me.ID, phase.ID, "  Mona   Adel ", true, "10.0.0.1", Now);
			Assert.True(r.Ok, r.Error);
			var signed = await db.Set<HospitalDentalPlanPhase>().AsNoTracking().FirstAsync(x => x.ID == phase.ID);
			Assert.Equal((HospitalDentalDecision.Accepted, "Mona Adel", (int?)me.ID, "10.0.0.1", (int?)null, (DateTime?)Now),
				(signed.Decision, signed.Signatory, signed.SignedPortalAccountId, signed.SignedFromIp, signed.DecidedByEmployeeId, signed.DecidedAt));
			Assert.Equal(HospitalPortalDentalRules.AlreadyDecided, (await svc.AcceptAsync(Portal("p1"), me.ID, phase.ID, "Mona Adel", true, "10.0.0.1", Now)).Error);
		}

		[Fact]
		public async Task An_unverified_account_sees_no_plan_and_signs_nothing()
		{
			using var host = new PlatformTestHost();
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var insurance = new HospitalInsuranceService(db, access);
			var dental = new HospitalDentalService(db, access, insurance, new HospitalPricingService(db, access));
			var svc = new HospitalPortalDentalService(db, access, dental, new HospitalDentalPlanTermsService(db, access, dental, new HospitalDepositService(db, access, null!, new HospitalBillingService(db, access, null!))), insurance);
			var pat = (await new HospitalPatientService(db, access).SaveAsync(Staff(), new HospitalPatientInput { Name = "م", NameEn = "Mona", Sex = "F" }, 7, Now)).Id!.Value;
			var acc = new HospitalPortalAccount { CompanyId = 1, UserId = "p3", PatientId = pat, Status = HospitalPortalAccountStatus.Unverified, Name = "م", CreatedAt = Now };
			db.Add(acc);
			var plan = new HospitalDentalPlan { CompanyId = 1, PlanNo = "TP-P-2", PatientId = pat, CreatedAt = Now };
			db.Add(plan); await db.SaveChangesAsync();
			var phase = new HospitalDentalPlanPhase { CompanyId = 1, PlanId = plan.ID, Seq = 1, Title = "ف", TitleEn = "Phase 1" };
			db.Add(phase); await db.SaveChangesAsync();
			Assert.Empty(await svc.PlansAsync(Portal("p3"), acc.ID, Now, Today));
			Assert.Equal("not_found", (await svc.AcceptAsync(Portal("p3"), acc.ID, phase.ID, "Mona Adel", true, null, Now)).Error);
		}
	}
}
