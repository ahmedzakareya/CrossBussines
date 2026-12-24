using System.Globalization;
using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — SQL-148: AN INFUSION ORDER CARRIES ITS RATE AS NUMBERS. A continuous intravenous order states its rate and
	// unit: mL/h, or a dose rate (mcg/kg/min with the dosing weight, mg/h, units/h) with the bag's strength ("400 mg in
	// 250 mL"); the volume to be infused and the duration are optional. The server works the pump rate in mL/h out of these
	// at order entry - it never takes a number the screen worked out - and keeps it with the order, so the pump programme
	// reads numbers, not the doctor's text. An order is not edited after entry (it is stopped and written again), so this
	// is computed on that one path. Orders written before SQL-148 keep their rate in the dose text, read as a fallback.
	// ==========================================================================================
	public static class HospitalIvRateUnit
	{
		public const string MlH = "mL/h";
		public const string McgKgMin = "mcg/kg/min";
		public const string MgH = "mg/h";
		public const string UnitsH = "units/h";
		public static readonly string[] All = { MlH, McgKgMin, MgH, UnitsH };
	}

	public static class HospitalIvConcUnit
	{
		public const string Mcg = "mcg";
		public const string Mg = "mg";
		public const string Units = "units";
		public static readonly string[] All = { Mcg, Mg, Units };
	}

	/// What the doctor typed for an infusion (each field may be missing: the rules say which one is wrong).
	public sealed record HospitalIvRateInput(decimal? Rate, string? Unit, decimal? WeightKg, decimal? ConcAmount, string? ConcUnit, decimal? ConcVolumeMl,
		decimal? VtbiMl, int? DurationMin);

	/// A refusal names the field it is about, so the order window puts it in red under that field.
	public sealed record HospitalIvRateRefusal(string Field, string Error, object[] Args);

	/// Where a continuous infusion stands: not started, running (since, and until when), ended, or stopped by the doctor.
	public static class HospitalInfusionState
	{
		public const string NotStarted = "NotStarted", Running = "Running", Paused = "Paused", Ended = "Ended", Stopped = "Stopped";
	}

	/// EndReason and VolumeMl are set when the nurse recorded the end (SQL-149); a worked-out end has neither.
	/// SQL-150: PausedAt and PauseReason while it is paused; LongHang when the bag has hung past the hospital's hours.
	public sealed record HospitalInfusionNow(string State, DateTime? Since, DateTime? EndsAt, string? EndReason = null, decimal? VolumeMl = null,
		DateTime? PausedAt = null, string? PauseReason = null, bool LongHang = false);

	/// SQL-150: a pause (Pause = true, with its reason's code) or a resume on an infusion, at its time.
	public sealed record HospitalInfusionPause(DateTime At, bool Pause, string? Reason);

	/// SQL-149: the last end a nurse recorded on an infusion: when, why (the reason's code) and the volume infused.
	public sealed record HospitalInfusionEnd(DateTime EndAt, string Reason, decimal? VolumeMl);

	/// A continuous infusion has no dose times: the nurse STARTS it (a MAR entry with no due time, status Given - the
	/// bedside scan and a controlled drug's two signatures go with it), and it runs at its rate until its duration, or its
	/// volume at that rate, is through. SQL-149: the nurse records the actual end (the bag finished, the line removed),
	/// which wins over the worked-out one; a new bag is then started again. The doctor's Stop stays the order's own.
	public static class HospitalInfusionRules
	{
		public const string NoDoseTimes = "A continuous infusion has no dose times: start it";
		public const string AlreadyRunning = "The infusion is already running";
		public const string NotRunning = "The infusion is not running";
		public const string EndReasonRule = "Choose why the infusion ended";
		public const string EndTimeRule = "The end is between the start and now";
		public const string EndVolumeRule = "The volume infused is above 0 and at most 5000 mL";
		public const string WristOrReason = "Scan the patient's wristband, or write why it cannot be scanned";
		public const string IsPaused = "The infusion is paused: resume it";
		public const string NotPaused = "The infusion is not paused";
		public const string PauseReasonRule = "Choose why the infusion is paused";
		public const string HangHoursRange = "A bag hangs 12 to 168 hours";
		public const string FPauseReason = "pauseReason";
		/// SQL-151: the start of a bag that did not come from the pharmacy (an emergency bag from ward stock) - allowed,
		/// never charged, and never silent: the MAR start keeps this code as its reason, and the station marks the line.
		public const string NotFromPharmacy = "NotFromPharmacy";
		public const string StartFromItsDelivery = "A bag from the pharmacy is waiting for this infusion: start it from its delivery";
		public const int DefaultHangHours = 24, MinHangHours = 12, MaxHangHours = 168;
		// the fields of the end window
		public const string FEndReason = "endReason", FEndAt = "endAt", FEndVolume = "volumeMl";
		/// A clock a little ahead of the server's is not a future end.
		public const int EndAheadMinutes = 5;

		/// The reason's code: an end recorded without the wristband scan keeps why after a tab.
		public static string ReasonCode(string? reason) => reason == null ? "" : reason.Split('\t')[0];

		public static bool IsContinuous(HospitalMedOrder o) => o.RateMlH != null;

		public static DateTime? EndOf(HospitalMedOrder o, DateTime startUtc) =>
			o.DurationMin is int m ? startUtc.AddMinutes(m)
			: o.VtbiMl is decimal v && o.RateMlH is decimal r && r > 0 ? startUtc.AddMinutes((double)Math.Round(v / r * 60m, 0, MidpointRounding.AwayFromZero))
			: null;

		public static HospitalInfusionNow Now(HospitalMedOrder o, DateTime? lastStartUtc, DateTime nowUtc, HospitalInfusionEnd? lastEnd = null,
			IEnumerable<HospitalInfusionPause>? pauses = null)
		{
			if (o.Status == HospitalMedOrderStatus.Stopped) return new(HospitalInfusionState.Stopped, lastStartUtc, o.StoppedAt);
			if (lastStartUtc is not DateTime s) return new(HospitalInfusionState.NotStarted, null, null);
			// SQL-149: an end the nurse recorded for this bag wins over the worked-out one
			if (lastEnd is { } r && r.EndAt >= s) return new(HospitalInfusionState.Ended, s, r.EndAt, ReasonCode(r.Reason), r.VolumeMl);
			// SQL-150: this bag's pauses - a closed one pushes the end later by its length, an open one holds it paused
			var (pausedFor, openAt, openReason) = Pauses(s, pauses);
			if (openAt is DateTime pa) return new(HospitalInfusionState.Paused, s, null, PausedAt: pa, PauseReason: openReason);
			var end = EndOf(o, s) is DateTime e0 ? e0 + pausedFor : (DateTime?)null;
			return end is DateTime e && e <= nowUtc ? new(HospitalInfusionState.Ended, s, e) : new(HospitalInfusionState.Running, s, end);
		}

		/// SQL-150: the pauses of the bag started at startUtc, in order - the time they held it, and the one still open (with
		/// its reason). A resume with no pause open before it, and a second pause while one is open, change nothing.
		public static (TimeSpan PausedFor, DateTime? OpenAt, string? OpenReason) Pauses(DateTime startUtc, IEnumerable<HospitalInfusionPause>? pauses)
		{
			var held = TimeSpan.Zero; DateTime? open = null; string? why = null;
			foreach (var p in (pauses ?? Enumerable.Empty<HospitalInfusionPause>()).Where(p => p.At >= startUtc).OrderBy(p => p.At))
			{
				if (p.Pause) { if (open == null) { open = p.At; why = ReasonCode(p.Reason); } }
				else if (open is DateTime o0) { held += p.At - o0; open = null; why = null; }
			}
			return (held, open, why);
		}

		/// SQL-150: a bag that has hung past the hospital's hours since its start, pauses included - an infection-control risk:
		/// the station warns, and nothing is refused.
		public static bool HangsTooLong(HospitalInfusionNow now, DateTime nowUtc, int hangHours) =>
			now.State is HospitalInfusionState.Running or HospitalInfusionState.Paused && now.Since is DateTime s && nowUtc >= s.AddHours(hangHours);

		public static string? HangHoursRefusal(int? hours) => hours is int h && (h < MinHangHours || h > MaxHangHours) ? HangHoursRange : null;

		/// SQL-150: why this infusion cannot be paused (null = it can): it runs, and the reason is one of the list.
		public static HospitalIvRateRefusal? PauseRefusal(HospitalInfusionNow now, string? reason)
		{
			if (now.State != HospitalInfusionState.Running) return new("", NotRunning, Array.Empty<object>());
			if (reason == null || !HospitalInfusionPauseReason.All.Contains(reason)) return new(FPauseReason, PauseReasonRule, Array.Empty<object>());
			return null;
		}

		/// SQL-150: an infusion is resumed only while it is paused.
		public static string? ResumeRefusal(HospitalInfusionNow now) => now.State == HospitalInfusionState.Paused ? null : NotPaused;

		/// Why this entry cannot be recorded on a continuous infusion (null = it can): it has no due time, and it is not
		/// started again while it runs; a new bag starts once the last has run through.
		public static string? RecordRefusal(HospitalMedOrder o, DateTime? dueUtc, string status, DateTime? lastStartUtc, DateTime nowUtc, HospitalInfusionEnd? lastEnd = null,
			IEnumerable<HospitalInfusionPause>? pauses = null)
		{
			if (!IsContinuous(o)) return null;
			if (dueUtc != null) return NoDoseTimes;
			if (status != HospitalMarStatus.Given) return null;
			var state = Now(o, lastStartUtc, nowUtc, lastEnd, pauses).State;
			// SQL-150: a paused bag is resumed, never started again as a new (charged) bag
			return state == HospitalInfusionState.Running ? AlreadyRunning : state == HospitalInfusionState.Paused ? IsPaused : null;
		}

		/// SQL-149: whether the nurse can record this bag's end - it runs, or its worked-out end has passed with no end
		/// recorded (the volume infused is still worth writing). Not after the doctor's Stop, and not twice.
		public static bool CanEnd(HospitalInfusionNow now) =>
			now.State is HospitalInfusionState.Running or HospitalInfusionState.Paused || (now.State == HospitalInfusionState.Ended && now.EndReason == null);

		/// Why this end cannot be recorded (null = it can), naming the field it is about.
		public static HospitalIvRateRefusal? EndRefusal(HospitalInfusionNow now, string? reason, DateTime endUtc, decimal? volumeMl, DateTime nowUtc)
		{
			if (!CanEnd(now)) return new("", NotRunning, Array.Empty<object>());
			if (reason == null || !HospitalInfusionEndReason.All.Contains(reason)) return new(FEndReason, EndReasonRule, Array.Empty<object>());
			if ((now.Since is DateTime s && endUtc < s) || endUtc > nowUtc.AddMinutes(EndAheadMinutes)) return new(FEndAt, EndTimeRule, Array.Empty<object>());
			if (volumeMl is decimal v && (v <= 0 || v > HospitalIvRateRules.MaxVtbi)) return new(FEndVolume, EndVolumeRule, Array.Empty<object>());
			return null;
		}
	}

	public static class HospitalIvRateRules
	{
		// the fields of the order window
		public const string FRate = "rate", FUnit = "rateUnit", FWeight = "weightKg", FConcAmount = "concAmount", FConcUnit = "concUnit",
			FConcVolume = "concVolumeMl", FVtbi = "vtbiMl", FDuration = "durationMin", FRoute = "route";

		public const string NotIv = "Only an intravenous order runs on a pump";
		public const string NotPrn = "A continuous infusion is not an as-needed order";
		public const string RateRule = "Write the rate: a number above 0";
		public const string UnitRule = "Choose the rate's unit";
		public const string WeightRule = "A rate per kilogram needs the patient's weight (0.3 to 400 kg)";
		public const string StrengthRule = "A dose rate needs the bag's strength: the amount, and the volume it is in (up to 5000 mL)";
		public const string StrengthUnitRule = "The strength's unit does not match the rate: mcg or mg for mcg/kg/min and mg/h, units for units/h";
		public const string PumpRange = "The rate works out at {0} mL/h: a pump runs 0.1 to 999 mL/h";
		public const string VtbiRule = "The volume to be infused is above 0 and at most 5000 mL";
		public const string DurationRule = "The duration is 1 minute to 7 days";
		public const string Disagree = "Volume, rate and duration do not agree: {0} mL/h for {1} min gives {2} mL";

		public const decimal MinMlH = 0.1m, MaxMlH = 999m, MaxVtbi = 5000m, MinWeight = 0.3m, MaxWeight = 400m, MaxRate = 100000m, MaxConcAmount = 1000000m;
		public const int MaxDurationMin = 10080;

		static string N(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

		/// The pump rate in mL/h of a dose rate, rounded to 0.01 (null when a part it needs is missing or not of its kind).
		public static decimal? MlH(decimal? rate, string? unit, decimal? weightKg, decimal? concAmount, string? concUnit, decimal? concVolumeMl)
		{
			if (rate is not decimal r || r <= 0) return null;
			if (unit == HospitalIvRateUnit.MlH) return Math.Round(r, 2, MidpointRounding.AwayFromZero);
			if (concAmount is not decimal a || a <= 0 || concVolumeMl is not decimal v || v <= 0) return null;
			decimal? perMl = unit switch
			{
				// the strength in the rate's own amount per mL
				HospitalIvRateUnit.McgKgMin => concUnit == HospitalIvConcUnit.Mcg ? a / v : concUnit == HospitalIvConcUnit.Mg ? a * 1000m / v : null,
				HospitalIvRateUnit.MgH => concUnit == HospitalIvConcUnit.Mg ? a / v : concUnit == HospitalIvConcUnit.Mcg ? a / 1000m / v : null,
				HospitalIvRateUnit.UnitsH => concUnit == HospitalIvConcUnit.Units ? a / v : null,
				_ => null,
			};
			if (perMl is not decimal c || c <= 0) return null;
			decimal perHour = unit == HospitalIvRateUnit.McgKgMin ? (weightKg is decimal kg && kg > 0 ? r * kg * 60m : -1m) : r;
			return perHour <= 0 ? null : Math.Round(perHour / c, 2, MidpointRounding.AwayFromZero);
		}

		/// Why this infusion cannot be ordered (null: it can), with the field it is about.
		public static HospitalIvRateRefusal? Refusal(HospitalIvRateInput i, string? route, bool asNeeded)
		{
			static HospitalIvRateRefusal F(string field, string error, params object[] args) => new(field, error, args);
			if (route != HospitalMedRoute.Intravenous) return F(FRoute, NotIv);
			if (asNeeded) return F(FRate, NotPrn);
			if (i.Rate is not decimal r || r <= 0 || r > MaxRate) return F(FRate, RateRule);
			if (i.Unit is null || !HospitalIvRateUnit.All.Contains(i.Unit)) return F(FUnit, UnitRule);
			if (i.Unit == HospitalIvRateUnit.McgKgMin && (i.WeightKg is not decimal kg || kg < MinWeight || kg > MaxWeight)) return F(FWeight, WeightRule);
			if (i.Unit != HospitalIvRateUnit.MlH)
			{
				if (i.ConcAmount is not decimal a || a <= 0 || a > MaxConcAmount) return F(FConcAmount, StrengthRule);
				if (i.ConcVolumeMl is not decimal cv || cv <= 0 || cv > MaxVtbi) return F(FConcVolume, StrengthRule);
				if (i.ConcUnit is null || !HospitalIvConcUnit.All.Contains(i.ConcUnit)
					|| (i.Unit == HospitalIvRateUnit.UnitsH) != (i.ConcUnit == HospitalIvConcUnit.Units)) return F(FConcUnit, StrengthUnitRule);
			}
			var mlh = MlH(i.Rate, i.Unit, i.WeightKg, i.ConcAmount, i.ConcUnit, i.ConcVolumeMl);
			if (mlh is not decimal m || m < MinMlH || m > MaxMlH) return F(FRate, PumpRange, N(mlh ?? 0m));
			if (i.VtbiMl is decimal t && (t <= 0 || t > MaxVtbi)) return F(FVtbi, VtbiRule);
			if (i.DurationMin is int d && (d < 1 || d > MaxDurationMin)) return F(FDuration, DurationRule);
			if (i.VtbiMl is decimal vol && i.DurationMin is int min)
			{
				decimal gives = Math.Round(m * min / 60m, 2, MidpointRounding.AwayFromZero);
				if (Math.Abs(gives - vol) > vol * 0.05m) return F(FDuration, Disagree, N(m), min, N(gives));
			}
			return null;
		}

		/// The order as the pump runs it: the structured rate when the order has one, else the rate read from its text (an
		/// order written before SQL-148). FromText says which, so a screen can mark the older kind.
		public static (decimal? Rate, bool FromText) PumpRate(HospitalMedOrder o) =>
			o.RateMlH is decimal r ? (r, false) : (HospitalPumpProgramRules.RateOf(o.Dose), true);

		/// "5 mcg/kg/min = 13.13 mL/h", or "80 mL/h" (null: no structured rate).
		/// The dose rate the doctor wrote, when it is not already in mL/h ("2 mg/h"), so a pump screen shows it beside the mL/h the pump runs.
		public static string? DoseRate(HospitalMedOrder o) =>
			o.RateValue is not decimal r || o.RateUnit is null || o.RateUnit == HospitalIvRateUnit.MlH ? null : N(r) + " " + o.RateUnit;

		public static string? Describe(HospitalMedOrder o) =>
			o.RateMlH is not decimal m || o.RateValue is not decimal r || o.RateUnit is null ? null
			: o.RateUnit == HospitalIvRateUnit.MlH ? N(m) + " mL/h" : N(r) + " " + o.RateUnit + " = " + N(m) + " mL/h";
	}

	/// Pump bag reading (no schema; after SQL-151): the pump's own reading of what is left in the bag on the board. One reading of the same bag:
	/// the order's newest programme that the pump's reading confirmed (Verified), sent for this bag, and a reading of that
	/// pump taken after the bag's start and before the pump's next programme.
	public sealed record HospitalPumpBagReading(int OrderId, DateTime ProgramSentAt, DateTime? NextProgramAt, DateTime ReadAt, decimal? RateMlH, decimal? VolumeInfusedMl, decimal? VtbiMl);

	/// What is left in the running bag. Source: Pump (a fresh reading of this bag), Clock (worked out from the start, the
	/// rate and the pauses) or None. StalePump: the bag's pump reading is older than StaleMinutes, so the clock is shown
	/// and the card says so. Disagree: a fresh pump figure and the clock differ by more than DisagreeShare of the bag -
	/// both are shown, with a note to check the pump. NextBagMissing: under NextBagMinutes left (the pump's when fresh)
	/// and no bag from the pharmacy waiting on the ward - never while paused or after the doctor's Stop.
	public sealed record HospitalBagLeft(string Source, decimal? Ml, int? Minutes, decimal? ClockMl, int? ClockMinutes, DateTime? ReadAt,
		bool StalePump, bool Disagree, bool NextBagMissing);

	public static class HospitalBagLeftRules
	{
		public const string Pump = "Pump", Clock = "Clock", None = "None";
		public const int StaleMinutes = 15, NextBagMinutes = 60;
		public const decimal DisagreeShare = 0.20m;
		/// A programme sent up to this long before the nurse started the bag on the board is the bag's own (the nurse may
		/// set the pump first); one sent earlier belongs to an older bag.
		public static readonly TimeSpan ProgramGrace = TimeSpan.FromMinutes(30);
		/// A pump stamps its reading in whole seconds, by its own clock: the reading the pump sends as it takes a programme may
		/// read a moment before the programme's own time here.
		public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

		/// Rule 1: a reading belongs to the running bag only when it is of this order's programme, the programme was sent for
		/// this bag (not before ProgramGrace ahead of its start), and the reading was taken after the bag's start and after the
		/// programme, before the pump took another programme.
		public static bool SameBag(HospitalPumpBagReading r, int orderId, DateTime bagStartUtc) =>
			r.OrderId == orderId && r.ProgramSentAt >= bagStartUtc - ProgramGrace && r.ReadAt >= bagStartUtc && r.ReadAt >= r.ProgramSentAt - ClockSkew
			&& (r.NextProgramAt is not DateTime n || r.ReadAt < n);

		/// The pump's volume left at its reading: what it was set to infuse less what it has infused (null: it did not say).
		public static decimal? PumpMl(HospitalPumpBagReading r) =>
			r.VtbiMl is decimal v && r.VolumeInfusedMl is decimal i ? Math.Max(0m, v - i) : null;

		public static int? MinutesOf(decimal? ml, decimal? rate) =>
			ml is decimal m && rate is decimal r && r > 0 ? (int)Math.Floor(m / r * 60m) : null;

		public static HospitalBagLeft? Left(HospitalInfusionNow now, decimal? orderRate, decimal? bagMl, HospitalPumpBagReading? reading, bool bagWaiting, DateTime nowUtc)
		{
			bool running = now.State == HospitalInfusionState.Running, paused = now.State == HospitalInfusionState.Paused;
			if (!running && !paused) return null;   // not started, ended, or stopped by the doctor: no bag to watch
			decimal? clockMl = running && now.EndsAt is DateTime e && orderRate is decimal cr && cr > 0
				? Math.Round(Math.Max(0m, (decimal)(e - nowUtc).TotalHours * cr), 1, MidpointRounding.AwayFromZero) : null;
			if (clockMl is decimal cm && bagMl is decimal bm0 && cm > bm0) clockMl = bm0;
			int? clockMin = running && now.EndsAt is DateTime e2 ? Math.Max(0, (int)Math.Floor((e2 - nowUtc).TotalMinutes)) : null;

			var r = reading != null && now.Since is DateTime s && SameBag(reading, reading.OrderId, s) ? reading : null;
			decimal? pumpMl = r == null ? null : PumpMl(r);
			bool stale = r != null && pumpMl != null && nowUtc - r.ReadAt > TimeSpan.FromMinutes(StaleMinutes);
			if (stale) pumpMl = null;
			decimal? rate = r?.RateMlH is decimal rr && rr > 0 ? rr : orderRate;
			// a fresh reading taken minutes ago: what has run since, at the pump's rate, is taken off (not while paused)
			if (pumpMl is decimal pm && running && rate is decimal rt)
				pumpMl = Math.Round(Math.Max(0m, pm - (decimal)(nowUtc - r!.ReadAt).TotalHours * rt), 1, MidpointRounding.AwayFromZero);

			string source = pumpMl != null ? Pump : clockMl != null ? Clock : None;
			decimal? ml = pumpMl ?? clockMl;
			int? minutes = pumpMl != null ? (running ? MinutesOf(pumpMl, rate) : null) : clockMin;
			decimal? bag = bagMl ?? r?.VtbiMl;
			bool disagree = pumpMl is decimal p && clockMl is decimal c && bag is decimal b && b > 0 && Math.Abs(p - c) > b * DisagreeShare;
			bool missing = running && !bagWaiting && minutes is int m && m < NextBagMinutes;
			return new HospitalBagLeft(source, ml, minutes, clockMl, clockMin, r?.ReadAt, stale, disagree, missing);
		}
	}
}
