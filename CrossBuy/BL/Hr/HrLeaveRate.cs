namespace CrossBuy.BL.Hr
{
	// ==========================================================================================
	// §8 item 6 (2026-12-18): THE DAILY WAGE FOR LEAVE, from the country rule pack.
	//
	// LeaveAccrualService used to divide the total pay by a fixed 30, at DateTime.Today. Kuwait's pack says 26 wage
	// days, and the UAE's pays on the basic wage, so leave encashment, the leave provision, the leave line of a final
	// settlement and the default gratuity were all wrong for both. The pack now decides the wage (basic or total) and
	// the divisor; the caller decides the date. No pack means no figure: 0, which every caller refuses (fail closed,
	// the same rule as P0-2: never Kuwait's figures by default, never a built-in 30).
	//
	// The result is a RATE, kept unrounded, so the amount it multiplies rounds once (HrMoney, §8 P0-1).
	// ==========================================================================================
	public static class HrLeaveRate
	{
		public static decimal Daily(HrRules? rules, decimal basic, decimal total)
		{
			if (rules == null || rules.WageDaysPerMonth <= 0) return 0m;
			var wage = HrRules.IsBasic(rules) ? basic : total;
			return wage <= 0 ? 0m : wage / rules.WageDaysPerMonth;
		}
	}
}
