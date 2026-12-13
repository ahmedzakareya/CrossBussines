using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// THE FISCAL CALENDAR, IN ONE PLACE.
	//
	// A year was always 1 January to 31 December, written out twice (opening a year, creating a company),
	// and statements defaulted to "1 January of this year". A Kuwaiti company on an April-to-March year
	// therefore could not be served at all. The rules now:
	//   * a year starts on the 1st of ANY month and runs twelve months;
	//   * it has twelve monthly periods and a thirteenth ADJUSTMENT period on its last day, for the
	//     year-end entries an auditor asks for after December (or March) has been closed;
	//   * a new year continues from the last one, so a company that chose April keeps April;
	//   * "this year" for a statement default is the fiscal year that contains today.
	// =================================================================================================
	public static class FiscalCalendar
	{
		public const byte AdjustmentPeriodNo = 13;

		public static DateTime Start(int startYear, int startMonth) => new(startYear, startMonth, 1);
		public static DateTime End(int startYear, int startMonth) => Start(startYear, startMonth).AddYears(1).AddDays(-1);

		/// "2026" for a calendar year, "2026/2027" for one that crosses a new year.
		public static string Name(int startYear, int startMonth) => startMonth == 1 ? startYear.ToString() : $"{startYear}/{startYear + 1}";

		public static FiscalYear NewYear(int companyId, int startYear, int startMonth) => new()
		{
			CompanyID = companyId,
			Name = Name(startYear, startMonth),
			StartDate = Start(startYear, startMonth),
			EndDate = End(startYear, startMonth),
			Status = "Open",
		};

		/// Twelve monthly periods and the adjustment period, for a year already saved (it needs its id).
		public static List<FiscalPeriod> Periods(FiscalYear year)
		{
			var list = new List<FiscalPeriod>();
			var start = year.StartDate.Date;
			for (byte n = 1; n <= 12; n++)
			{
				var from = start.AddMonths(n - 1);
				list.Add(new FiscalPeriod
				{
					FiscalYearId = year.ID, PeriodNo = n, StartDate = from, EndDate = from.AddMonths(1).AddDays(-1),
					Status = AccountingPeriodStatuses.Open,
				});
			}
			list.Add(new FiscalPeriod
			{
				FiscalYearId = year.ID, PeriodNo = AdjustmentPeriodNo, StartDate = year.EndDate.Date, EndDate = year.EndDate.Date,
				Status = AccountingPeriodStatuses.Open,
			});
			return list;
		}

		/// The month a company's NEXT year starts in: the month after its latest year ends; January if it has none.
		public static async Task<int> NextStartMonthAsync(CrossDbContext db, int companyId)
		{
			var lastEnd = await db.FiscalYears.AsNoTracking().Where(y => y.CompanyID == companyId)
				.OrderByDescending(y => y.EndDate).Select(y => (DateTime?)y.EndDate).FirstOrDefaultAsync();
			return lastEnd.HasValue ? lastEnd.Value.AddDays(1).Month : 1;
		}

		/// The first day of the fiscal year that contains <paramref name="day"/>; 1 January when no year covers it.
		public static async Task<DateTime> YearStartAsync(CrossDbContext db, int companyId, DateTime day)
		{
			var d = day.Date;
			var start = await db.FiscalYears.AsNoTracking()
				.Where(y => y.CompanyID == companyId && y.StartDate <= d && y.EndDate >= d)
				.Select(y => (DateTime?)y.StartDate).FirstOrDefaultAsync();
			return start ?? new DateTime(d.Year, 1, 1);
		}
	}
}
