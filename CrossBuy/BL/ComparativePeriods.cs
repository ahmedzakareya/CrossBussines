namespace CrossBuy.BL
{
	/// The two comparisons a statement offers. A code, never prose (it travels in the query string).
	public static class ComparisonModes
	{
		public const string PreviousPeriod = "prev";   // the period of equal length immediately before
		public const string PriorYear = "py";          // the same dates one year earlier
		public static readonly string[] All = { PreviousPeriod, PriorYear };
		public static bool IsValid(string? mode) => mode != null && All.Contains(mode);
	}

	/// Pure date arithmetic for comparative statements. No database, so every edge is pinned by a test.
	public static class ComparativePeriod
	{
		private static bool IsMonthEnd(DateTime d) => d.Day == DateTime.DaysInMonth(d.Year, d.Month);
		private static DateTime MonthEnd(int year, int month) => new(year, month, DateTime.DaysInMonth(year, month));

		/// The window to compare a [from, to] window with.
		/// Whole months (from on the 1st, to on a month-end) shift by whole months, so Q2 compares with Q1 and
		/// February with January, never with a 28-day slice of January. Any other window shifts by its length in days.
		/// The prior year keeps a month-end a month-end: 2024-02-29 compares with 2023-02-28, and 2025-02-28 with 2024-02-29.
		public static (DateTime From, DateTime To) PriorRange(DateTime from, DateTime to, string mode)
		{
			from = from.Date; to = to.Date;
			if (to < from) (from, to) = (to, from);
			if (mode == ComparisonModes.PriorYear)
				return (from.AddYears(-1), PriorAsOf(to, mode));

			if (from.Day == 1 && IsMonthEnd(to))
			{
				int months = (to.Year - from.Year) * 12 + to.Month - from.Month + 1;
				return (from.AddMonths(-months), from.AddDays(-1));
			}
			int days = (to - from).Days + 1;
			return (from.AddDays(-days), from.AddDays(-1));
		}

		/// The date to compare a point-in-time statement (balance sheet) with.
		/// Previous period = the last month-end before asOf (a month-end asOf compares with the month-end before it).
		/// Prior year = the same date a year earlier, a month-end staying a month-end.
		public static DateTime PriorAsOf(DateTime asOf, string mode)
		{
			asOf = asOf.Date;
			if (mode == ComparisonModes.PriorYear)
				return IsMonthEnd(asOf) ? MonthEnd(asOf.Year - 1, asOf.Month) : asOf.AddYears(-1);
			return new DateTime(asOf.Year, asOf.Month, 1).AddDays(-1);
		}
	}

	/// One account on a comparative statement: this period beside the comparison period.
	public class ComparativeLine
	{
		public int AccountId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string NameEn { get; set; } = "";
		public decimal Current { get; set; }
		public decimal Prior { get; set; }
		public decimal Change => Current - Prior;
		/// Change as a percentage of the prior amount's size; null when the prior amount is zero (no base to divide by).
		public decimal? ChangePercent => Prior == 0 ? null : Math.Round(Change / Math.Abs(Prior) * 100m, 1, MidpointRounding.AwayFromZero);
	}

	public static class Comparison
	{
		/// Every account that appears in EITHER period, matched by account id, ordered by code.
		/// An account with movement only in the prior period still shows (current 0) - dropping it would make the
		/// prior column's lines stop adding up to the prior total.
		public static List<ComparativeLine> Merge(IEnumerable<StatementLine> current, IEnumerable<StatementLine>? prior)
		{
			var map = new Dictionary<int, ComparativeLine>();
			foreach (var l in current)
				map[l.AccountId] = new ComparativeLine { AccountId = l.AccountId, Code = l.Code, NameAr = l.NameAr, NameEn = l.NameEn, Current = l.Amount };
			foreach (var l in prior ?? Enumerable.Empty<StatementLine>())
			{
				if (!map.TryGetValue(l.AccountId, out var c))
					map[l.AccountId] = c = new ComparativeLine { AccountId = l.AccountId, Code = l.Code, NameAr = l.NameAr, NameEn = l.NameEn };
				c.Prior += l.Amount;
			}
			return map.Values.OrderBy(c => c.Code, StringComparer.Ordinal).ToList();
		}

		/// The trial balance compared on each account's signed balance (per its normal side).
		public static List<ComparativeLine> Merge(IEnumerable<TrialBalanceRow> current, IEnumerable<TrialBalanceRow>? prior)
			=> Merge(current.Select(r => new StatementLine { AccountId = r.AccountId, Code = r.Code, NameAr = r.NameAr, NameEn = r.NameEn, Amount = r.Balance }),
					 prior?.Select(r => new StatementLine { AccountId = r.AccountId, Code = r.Code, NameAr = r.NameAr, NameEn = r.NameEn, Amount = r.Balance }));
	}
}
