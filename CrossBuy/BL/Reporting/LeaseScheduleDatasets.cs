using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// Accounting item 22: one lease's schedule as a Report Studio dataset, so it prints through the reports centre and
	// nowhere else. One row per month, read through the same LeaseService.GetAsync the lease page uses, so the printed
	// figures cannot disagree with the screen.
	// Company isolation: query.Context.CompanyId, and an unresolved company or a lease of another company returns an
	// empty set (GetAsync filters by company).
	public static class LeaseScheduleDatasets
	{
		public const string Code = "Accounting.LeaseSchedule";

		public static ReportDatasetDefinition Register() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "جدول عقد الإيجار",
			TitleEn = "Lease schedule",
			DescriptionAr = "التزام الإيجار شهرًا بشهر لعقد واحد (المعيار الدولي 16): الرصيد الافتتاحي والفائدة والدفعة والأصل والرصيد الختامي وإهلاك أصل حق الاستخدام.",
			DescriptionEn = "One lease's liability month by month (IFRS 16): opening balance, interest, payment, principal, closing balance and depreciation of the right-of-use asset.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "Lease", TitleAr = "العقد", TitleEn = "Lease", WidthMm = 40, Groupable = true },
				new ReportDatasetField { Key = "No", TitleAr = "الشهر", TitleEn = "Month", Type = ReportFieldType.Integer, Align = ReportAlign.End, WidthMm = 12 },
				new ReportDatasetField { Key = "Date", TitleAr = "التاريخ", TitleEn = "Date", Type = ReportFieldType.Date, WidthMm = 22 },
				Money("Opening", "الرصيد الافتتاحي", "Opening liability", false),
				Money("Interest", "الفائدة", "Interest", true),
				Money("Payment", "الدفعة", "Payment", true),
				Money("Principal", "الأصل", "Principal", true),
				Money("Closing", "الرصيد الختامي", "Closing liability", false),
				Money("Depreciation", "الإهلاك", "Depreciation", true),
				new ReportDatasetField { Key = "Status", TitleAr = "الحالة", TitleEn = "Status", WidthMm = 20, Groupable = true },
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "LeaseId", TitleAr = "العقد", TitleEn = "Lease", Type = ReportFieldType.Integer, Required = true,
					HelpTextAr = "رقم العقد الداخلي (يُملأ من شاشة العقد).", HelpTextEn = "The lease's internal id (filled from the lease page).",
				},
				AccountingDatasets.CompanyParam(),
			},
		};

		private static ReportDatasetField Money(string key, string ar, string en, bool sum) => new()
		{
			Key = key, TitleAr = ar, TitleEn = en, Type = ReportFieldType.Money, Align = ReportAlign.End, WidthMm = 24,
			SupportedAggregates = sum ? new[] { ReportAggregate.Sum } : Array.Empty<ReportAggregate>(),
		};
	}

	public sealed class LeaseScheduleReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingLeaseSchedule";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(LeaseScheduleDatasets.Register(), "ki-outline ki-home-2", "primary", 176,
				ReportSort.By("No"));
		}
	}

	public sealed class LeaseScheduleDataSource : IReportDataSource
	{
		// No module service here (HyperDatasets.cs: a data source that injects one makes the reporting pack unbuildable on its
		// own): the schedule is read from its own tables, the same rows the lease page shows.
		private readonly CrossDbContext _db;
		public LeaseScheduleDataSource(CrossDbContext db) { _db = db; }

		public string Key => LeaseScheduleDatasets.Code;

		private static string StatusAr(string s) => s switch
		{
			"Posted" => "مرحَّل", "Draft" => "مسودة", "Failed" => "تعذّر", "Cancelled" => "ملغى", _ => "قادم",
		};

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			var id = query.Parameters.GetInt("LeaseId");
			if (context.CompanyId <= 0 || id == null) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId, leaseId = id.Value;
			var head = await _db.Leases.AsNoTracking().Where(l => l.ID == leaseId && l.CompanyID == co)
				.Select(l => new { l.LeaseNo, l.Name, l.NameEn }).FirstOrDefaultAsync(cancellationToken);
			if (head == null) return builder.Build(totalRowCount: 0);
			var lines = await _db.LeaseScheduleLines.AsNoTracking().Where(l => l.LeaseId == leaseId).OrderBy(l => l.No)
				.Select(l => new { l.No, l.PeriodDate, l.OpeningLiability, l.Interest, l.Payment, l.Principal, l.ClosingLiability, l.Depreciation, l.Status })
				.ToListAsync(cancellationToken);
			bool arabic = AccountingSourceHelpers.Arabic(query);
			var lease = head.LeaseNo + " " + AccountingSourceHelpers.Pick(arabic, head.Name, head.NameEn);
			foreach (var m in lines)
			{
				builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
				{
					["Lease"] = lease, ["No"] = m.No, ["Date"] = m.PeriodDate,
					["Opening"] = m.OpeningLiability, ["Interest"] = m.Interest, ["Payment"] = m.Payment,
					["Principal"] = m.Principal, ["Closing"] = m.ClosingLiability, ["Depreciation"] = m.Depreciation,
					["Status"] = arabic ? StatusAr(m.Status) : m.Status,
				});
			}
			return builder.Build(false, lines.Count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("No") });
		}
	}
}
