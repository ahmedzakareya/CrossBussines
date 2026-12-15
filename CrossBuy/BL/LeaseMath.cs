using System;
using System.Collections.Generic;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 22): IFRS 16 leases, lessee side. The pure arithmetic only:
	// the present value of the payments, the month-by-month liability schedule and the straight-line depreciation
	// of the right-of-use asset. Nothing here reads or writes the database; LeaseService posts what this computes
	// through JournalEntryService.

	public static class LeaseTimings
	{
		/// The payment falls at the end of each month.
		public const string Arrears = "Arrears";
		/// The payment falls at the start of each month.
		public const string Advance = "Advance";
		public static bool IsKnown(string? t) => t == Arrears || t == Advance;
	}

	public sealed record LeaseMonth(int No, DateTime PeriodDate, decimal Opening, decimal Interest, decimal Payment,
		decimal Principal, decimal Closing, decimal Depreciation);

	public sealed record LeasePlan(decimal Liability, decimal RightOfUse, IReadOnlyList<LeaseMonth> Months)
	{
		public decimal TotalInterest { get { var s = 0m; foreach (var m in Months) s += m.Interest; return s; } }
		public decimal TotalDepreciation { get { var s = 0m; foreach (var m in Months) s += m.Depreciation; return s; } }
	}

	public static class LeaseMath
	{
		/// IFRS 16's short-term exemption: a lease of 12 months or less is not put on the balance sheet.
		public const int MinTermMonths = 13;

		/// The monthly rate from the annual one (nominal, compounded monthly).
		public static decimal MonthlyRate(decimal annualRate) => annualRate / 12m;

		/// The present value of n equal payments, rounded once at the end to the currency's decimals (AwayFromZero).
		/// Arrears: P x (1 - (1+r)^-n) / r. Advance: the arrears value x (1+r). A zero rate: P x n.
		public static decimal PresentValue(decimal payment, int months, decimal annualRate, string timing, int decimals) =>
			Math.Round(ExactPresentValue(payment, months, annualRate, timing), decimals, MidpointRounding.AwayFromZero);

		/// The same value before rounding: the schedule runs on it, so rounding never compounds from month to month.
		public static decimal ExactPresentValue(decimal payment, int months, decimal annualRate, string timing)
		{
			if (months < 1) throw new ArgumentOutOfRangeException(nameof(months));
			if (!LeaseTimings.IsKnown(timing)) throw new ArgumentOutOfRangeException(nameof(timing));
			var r = MonthlyRate(annualRate);
			if (r == 0m) return payment * months;
			var growth = 1m;
			for (var i = 0; i < months; i++) growth *= 1m + r;
			var pv = payment * (1m - 1m / growth) / r;
			return timing == LeaseTimings.Advance ? pv * (1m + r) : pv;
		}

		/// The date month n (1-based) posts on. Arrears: the last day of the n-th month from the start month.
		/// Advance: the first day of that month, the day the payment falls due.
		public static DateTime PeriodDate(DateTime start, int n, string timing)
		{
			var first = new DateTime(start.Year, start.Month, 1).AddMonths(n - 1);
			return timing == LeaseTimings.Advance ? first : first.AddMonths(1).AddDays(-1);
		}

		/// The whole lease: the opening liability, the right-of-use asset and every month.
		/// The schedule runs on the EXACT balances (opening x (1+r) - payment, with the payment first in advance) and each
		/// month's opening and closing are those exact balances rounded to the currency's decimals. Principal is
		/// opening - closing and interest is payment - principal. So rounding never piles up into the last month, the
		/// liability closes at exactly zero, and interest is never negative (the payment sits on the currency's grid and
		/// rounding keeps order: payment + closing >= opening holds exactly, so it holds rounded).
		/// Depreciation is straight-line over the term, cut toward zero to the decimals; the last month takes the
		/// remainder, so the months add up to the right-of-use asset exactly.
		public static LeasePlan Plan(DateTime start, int months, decimal payment, decimal annualRate, string timing,
			decimal initialDirectCosts, int decimals)
		{
			if (months < 1) throw new ArgumentOutOfRangeException(nameof(months));
			decimal R(decimal v) => Math.Round(v, decimals, MidpointRounding.AwayFromZero);
			var exact = ExactPresentValue(payment, months, annualRate, timing);
			var liability = R(exact);
			var rou = liability + initialDirectCosts;
			var r = MonthlyRate(annualRate);
			var dep = Math.Round(rou / months, decimals, MidpointRounding.ToZero);
			var list = new List<LeaseMonth>(months);
			for (var n = 1; n <= months; n++)
			{
				var basis = timing == LeaseTimings.Advance ? exact - payment : exact;
				var exactClose = n == months ? 0m : basis * (1m + r) - (timing == LeaseTimings.Advance ? 0m : payment);
				var open = R(exact);
				var closing = R(exactClose);
				var principal = open - closing;
				var interest = payment - principal;
				var d = n == months ? rou - dep * (months - 1) : dep;
				list.Add(new LeaseMonth(n, PeriodDate(start, n, timing), open, interest, payment, principal, closing, d));
				exact = exactClose;
			}
			return new LeasePlan(liability, rou, list);
		}
	}
}
