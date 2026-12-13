using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3: the practice's indicators.
	public class HospitalDentalKpiRulesTests
	{
		[Theory]
		[InlineData(1, 3, 33)]
		[InlineData(2, 3, 67)]
		[InlineData(0, 0, null)]
		[InlineData(5, 4, 100)]   // never above 100
		public void A_share_is_whole_percent_and_none_without_a_base(int part, int whole, int? pct)
			=> Assert.Equal(pct, HospitalDentalKpiRules.Pct(part, whole));

		[Fact]
		public void Utilisation_is_booked_time_over_eight_hours_a_chair_on_the_days_worked()
		{
			Assert.Equal(50, HospitalDentalKpiRules.Utilisation(480, 2, 1));
			Assert.Equal(5, HospitalDentalKpiRules.Utilisation(90, 2, 2));
			Assert.Null(HospitalDentalKpiRules.Utilisation(90, 0, 2));
			Assert.Null(HospitalDentalKpiRules.Utilisation(90, 2, 0));
		}

		[Theory]
		[InlineData(HospitalAppointmentStatus.Done, true, true)]
		[InlineData(HospitalAppointmentStatus.Arrived, true, true)]
		[InlineData(HospitalAppointmentStatus.NoShow, true, false)]
		[InlineData(HospitalAppointmentStatus.Cancelled, false, false)]
		[InlineData(HospitalAppointmentStatus.Booked, false, true)]
		public void A_missed_or_cancelled_visit_is_no_chair_time_and_a_waiting_one_is_not_yet_due(string status, bool due, bool used)
		{
			Assert.Equal(due, HospitalDentalKpiRules.FellDue(status));
			Assert.Equal(used, HospitalDentalKpiRules.UsedChair(status));
		}

		[Theory]
		[InlineData(90, 90)]
		[InlineData(7, 30)]
		[InlineData(365, 365)]
		public void Only_the_offered_periods(int asked, int got) => Assert.Equal(got, HospitalDentalKpiRules.Period(asked));
	}

	public class HospitalDentalKpiServiceTests
	{
		private static readonly DateTime Now = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Today = new(2026, 12, 13);
		private static BusinessContext Ctx() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		[Fact]
		public async Task The_figures_come_from_the_work_the_chairs_the_decisions_and_the_payments_of_the_period()
		{
			using var host = new PlatformTestHost();
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var pricing = new HospitalPricingService(db, access);
			var dental = new HospitalDentalService(db, access, new HospitalInsuranceService(db, access), pricing);

			var a = new HospitalPractitioner { CompanyId = 1, Name = "أ", NameEn = "Dr A", IsActive = true };
			var b = new HospitalPractitioner { CompanyId = 1, Name = "ب", NameEn = "Dr B", IsActive = true };
			var c1 = new HospitalDentalChair { CompanyId = 1, Code = "C1", Name = "ك1", NameEn = "Chair 1", SortOrder = 1 };
			var c2 = new HospitalDentalChair { CompanyId = 1, Code = "C2", Name = "ك2", NameEn = "Chair 2", SortOrder = 2 };
			db.AddRange(a, b, c1, c2);
			db.Add(new HospitalDentalProcedure { CompanyId = 1, ServiceId = 77, Category = HospitalDentalCategory.Preventive });
			var plan = new HospitalDentalPlan { CompanyId = 1, PlanNo = "TP-K-1", PatientId = 100, CreatedAt = Now };
			db.Add(plan); await db.SaveChangesAsync();
			plan.PractitionerId = a.ID;

			HospitalDentalPlanPhase Phase(int seq, string decision, DateTime? at) => new() { CompanyId = 1, PlanId = plan.ID, Seq = seq, Title = "ف", TitleEn = "P", Decision = decision, DecidedAt = at };
			var accepted = Phase(1, HospitalDentalDecision.Accepted, Now.AddDays(-2));
			var declined = Phase(2, HospitalDentalDecision.Declined, Now.AddDays(-1));
			var pending = Phase(3, HospitalDentalDecision.Pending, null);
			db.AddRange(accepted, declined, pending); await db.SaveChangesAsync();

			HospitalDentalPlanLine Line(int phase, decimal fee, string status, DateTime? done) => new() { CompanyId = 1, PlanId = plan.ID, PhaseId = phase, ServiceId = 1, Fee = fee, Status = status, CompletedAt = done, CreatedAt = Now };
			var crown = Line(accepted.ID, 200m, HospitalDentalLineStatus.Completed, Now.AddDays(-1)); crown.BillLineId = 5;          // the plan's dentist (A), billed
			var filling = Line(accepted.ID, 90m, HospitalDentalLineStatus.Completed, Now.AddDays(-3)); filling.ListFee = 100m; filling.ProviderId = b.ID;   // B, 10 discounted
			var old = Line(accepted.ID, 500m, HospitalDentalLineStatus.Completed, Now.AddDays(-40));                                   // before the period
			var refused = Line(declined.ID, 300m, HospitalDentalLineStatus.Cancelled, null);
			var waiting = Line(pending.ID, 999m, HospitalDentalLineStatus.Planned, null);
			db.AddRange(crown, filling, old, refused, waiting); await db.SaveChangesAsync();

			int slot = 0;
			async Task Visit(HospitalDentalChair chair, HospitalPractitioner who, int patient, DateTime day, string status, int minutes, int? service = null, int? line = null)
			{
				var ap = new HospitalAppointment { CompanyId = 1, PatientId = patient, PractitionerId = who.ID, AppointmentDate = day, StartMinute = 480 + 60 * slot++, DurationMinutes = minutes, Status = status, CreatedAt = Now };
				db.Add(ap); await db.SaveChangesAsync();
				db.Add(new HospitalDentalVisit { CompanyId = 1, AppointmentId = ap.ID, ChairId = chair.ID, ServiceId = service, PlanLineId = line }); await db.SaveChangesAsync();
			}
			await Visit(c1, a, 100, Today.AddDays(-1), HospitalAppointmentStatus.Done, 60, line: crown.ID);
			await Visit(c1, a, 101, Today.AddDays(-1), HospitalAppointmentStatus.NoShow, 30);
			await Visit(c1, b, 102, Today.AddDays(-2), HospitalAppointmentStatus.Done, 30, service: 77);
			await Visit(c2, b, 103, Today.AddDays(-2), HospitalAppointmentStatus.Cancelled, 60);
			await Visit(c2, b, 200, Today.AddDays(3), HospitalAppointmentStatus.Booked, 30);   // after today: not in the period, but a booking ahead

			db.Add(new HospitalDentalRecall { CompanyId = 1, PatientId = 200, DueDate = Today.AddDays(10), UpdatedAt = Now });   // due soon, booked
			db.Add(new HospitalDentalRecall { CompanyId = 1, PatientId = 300, DueDate = Today.AddDays(-5), UpdatedAt = Now });   // overdue
			db.Add(new HospitalDentalRecall { CompanyId = 1, PatientId = 400, DueDate = Today.AddMonths(3), UpdatedAt = Now });  // not yet
			db.Add(new HospitalPatientDeposit { CompanyId = 1, DepositNo = "DEP-K1", PatientId = 100, Amount = 100m, Refunded = 20m, ShiftId = 1, CashierEmployeeId = 7, ReceivedAt = Now.AddDays(-1), DentalPlanId = plan.ID });
			db.Add(new HospitalPatientDeposit { CompanyId = 1, DepositNo = "DEP-K2", PatientId = 100, Amount = 50m, ShiftId = 1, CashierEmployeeId = 7, ReceivedAt = Now.AddDays(-1) });   // not toward a plan
			await db.SaveChangesAsync();

			var k = await new HospitalDentalKpiService(db, access, dental).KpisAsync(Ctx(), 30, Now, Today);
			Assert.NotNull(k);
			Assert.Equal((290m, 2, 1, 200m, 10m, 80m), (k!.Production, k.Procedures, k.Patients, k.Billed, k.DiscountGiven, k.Collected));
			Assert.Equal((90, 2, 2, 5), (k.BookedMinutes, k.OpenDays, k.Chairs, k.UtilisationPct!.Value));
			Assert.Equal((3, 1, 33), (k.Due, k.NoShows, k.NoShowPct!.Value));
			Assert.Equal((1, 50, 1), (k.PreventiveDone, k.RecallBookedPct!.Value, k.RecallOverdue));
			Assert.Equal((1, 1, 50, 800m, 1100m, 73), (k.Accepted, k.Declined, k.AcceptancePct!.Value, k.AcceptedValue, k.ProposedValue, k.AcceptedValuePct!.Value));

			Assert.Equal(new int?[] { a.ID, b.ID }, k.Dentists.Select(d => d.DentistId).ToArray());
			var da = k.Dentists[0]; var dbb = k.Dentists[1];
			Assert.Equal((200m, 1, 1, 1, 50, 50), (da.Production, da.Procedures, da.Visits, da.NoShows, da.NoShowPct!.Value, da.AcceptancePct!.Value));
			Assert.Equal((90m, 1, 1, 0, 0), (dbb.Production, dbb.Procedures, dbb.Visits, dbb.NoShows, dbb.Accepted));   // the cancelled visit is no visit
			Assert.Equal("Dr A", da.NameEn);

			var r1 = k.ChairRows.Single(x => x.ChairId == c1.ID); var r2 = k.ChairRows.Single(x => x.ChairId == c2.ID);
			Assert.Equal((200m, 2, 90, 9, 1), (r1.Production, r1.Visits, r1.BookedMinutes, r1.UtilisationPct!.Value, r1.NoShows));
			Assert.Equal((0m, 0, 0, 0), (r2.Production, r2.Visits, r2.BookedMinutes, r2.UtilisationPct!.Value));
		}

		[Fact]
		public async Task An_empty_practice_shows_nothing_rather_than_a_false_zero()
		{
			using var host = new PlatformTestHost();
			var access = new HospitalAccessService(new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var dental = new HospitalDentalService(host.Db, access, new HospitalInsuranceService(host.Db, access), new HospitalPricingService(host.Db, access));
			var k = (await new HospitalDentalKpiService(host.Db, access, dental).KpisAsync(Ctx(), 90, Now, Today))!;
			Assert.Equal(0m, k.Production);
			Assert.Null(k.UtilisationPct); Assert.Null(k.NoShowPct); Assert.Null(k.AcceptancePct); Assert.Null(k.RecallBookedPct);
			Assert.Empty(k.Dentists);
		}
	}
}
