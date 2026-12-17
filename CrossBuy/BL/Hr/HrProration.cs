namespace CrossBuy.BL.Hr
{
	// ==========================================================================================
	// §8 item 5a (2026-12-18): A JOINER'S OR LEAVER'S SHARE OF THE MONTH.
	//
	// Payroll paid every active employee a full month: a joiner on the 20th got the whole month, a future joiner who was
	// already active got it too, and a leaver whose settlement was posted mid-month dropped out of the month entirely.
	// The employed window is [max(joining, the 1st) .. min(termination, the last day)], counted on the pack's
	// ProrationBasis:
	//   calendar  - calendar days employed / calendar days in the month (the default);
	//   wageDays  - working days employed (the pack's Weekend excluded) / WageDaysPerMonth, capped at a full month.
	// A full month is exactly 1, so a full-month figure is computed exactly as it always was.
	// ==========================================================================================
	public static class HrProration
	{
		public const string Calendar = "calendar", WageDays = "wageDays";

		public static bool IsWageDays(HrRules? r) => string.Equals(r?.ProrationBasis, WageDays, StringComparison.OrdinalIgnoreCase);
		public static bool IsKnown(string? basis) => string.IsNullOrWhiteSpace(basis)
			|| string.Equals(basis, Calendar, StringComparison.OrdinalIgnoreCase) || string.Equals(basis, WageDays, StringComparison.OrdinalIgnoreCase);

		/// PaidDays of PeriodDays, and the fraction of the monthly wage they earn.
		public readonly record struct Share(decimal PaidDays, decimal PeriodDays, decimal Fraction)
		{
			public bool Full => Fraction == 1m;
		}

		public static Share For(HrRules? rules, DateTime joined, DateTime? left, int year, int month)
		{
			var first = new DateTime(year, month, 1);
			var last = first.AddMonths(1).AddDays(-1);
			var from = joined.Date > first ? joined.Date : first;
			var to = left.HasValue && left.Value.Date < last ? left.Value.Date : last;
			bool wage = IsWageDays(rules) && rules!.WageDaysPerMonth > 0;

			if (!wage)
			{
				decimal md = DateTime.DaysInMonth(year, month);
				if (to < from) return new(0m, md, 0m);
				if (from == first && to == last) return new(md, md, 1m);
				decimal paid = (to - from).Days + 1;
				return new(paid, md, paid / md);
			}

			var period = rules!.WageDaysPerMonth;
			if (to < from) return new(0m, period, 0m);
			if (from == first && to == last) return new(period, period, 1m);
			var weekend = (rules.Weekend ?? new()).Select(d => Enum.TryParse<DayOfWeek>(d, true, out var w) ? (DayOfWeek?)w : null)
				.Where(w => w.HasValue).Select(w => w!.Value).ToHashSet();
			decimal worked = 0;
			for (var d = from; d <= to; d = d.AddDays(1)) if (!weekend.Contains(d.DayOfWeek)) worked++;
			return new(worked, period, Math.Min(1m, worked / period));
		}
	}

	/// The statutory overtime pay by day type, on the FULL monthly wage the pack names (§8 item 5a: a joiner's or leaver's
	/// gross is prorated, but an hour of overtime is worth the same in a part month). Unrounded; the caller rounds once.
	/// The same arithmetic the payroll preview always used, moved here so it can be tested.
	public static class HrOvertimePay
	{
		public static decimal Amount(HrRules rp, decimal monthlyWage, int workingDayMinutes, int restDayMinutes, int holidayMinutes)
		{
			var hourly = monthlyWage / rp.WageDaysPerMonth / rp.HoursPerDay;
			var o = rp.Overtime;
			return hourly / 60m * (workingDayMinutes * o.WorkingDayPct + restDayMinutes * o.RestDayPct + holidayMinutes * o.HolidayPct) / 100m;
		}
	}
}
