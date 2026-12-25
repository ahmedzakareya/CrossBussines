using System.Reflection;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// SQL-151: the pharmacy's cart fill supplies a continuous infusion in bags - its rate over the window, less the running
	/// bag and the bags already sent, over what one bag gives before it is changed; rounded up unless the pharmacy chose
	/// whole bags; nothing for a bag paused past its hang time or past the doctor's stop; a red line with no bag volume.
	/// And the two doors of the MAR: the station's Start takes a waiting pharmacy bag through the delivery path, which
	/// itself records through the core - never the other way round.
	public class HospitalInfusionFillTests
	{
		static readonly DateTime T0 = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
		static readonly DateTime T24 = T0.AddHours(24);
		static HospitalMedOrder Iv(decimal? bag = 1000m, decimal mlh = 100m, decimal? conc = null, DateTime? stop = null) =>
			new() { ID = 7, Route = HospitalMedRoute.Intravenous, RateValue = mlh, RateUnit = HospitalIvRateUnit.MlH, RateMlH = mlh, VtbiMl = bag, ConcVolumeMl = conc, Status = HospitalMedOrderStatus.Active, StoppedAt = stop };
		static readonly HospitalInfusionNow NotStarted = new(HospitalInfusionState.NotStarted, null, null);

		/// A dose in litres: "1 L", "1.5L", "١٫٥ لتر", "٢ ل" are read as millilitres by both readers - the dose checks and
		/// the cart fill - and "mL" / "مل" stay millilitres, never litres.
		[Theory]
		[InlineData("1 L", 1000)]
		[InlineData("1 l", 1000)]
		[InlineData("1.5L", 1500)]
		[InlineData("0.5 litre", 500)]
		[InlineData("2 liters", 2000)]
		[InlineData("1 لتر", 1000)]
		[InlineData("٢ لترات", 2000)]
		[InlineData("٢ ل", 2000)]
		[InlineData("١٫٥ لتر", 1500)]
		[InlineData("١٫٥L", 1500)]
		[InlineData("500 mL", 500)]
		[InlineData("500mL", 500)]
		[InlineData("٥٠٠ مل", 500)]
		[InlineData("250 ml", 250)]
		public void A_dose_in_litres_is_read_as_millilitres_and_mL_stays_millilitres(string dose, int ml)
		{
			Assert.Equal<(decimal, string)?>(((decimal)ml, HospitalDoseUnit.Ml), HospitalDrugSafetyRules.ParseDose(dose));
			// The cart fill: a 500 mL bag; the dose over the bag, rounded up to a half bag.
			var (units, exact) = HospitalCartFillRules.UnitsPerDose(dose, 500m, "mL");
			Assert.True(exact);
			Assert.Equal(Math.Max(0.5m, Math.Ceiling(ml / 500m * 2) / 2), units);
		}

		[Theory]
		[InlineData("1 Lx")]
		[InlineData("1 لكل")]
		public void A_word_that_only_starts_with_a_litre_letter_is_not_a_litre(string dose) =>
			Assert.Null(HospitalDrugSafetyRules.ParseDose(dose));

		static HospitalInfusionBags Bags(HospitalMedOrder o, HospitalInfusionNow now, int waiting = 0, int hang = 24, bool whole = false, DateTime? nowUtc = null) =>
			HospitalCartFillRules.InfusionBags(o, now, T0, T24, nowUtc ?? T0, waiting, hang, whole);

		[Fact]
		public void A_day_at_its_rate_is_rounded_up_to_bags_unless_the_pharmacy_chose_whole_bags()
		{
			var b = Bags(Iv(), NotStarted);                       // 2400 mL over 1000 mL bags
			Assert.Equal((3, 1000m, HospitalCartLineState.Fill), (b.Bags, b.BagMl, b.State));
			Assert.Equal(2, Bags(Iv(), NotStarted, whole: true).Bags);
			Assert.Equal(3, Bags(Iv(bag: 800m), NotStarted, whole: true).Bags);   // exactly three bags: the same either way
		}

		[Fact]
		public void The_running_bag_covers_the_window_until_it_ends()
		{
			var running = new HospitalInfusionNow(HospitalInfusionState.Running, T0.AddHours(-2), T0.AddHours(8));   // 1000 mL at 100 mL/h
			Assert.Equal(2, Bags(Iv(), running).Bags);            // 16 h left: 1600 mL
			Assert.Equal(1, Bags(Iv(), running, whole: true).Bags);
			Assert.Equal(960, Bags(Iv(), running).AfterRunningMin);   // the bags sent cover the 16 h after it ends
			Assert.Null(Bags(Iv(), NotStarted).AfterRunningMin);
		}

		[Fact]
		public void Bags_already_sent_and_not_started_are_taken_off()
		{
			Assert.Equal(1, Bags(Iv(), NotStarted, waiting: 2).Bags);
			var b = Bags(Iv(), NotStarted, waiting: 3);
			Assert.Equal((0, HospitalCartLineState.OnWard), (b.Bags, b.State));
		}

		[Fact]
		public void A_bag_gives_only_what_runs_in_its_hang_time()
		{
			// 100 mL at 2 mL/h would run 50 h; changed at 12 h it gives 24 mL: the day needs two bags, not one
			Assert.Equal(2, Bags(Iv(bag: 100m, mlh: 2m), NotStarted, hang: 12).Bags);
			Assert.Equal(1, Bags(Iv(bag: 100m, mlh: 2m), NotStarted, hang: 48).Bags);
			Assert.Equal(24m, HospitalCartFillRules.UsefulMl(100m, 2m, 12));
		}

		[Fact]
		public void A_bag_paused_past_its_hang_time_gets_nothing_a_short_pause_still_counts()
		{
			var longPause = new HospitalInfusionNow(HospitalInfusionState.Paused, T0.AddHours(-25), null, PausedAt: T0.AddHours(-23));
			var held = Bags(Iv(), longPause);
			Assert.Equal((0, HospitalCartLineState.Held), (held.Bags, held.State));
			var shortPause = new HospitalInfusionNow(HospitalInfusionState.Paused, T0.AddHours(-2), null, PausedAt: T0.AddHours(-1));
			Assert.Equal(1, Bags(Iv(), shortPause).Bags);         // changed at its hang time, 22 h in: 200 mL more
		}

		[Fact]
		public void Nothing_past_the_doctors_stop()
		{
			Assert.Equal(1, Bags(Iv(stop: T0.AddHours(6)), NotStarted).Bags);
			var b = Bags(Iv(stop: T0.AddHours(-1)), NotStarted);
			Assert.Equal((0, HospitalCartLineState.NoDose), (b.Bags, b.State));
		}

		[Fact]
		public void No_bag_volume_is_said_in_red_never_a_silent_zero()
		{
			var b = Bags(Iv(bag: null), NotStarted);
			Assert.Equal((0, (decimal?)null, HospitalCartLineState.NoBagVolume), (b.Bags, b.BagMl, b.State));
			Assert.Equal(50m, Bags(Iv(bag: null, conc: 50m), NotStarted).BagMl);   // the bag the drug is mixed in
		}

		[Fact]
		public void The_bags_on_their_way_are_capped_at_two_days()
		{
			Assert.Equal(5, HospitalCartFillRules.MaxOpenBags(Iv(), 24));                       // 4800 mL over 1000 mL bags
			Assert.Equal(4, HospitalCartFillRules.MaxOpenBags(Iv(bag: 100m, mlh: 2m), 12));      // 96 mL over 24 mL useful
			Assert.Equal(1, HospitalCartFillRules.MaxOpenBags(Iv(bag: null), 24));
		}

		[Fact]
		public void A_drug_bag_takes_the_drug_mixed_in_it_a_fluid_bag_its_written_content()
		{
			var drug = new HospitalMedOrder { Dose = "2 mg", RateMlH = 2m, VtbiMl = 48m, ConcAmount = 50m, ConcUnit = "mg", ConcVolumeMl = 50m };
			Assert.Equal((10m, true), HospitalCartFillRules.UnitsPerBag(drug, 5m, "mg"));       // 50 mg in the syringe: ten 5 mg ampoules, not the hourly 2 mg
			Assert.Equal((1m, true), HospitalCartFillRules.UnitsPerBag(new HospitalMedOrder { Dose = "1000 mL", RateMlH = 125m, VtbiMl = 1000m }, 1000m, "mL"));     // 1000 mL of saline: one bag
			Assert.Equal((1m, true), HospitalCartFillRules.UnitsPerBag(new HospitalMedOrder { Dose = "1 g", RateMlH = 200m, VtbiMl = 100m }, 1m, "g"));
		}

		[Fact]
		public void A_bag_that_runs_through_in_under_an_hour_is_checked_not_filled()
		{
			var b = Bags(Iv(bag: 100m, mlh: 200m), NotStarted);   // 100 mL at 200 mL/h: 30 minutes, an antibiotic written with a rate
			Assert.Equal((0, HospitalCartLineState.CheckOrder), (b.Bags, b.State));
			Assert.True(HospitalCartFillRules.ShortBag(Iv(bag: 100m, mlh: 200m)));
			Assert.False(HospitalCartFillRules.ShortBag(Iv(bag: 100m, mlh: 100m)));   // an hour exactly is a bag
			Assert.Equal(24, Bags(Iv(bag: 100m, mlh: 100m), NotStarted).Bags);
		}

		[Fact]
		public void A_lines_state_says_what_is_wrong_with_the_order_first_then_where_it_comes_from()
		{
			string S(bool stocked = true, string? inf = null, bool cabinet = false, bool onWay = false, int doses = 2, bool covers = true) =>
				HospitalCartFillRules.LineState(stocked, inf, cabinet, onWay, doses, covers);
			foreach (var flag in new[] { HospitalCartLineState.CheckOrder, HospitalCartLineState.NoBagVolume, HospitalCartLineState.Held })
			{
				Assert.Equal(flag, S(inf: flag, cabinet: true));      // order 41: a cabinet drug, still «check the order»
				Assert.Equal(flag, S(stocked: false, inf: flag));
			}
			Assert.Equal(HospitalCartLineState.NotStocked, S(stocked: false, cabinet: true));
			Assert.Equal(HospitalCartLineState.Cabinet, S(inf: HospitalCartLineState.OnWard, cabinet: true));
			Assert.Equal(HospitalCartLineState.OnWard, S(inf: HospitalCartLineState.OnWard, onWay: true));
			Assert.Equal(HospitalCartLineState.Fill, S(inf: HospitalCartLineState.Fill, onWay: true));   // an infusion's waiting bags are counted, not «on its way»
			Assert.Equal(HospitalCartLineState.OnItsWay, S(onWay: true));
			Assert.Equal(HospitalCartLineState.NoDose, S(doses: 0, covers: false));
			Assert.Equal(HospitalCartLineState.Short, S(covers: false));
			Assert.Equal(HospitalCartLineState.Fill, S());
		}

		static List<MethodBase> Calls(Type t)
		{
			var found = new List<MethodBase>();
			foreach (var type in new[] { t }.Concat(t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)))
				foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					var il = m.GetMethodBody()?.GetILAsByteArray();
					if (il == null) continue;
					for (int i = 0; i + 4 < il.Length; i++)
					{
						if (il[i] != 0x28 && il[i] != 0x6F) continue;   // call, callvirt
						try { if (type.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)) is MethodBase mb && mb.DeclaringType == typeof(HospitalNursingService)) found.Add(mb); }
						catch (ArgumentException) { }
						catch (BadImageFormatException) { }
					}
				}
			return found;
		}

		[Fact]
		public void The_delivery_path_records_through_the_core_and_the_station_through_the_door()
		{
			var routing = Calls(typeof(HospitalMedRoutingService)).Select(m => m.Name).ToList();
			Assert.Contains("RecordCoreAsync", routing);
			Assert.DoesNotContain("RecordAsync", routing);     // else a Start would look for a bag inside its own delivery
			var station = Calls(typeof(CrossBuy.Controllers.HospitalController)).Select(m => m.Name).ToList();
			Assert.Contains("RecordAsync", station);
			Assert.DoesNotContain("RecordCoreAsync", station); // else a waiting pharmacy bag would be bypassed, uncharged
		}

		// ---- Pump bag reading: the pump's own reading of the running bag ----
		static readonly DateTime Bag0 = T0.AddHours(-2);   // the bag started two hours ago: 1000 mL at 100 mL/h, ends at T0+8h
		static readonly HospitalInfusionNow Running8h = new(HospitalInfusionState.Running, Bag0, T0.AddHours(8));
		static HospitalPumpBagReading Read(DateTime at, decimal infused, DateTime? sent = null, int order = 7, DateTime? next = null, decimal vtbi = 1000m) =>
			new(order, sent ?? Bag0.AddMinutes(1), next, at, 100m, infused, vtbi);
		static HospitalBagLeft Left(HospitalInfusionNow now, HospitalPumpBagReading? r, bool waiting = false) =>
			HospitalBagLeftRules.Left(now, 100m, 1000m, r, waiting, T0)!;

		[Fact]
		public void Only_a_reading_of_this_bag_counts()
		{
			Assert.True(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-5), 200m), 7, Bag0));
			Assert.False(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-5), 200m, order: 8), 7, Bag0));                          // another order's programme
			Assert.False(HospitalBagLeftRules.SameBag(Read(Bag0.AddMinutes(-10), 990m, sent: Bag0.AddMinutes(-20)), 7, Bag0));   // read before this bag started
			Assert.False(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-5), 990m, sent: Bag0.AddHours(-9)), 7, Bag0));          // the old bag's programme
			Assert.True(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-5), 200m, sent: Bag0.AddMinutes(-20)), 7, Bag0));        // set at the pump just before the start
			Assert.False(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-5), 200m, next: T0.AddMinutes(-30)), 7, Bag0));        // the pump took another programme since
			var sent = T0.AddMinutes(-10).AddMilliseconds(540);   // the pump's answer, stamped in whole seconds, reads a moment before the programme
			Assert.True(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-10), 0m, sent: sent), 7, Bag0));
			Assert.False(HospitalBagLeftRules.SameBag(Read(T0.AddMinutes(-12), 0m, sent: sent), 7, Bag0));
			// an older bag's reading never reaches the card: the clock is shown
			var old = Left(Running8h, Read(T0.AddMinutes(-5), 990m, sent: Bag0.AddHours(-9)));
			Assert.Equal((HospitalBagLeftRules.Clock, 800m, false), (old.Source, old.Ml, old.StalePump));
		}

		[Fact]
		public void A_fresh_pump_reading_wins_and_a_stale_one_falls_back_to_the_clock_and_says_so()
		{
			var fresh = Left(Running8h, Read(T0.AddMinutes(-6), 194m));   // 806 mL at its reading, 10 mL run since
			Assert.Equal((HospitalBagLeftRules.Pump, 796m, 477, false, false), (fresh.Source, fresh.Ml, fresh.Minutes, fresh.StalePump, fresh.Disagree));
			var stale = Left(Running8h, Read(T0.AddMinutes(-16), 150m));
			Assert.Equal((HospitalBagLeftRules.Clock, 800m, 480, true), (stale.Source, stale.Ml, stale.Minutes, stale.StalePump));
			var none = Left(Running8h, null);
			Assert.Equal((HospitalBagLeftRules.Clock, false), (none.Source, none.StalePump));
		}

		[Fact]
		public void Pump_and_clock_more_than_a_fifth_of_the_bag_apart_show_both_and_the_pump_drives_the_alert()
		{
			var near = Left(Running8h, Read(T0, 350m));   // pump 650, clock 800: 150 mL apart, under 200
			Assert.False(near.Disagree);
			var far = Left(Running8h, Read(T0, 960m));    // pump 40 mL (24 min), clock 800 mL
			Assert.Equal((true, 40m, 800m, 24, true), (far.Disagree, far.Ml, far.ClockMl, far.Minutes, far.NextBagMissing));
		}

		[Fact]
		public void Next_bag_alert_only_when_running_with_no_bag_waiting()
		{
			var nearEnd = new HospitalInfusionNow(HospitalInfusionState.Running, Bag0, T0.AddMinutes(40));
			Assert.True(Left(nearEnd, null).NextBagMissing);                  // the clock alone, no pump
			Assert.False(Left(nearEnd, null, waiting: true).NextBagMissing);   // a bag from the pharmacy waits on the ward
			Assert.False(Left(Running8h, null).NextBagMissing);
			var paused = new HospitalInfusionNow(HospitalInfusionState.Paused, Bag0, null, PausedAt: T0.AddMinutes(-10));
			var p = Left(paused, Read(T0.AddMinutes(-2), 990m));
			Assert.Equal((HospitalBagLeftRules.Pump, 10m, false), (p.Source, p.Ml, p.NextBagMissing));   // paused: the pump's figure, never the alert
			Assert.Null(HospitalBagLeftRules.Left(new HospitalInfusionNow(HospitalInfusionState.Stopped, Bag0, T0.AddMinutes(-5)), 100m, 1000m, Read(T0, 990m), false, T0));   // the doctor's Stop
			Assert.Null(HospitalBagLeftRules.Left(new HospitalInfusionNow(HospitalInfusionState.Ended, Bag0, T0.AddMinutes(-5)), 100m, 1000m, null, false, T0));
		}

		[Fact]
		public void The_simulated_pump_infuses_at_its_rate_up_to_its_volume()
		{
			Assert.Equal(31.3m, HospitalDeviceSimulatorRules.Infused(125m, 1000m, T0, T0.AddMinutes(15)));
			Assert.Equal(48m, HospitalDeviceSimulatorRules.Infused(2m, 48m, T0, T0.AddHours(30)));
			Assert.Equal(0m, HospitalDeviceSimulatorRules.Infused(80m, null, T0, T0));
			Assert.Contains("MDC_VOL_FLUID_DELIV^Volume infused^MDC||31.3|", HospitalDeviceSimulatorRules.PumpRunning("C1", "MRN-1", "B1", "Saline", 125m, 1000m, T0, 31.3m));
		}

		[Fact]
		public void The_next_bag_is_asked_with_the_pharmacys_right_through_the_delivery_path()
		{
			// SQL-156: the right is the service's (the pharmacy's, or the ward's where the settings allow it); the screen only reads
			var action = typeof(CrossBuy.Controllers.HospitalController).GetMethod("NursingNextBag")!;
			Assert.Equal(CrossBuy.BL.HospitalActions.Read, action.GetCustomAttribute<CrossBuy.Models.HospitalPermAttribute>()!.PermissionAction);
			var next = CallsTo(typeof(HospitalMedRoutingService), typeof(HospitalMedRoutingService), "NextBagAsync").Select(m => m.Name).ToList();
			Assert.Contains("CanAskNextBagAsync", next);
			Assert.Contains("CreateCoreAsync", next);    // the stop and admission checks, and the cap on bags on their way
			Assert.DoesNotContain("CreateAsync", next);  // else the ward's right would be refused by the pharmacy's
			var create = CallsTo(typeof(HospitalMedRoutingService), typeof(HospitalMedRoutingService), "CreateAsync").Select(m => m.Name).ToList();
			Assert.Contains("CreateCoreAsync", create);
		}

		[Fact]
		public void The_ward_asks_for_the_next_bag_only_where_the_pharmacy_allows_it()
		{
			Assert.True(HospitalMedRoutingRules.MayAskNextBag(true, false, null));     // the pharmacy, always
			Assert.False(HospitalMedRoutingRules.MayAskNextBag(false, true, null));    // the ward, by default: as before
			Assert.False(HospitalMedRoutingRules.MayAskNextBag(false, true, false));
			Assert.True(HospitalMedRoutingRules.MayAskNextBag(false, true, true));
			Assert.False(HospitalMedRoutingRules.MayAskNextBag(false, false, true));   // neither right
		}

		static List<MethodBase> CallsTo(Type t, Type target, string from)
		{
			var found = new List<MethodBase>();
			foreach (var type in new[] { t }.Concat(t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)).Where(x => x == t || x.Name.Contains(from)))
				foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					if (type == t && m.Name != from) continue;
					var il = m.GetMethodBody()?.GetILAsByteArray();
					if (il == null) continue;
					for (int i = 0; i + 4 < il.Length; i++)
					{
						if (il[i] != 0x28 && il[i] != 0x6F) continue;
						try { if (type.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)) is MethodBase mb && mb.DeclaringType == target) found.Add(mb); }
						catch (ArgumentException) { }
						catch (BadImageFormatException) { }
					}
				}
			return found;
		}
	}
}
