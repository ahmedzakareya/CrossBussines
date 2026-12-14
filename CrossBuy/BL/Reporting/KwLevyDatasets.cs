using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ACCOUNTING PHASE 1 (item 2): the Kuwaiti levy computations as a Report Studio dataset, so the working of each
	// levy is printed through the reports centre and nowhere else. READS STORED FIGURES ONLY: profit, deductions, base,
	// rate, credits and amount were frozen by KwLevyService when the levy was computed; nothing is re-derived here.
	// Company isolation: query.Context.CompanyId, and an unresolved company returns an empty set.
	public static class KwLevyDatasets
	{
		public const string Code = "Accounting.KwLevies";

		// The levies exist only for Kuwaiti companies, and the Kuwaiti dinar has three decimals: the platform's default
		// money format (N2) would print 1,300.000 as 1,300.00 and 0.501 as 0.50, which is not what was posted.
		public const string KwdFormat = "N3";

		public static ReportDatasetDefinition Computations() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "الزكاة ودعم العمالة الوطنية ومؤسسة الكويت للتقدم العلمي",
			TitleEn = "Zakat, NLST and KFAS",
			DescriptionAr = "حساب كل رسم لكل سنة مالية: الربح قبل الرسوم والخصومات والوعاء والنسبة والمبلغ وتاريخ الاستحقاق وقيد الاستحقاق.",
			DescriptionEn = "Each levy computed for each fiscal year: profit before levies, deductions, base, rate, amount, due date and the accrual entry.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "Levy", TitleAr = "الرسم", TitleEn = "Levy", WidthMm = 22, Groupable = true },
				new ReportDatasetField { Key = "YearName", TitleAr = "السنة المالية", TitleEn = "Fiscal year", WidthMm = 12, Groupable = true },
				new ReportDatasetField { Key = "Profit", TitleAr = "الربح قبل الرسوم", TitleEn = "Profit before levies", Type = ReportFieldType.Money, Format = KwdFormat, Align = ReportAlign.End, WidthMm = 21 },
				new ReportDatasetField { Key = "Deductions", TitleAr = "الخصومات", TitleEn = "Deductions", Type = ReportFieldType.Money, Format = KwdFormat, Align = ReportAlign.End, WidthMm = 20, VisibleByDefault = false },
				new ReportDatasetField { Key = "Base", TitleAr = "الوعاء", TitleEn = "Base", Type = ReportFieldType.Money, Format = KwdFormat, Align = ReportAlign.End, WidthMm = 21 },
				new ReportDatasetField { Key = "RatePct", TitleAr = "النسبة ٪", TitleEn = "Rate %", Type = ReportFieldType.Decimal, Format = "0.####", Align = ReportAlign.End, WidthMm = 9 },
				new ReportDatasetField { Key = "Credits", TitleAr = "المقاصة", TitleEn = "Credits", Type = ReportFieldType.Money, Format = KwdFormat, Align = ReportAlign.End, WidthMm = 24, VisibleByDefault = false },
				new ReportDatasetField
				{
					Key = "Amount", TitleAr = "المبلغ", TitleEn = "Amount", Type = ReportFieldType.Money, Format = KwdFormat, Align = ReportAlign.End, WidthMm = 21,
					SupportedAggregates = new[] { ReportAggregate.Sum },
				},
				new ReportDatasetField { Key = "DueDate", TitleAr = "تاريخ الاستحقاق", TitleEn = "Due date", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 21 },
				new ReportDatasetField { Key = "Status", TitleAr = "الحالة", TitleEn = "Status", WidthMm = 19 },
				new ReportDatasetField { Key = "EntryNo", TitleAr = "رقم القيد", TitleEn = "Entry no.", WidthMm = 26 },
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "FiscalYearId", TitleAr = "السنة المالية (المعرّف)", TitleEn = "Fiscal year id", Type = ReportFieldType.Integer,
					HelpTextAr = "اتركه فارغًا لعرض كل السنوات.", HelpTextEn = "Leave empty for every year.",
				},
				AccountingDatasets.CompanyParam(),
			},
		};

		public static string LevyTitle(string code, bool arabic) => code switch
		{
			KwLevyCodes.Zakat => arabic ? "الزكاة" : "Zakat",
			KwLevyCodes.Nlst => arabic ? "ضريبة دعم العمالة الوطنية" : "National Labour Support Tax",
			KwLevyCodes.Kfas => arabic ? "حصة مؤسسة الكويت للتقدم العلمي" : "KFAS contribution",
			_ => code,
		};

		public static string StatusTitle(string status, bool arabic) => status switch
		{
			KwLevyStatuses.Posted => arabic ? "مرحّل" : "Posted",
			KwLevyStatuses.Draft => arabic ? "مسودة بانتظار الاعتماد" : "Draft awaiting approval",
			KwLevyStatuses.Reversed => arabic ? "معكوس" : "Reversed",
			_ => status,
		};
	}

	public sealed class KwLevyReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingKwLevies";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(KwLevyDatasets.Computations(), "ki-outline ki-percentage", "primary", 170,
				ReportSort.By("YearName", descending: true));
		}
	}

	public sealed class KwLevyDataSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		public KwLevyDataSource(CrossDbContext db) { _db = db; }

		public string Key => KwLevyDatasets.Code;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId;
			var yearId = query.Parameters.GetInt("FiscalYearId");
			bool arabic = AccountingSourceHelpers.Arabic(query);
			int cap = query.MaxRows > 0 ? query.MaxRows : AccountingDatasets.MaxRows;

			var rows = await (
				from c in _db.KwLevyComputations.AsNoTracking()
				where c.CompanyID == co && (yearId == null || c.FiscalYearId == yearId)
				join y in _db.FiscalYears.AsNoTracking() on c.FiscalYearId equals y.ID
				join e in _db.JournalEntries.AsNoTracking() on c.JournalEntryId equals (int?)e.ID into ej
				from e in ej.DefaultIfEmpty()
				orderby y.StartDate descending, c.LevyCode, c.ID descending
				select new { c.LevyCode, YearName = y.Name, c.ProfitBeforeLevies, c.Deductions, c.Base, c.RatePct, c.Credits, c.Amount, c.DueDate, c.Status, EntryNo = e != null ? e.EntryNo : null })
				.Take(cap + 1).ToListAsync(cancellationToken);

			bool truncated = rows.Count > cap;
			if (truncated) rows = rows.Take(cap).ToList();
			foreach (var r in rows)
				builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
				{
					["Levy"] = KwLevyDatasets.LevyTitle(r.LevyCode, arabic),
					["YearName"] = r.YearName,
					["Profit"] = r.ProfitBeforeLevies,
					["Deductions"] = r.Deductions,
					["Base"] = r.Base,
					["RatePct"] = r.RatePct,
					["Credits"] = r.Credits,
					["Amount"] = r.Status == KwLevyStatuses.Reversed ? 0m : r.Amount,
					["DueDate"] = r.DueDate,
					["Status"] = KwLevyDatasets.StatusTitle(r.Status, arabic),
					["EntryNo"] = r.EntryNo,
				});
			return builder.Build(truncated, truncated ? null : rows.Count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("YearName", descending: true) });
		}
	}
}
