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

		// ---- SQL-149: the nurse records the actual end ----------------------------------------------------------

		static HospitalInfusionEnd End(DateTime at, string reason = HospitalInfusionEndReason.Completed, decimal? vol = 1000m) => new(at, reason, vol);

		[Fact]
		public void A_recorded_end_wins_over_the_worked_out_one()
		{
			var now = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(3), End(T0.AddHours(2), HospitalInfusionEndReason.LineRemoved, 250m));
			Assert.Equal((HospitalInfusionState.Ended, (DateTime?)T0, (DateTime?)T0.AddHours(2), HospitalInfusionEndReason.LineRemoved, (decimal?)250m),
				(now.State, now.Since, now.EndsAt, now.EndReason, now.VolumeMl));
			// recorded without the scan: the reason's code before the tab
			Assert.Equal(HospitalInfusionEndReason.Completed, HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(3), End(T0.AddHours(1), "Completed\tthe band is torn")).EndReason);
			// a worked-out end carries no reason
			Assert.Null(HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(9)).EndReason);
		}

		[Fact]
		public void An_end_of_an_earlier_bag_does_not_end_the_new_one_and_the_doctors_stop_still_wins()
		{
			var start2 = T0.AddHours(3);
			Assert.Equal(HospitalInfusionState.Running, HospitalInfusionRules.Now(Iv(), start2, T0.AddHours(4), End(T0.AddHours(2))).State);
			var stopped = Iv(); stopped.Status = HospitalMedOrderStatus.Stopped;
			Assert.Equal(HospitalInfusionState.Stopped, HospitalInfusionRules.Now(stopped, T0, T0.AddHours(4), End(T0.AddHours(2))).State);
		}

		[Fact]
		public void A_new_bag_starts_after_a_recorded_end()
		{
			Assert.Equal(HospitalInfusionRules.AlreadyRunning, HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(3)));
			Assert.Null(HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(3), End(T0.AddHours(2))));
		}

		[Fact]
		public void The_end_is_refused_with_the_field_it_is_about()
		{
			var now = T0.AddHours(3);
			var run = HospitalInfusionRules.Now(Iv(), T0, now);
			Assert.Null(HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, now, 1000m, now));
			Assert.Null(HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.LineRemoved, T0, null, now));            // at the start, no volume
			Assert.Equal(HospitalInfusionRules.FEndReason, HospitalInfusionRules.EndRefusal(run, null, now, null, now)!.Field);
			Assert.Equal(HospitalInfusionRules.FEndReason, HospitalInfusionRules.EndRefusal(run, "Paused", now, null, now)!.Field);  // pause is not an end
			Assert.Equal(HospitalInfusionRules.FEndAt, HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, T0.AddMinutes(-1), null, now)!.Field);
			Assert.Equal(HospitalInfusionRules.FEndAt, HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, now.AddMinutes(6), null, now)!.Field);
			Assert.Null(HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, now.AddMinutes(5), null, now));   // a clock a little ahead
			Assert.Equal(HospitalInfusionRules.FEndVolume, HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, now, 0m, now)!.Field);
			Assert.Equal(HospitalInfusionRules.FEndVolume, HospitalInfusionRules.EndRefusal(run, HospitalInfusionEndReason.Completed, now, 5000.01m, now)!.Field);
		}

		[Fact]
		public void Only_a_bag_that_runs_or_ran_out_unrecorded_is_ended()
		{
			Assert.Equal(HospitalInfusionRules.NotRunning, HospitalInfusionRules.EndRefusal(HospitalInfusionRules.Now(Iv(), null, T0), HospitalInfusionEndReason.Completed, T0, null, T0)!.Error);
			var ranOut = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(10));                                  // its worked-out end passed: the volume may still be written
			Assert.Null(HospitalInfusionRules.EndRefusal(ranOut, HospitalInfusionEndReason.Completed, T0.AddHours(8), 1000m, T0.AddHours(10)));
			var recorded = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(3), End(T0.AddHours(2)));          // not twice
			Assert.Equal(HospitalInfusionRules.NotRunning, HospitalInfusionRules.EndRefusal(recorded, HospitalInfusionEndReason.Completed, T0.AddHours(3), null, T0.AddHours(3))!.Error);
			var stopped = Iv(); stopped.Status = HospitalMedOrderStatus.Stopped;                                // the doctor's stop is the order's own
			Assert.Equal(HospitalInfusionRules.NotRunning, HospitalInfusionRules.EndRefusal(HospitalInfusionRules.Now(stopped, T0, T0.AddHours(1)), HospitalInfusionEndReason.Completed, T0.AddHours(1), null, T0.AddHours(1))!.Error);
			Assert.DoesNotContain(HospitalMarStatus.Ended, HospitalMarStatus.All);                                 // not an answer to a dose
		}
	}
}
