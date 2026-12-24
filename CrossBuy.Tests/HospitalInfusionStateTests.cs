using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// SQL-148: a continuous infusion runs at its rate - it has no dose times, it is started, and it stands not started,
	/// running (until its duration or its volume is through), ended, or stopped.
	public class HospitalInfusionStateTests
	{
		static readonly DateTime T0 = new(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);
		static HospitalMedOrder Iv(int? min = 480, decimal? vtbi = 1000m, decimal? mlh = 125m, string hours = "08") =>
			new() { ID = 1, Route = HospitalMedRoute.Intravenous, Hours = hours, RateValue = mlh, RateUnit = mlh == null ? null : HospitalIvRateUnit.MlH, RateMlH = mlh, VtbiMl = vtbi, DurationMin = min, Status = HospitalMedOrderStatus.Active };

		[Fact]
		public void A_continuous_infusion_has_no_dose_hours_even_if_hours_were_saved()
		{
			Assert.Empty(HospitalNursingRules.DoseHours(Iv()));
			Assert.Equal(new[] { 8 }, HospitalNursingRules.DoseHours(Iv(mlh: null)));   // an older order, its rate in its text: scheduled as before
			Assert.Equal(new[] { 6, 14, 22 }, HospitalNursingRules.DoseHours(new HospitalMedOrder { Hours = "06,14,22" }));
		}

		[Fact]
		public void Its_order_needs_no_hours()
		{
			Assert.Null(HospitalNursingRules.OrderRefusal("Saline", "1000 mL", HospitalMedRoute.Intravenous, null, false, continuous: true));
			Assert.NotNull(HospitalNursingRules.OrderRefusal("Saline", "1000 mL", HospitalMedRoute.Intravenous, null, false));
		}

		[Fact]
		public void It_ends_at_its_duration_else_its_volume_at_its_rate()
		{
			Assert.Equal(T0.AddMinutes(480), HospitalInfusionRules.EndOf(Iv(), T0));
			Assert.Equal(T0.AddMinutes(480), HospitalInfusionRules.EndOf(Iv(min: null), T0));          // 1000 mL at 125 mL/h
			Assert.Null(HospitalInfusionRules.EndOf(Iv(min: null, vtbi: null), T0));                  // runs until stopped
		}

		[Fact]
		public void Where_it_stands()
		{
			Assert.Equal(HospitalInfusionState.NotStarted, HospitalInfusionRules.Now(Iv(), null, T0).State);
			var run = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(2));
			Assert.Equal((HospitalInfusionState.Running, (DateTime?)T0, (DateTime?)T0.AddMinutes(480)), (run.State, run.Since, run.EndsAt));
			Assert.Equal(HospitalInfusionState.Ended, HospitalInfusionRules.Now(Iv(), T0, T0.AddMinutes(480)).State);
			Assert.Equal(HospitalInfusionState.Running, HospitalInfusionRules.Now(Iv(min: null, vtbi: null), T0, T0.AddDays(3)).State);
			var stopped = Iv(); stopped.Status = HospitalMedOrderStatus.Stopped;
			Assert.Equal(HospitalInfusionState.Stopped, HospitalInfusionRules.Now(stopped, T0, T0.AddHours(1)).State);
		}

		[Fact]
		public void It_is_started_never_given_at_a_time_and_not_twice_while_it_runs()
		{
			Assert.Equal(HospitalInfusionRules.NoDoseTimes, HospitalInfusionRules.RecordRefusal(Iv(), T0, HospitalMarStatus.Given, null, T0));
			Assert.Null(HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, null, T0));                        // the first start
			Assert.Equal(HospitalInfusionRules.AlreadyRunning, HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(1)));
			Assert.Null(HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(9)));            // a new bag after the last ran through
			Assert.Null(HospitalInfusionRules.RecordRefusal(Iv(mlh: null), T0, HospitalMarStatus.Given, null, T0));                // a scheduled order: not this rule's business
		}
	}
}
