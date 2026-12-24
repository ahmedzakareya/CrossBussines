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

		// ---- SQL-150: pause and resume the same bag, and the bag that hangs too long -------------------------------

		static HospitalInfusionPause P(double h, string reason = HospitalInfusionPauseReason.Procedure) => new(T0.AddHours(h), true, reason);
		static HospitalInfusionPause Rz(double h) => new(T0.AddHours(h), false, HospitalMarStatus.Resumed);

		[Fact]
		public void An_open_pause_holds_it_paused_with_no_end()
		{
			var now = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(3), null, new[] { P(1, HospitalInfusionPauseReason.LineProblem) });
			Assert.Equal((HospitalInfusionState.Paused, (DateTime?)T0.AddHours(1), HospitalInfusionPauseReason.LineProblem, (DateTime?)null),
				(now.State, now.PausedAt, now.PauseReason, now.EndsAt));
			// even past the worked-out end: a paused bag has not run through
			Assert.Equal(HospitalInfusionState.Paused, HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(20), null, new[] { P(1) }).State);
		}

		[Fact]
		public void Closed_pauses_push_the_end_by_their_sum_and_a_stray_resume_is_ignored()
		{
			// 8 h bag; paused 1 h (1-2) and 30 min (4-4.5), and a resume with no pause before it at 0.5
			var ev = new[] { Rz(0.5), P(1), Rz(2), P(4), Rz(4.5) };
			var run = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(5), null, ev);
			Assert.Equal((HospitalInfusionState.Running, (DateTime?)T0.AddMinutes(480 + 90)), (run.State, run.EndsAt));
			Assert.Equal(HospitalInfusionState.Ended, HospitalInfusionRules.Now(Iv(), T0, T0.AddMinutes(570), null, ev).State);
			// a second pause while one is open changes nothing; an earlier bag's pauses are not this bag's
			Assert.Equal(TimeSpan.FromHours(1), HospitalInfusionRules.Pauses(T0, new[] { P(1), P(1.5), Rz(2) }).PausedFor);
			Assert.Equal(TimeSpan.Zero, HospitalInfusionRules.Pauses(T0.AddHours(3), new[] { P(1), Rz(2) }).PausedFor);
		}

		[Fact]
		public void It_is_paused_only_while_it_runs_and_resumed_only_while_paused()
		{
			var run = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(1));
			var paused = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(2), null, new[] { P(1) });
			Assert.Null(HospitalInfusionRules.PauseRefusal(run, HospitalInfusionPauseReason.DoctorAsked));
			Assert.Equal(HospitalInfusionRules.FPauseReason, HospitalInfusionRules.PauseRefusal(run, null)!.Field);
			Assert.Equal(HospitalInfusionRules.FPauseReason, HospitalInfusionRules.PauseRefusal(run, "Coffee")!.Field);
			Assert.Equal(HospitalInfusionRules.NotRunning, HospitalInfusionRules.PauseRefusal(paused, HospitalInfusionPauseReason.Procedure)!.Error);
			Assert.Equal(HospitalInfusionRules.NotRunning, HospitalInfusionRules.PauseRefusal(HospitalInfusionRules.Now(Iv(), null, T0), HospitalInfusionPauseReason.Procedure)!.Error);
			Assert.Null(HospitalInfusionRules.ResumeRefusal(paused));
			Assert.Equal(HospitalInfusionRules.NotPaused, HospitalInfusionRules.ResumeRefusal(run));
		}

		[Fact]
		public void A_paused_bag_is_never_started_again_but_can_be_ended()
		{
			var ev = new[] { P(1) };
			Assert.Equal(HospitalInfusionRules.IsPaused, HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(2), null, ev));
			Assert.Equal(HospitalInfusionRules.IsPaused, HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(30), null, ev));
			var paused = HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(2), null, ev);
			Assert.True(HospitalInfusionRules.CanEnd(paused));
			Assert.Null(HospitalInfusionRules.EndRefusal(paused, HospitalInfusionEndReason.LineRemoved, T0.AddHours(2), 120m, T0.AddHours(2)));
			// ended while paused: the recorded end wins, and a new bag may start
			Assert.Equal(HospitalInfusionState.Ended, HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(3), End(T0.AddHours(2)), ev).State);
			Assert.Null(HospitalInfusionRules.RecordRefusal(Iv(), null, HospitalMarStatus.Given, T0, T0.AddHours(3), End(T0.AddHours(2)), ev));
			Assert.DoesNotContain(HospitalMarStatus.Paused, HospitalMarStatus.All);
			Assert.DoesNotContain(HospitalMarStatus.Resumed, HospitalMarStatus.All);
		}

		[Fact]
		public void A_bag_hung_past_its_hours_warns_pauses_included()
		{
			var open = Iv(min: null, vtbi: null);                                                            // runs until stopped
			Assert.False(HospitalInfusionRules.HangsTooLong(HospitalInfusionRules.Now(open, T0, T0.AddHours(23)), T0.AddHours(23), 24));
			Assert.True(HospitalInfusionRules.HangsTooLong(HospitalInfusionRules.Now(open, T0, T0.AddHours(24)), T0.AddHours(24), 24));
			Assert.True(HospitalInfusionRules.HangsTooLong(HospitalInfusionRules.Now(open, T0, T0.AddHours(25), null, new[] { P(1) }), T0.AddHours(25), 24));   // paused all the while
			Assert.False(HospitalInfusionRules.HangsTooLong(HospitalInfusionRules.Now(Iv(), T0, T0.AddHours(25), End(T0.AddHours(8))), T0.AddHours(25), 24));   // ended
			Assert.Null(HospitalInfusionRules.HangHoursRefusal(null));
			Assert.Null(HospitalInfusionRules.HangHoursRefusal(24));
			Assert.Equal(HospitalInfusionRules.HangHoursRange, HospitalInfusionRules.HangHoursRefusal(11));
			Assert.Equal(HospitalInfusionRules.HangHoursRange, HospitalInfusionRules.HangHoursRefusal(169));
		}
	}
}
