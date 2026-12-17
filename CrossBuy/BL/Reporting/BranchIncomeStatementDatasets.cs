using CrossBuy.Models.Context;

namespace CrossBuy.BL.Reporting
{
	// Accounting item 17: the income statement by branch as a Report Studio dataset, so it prints through the reports
	// centre and nowhere else. One row per account and branch (the shape a layout groups and pivots), read through the
	// same BranchPnl.LoadAsync the screen uses, so the printed figures cannot disagree with the screen.
	// Company isolation: query.Context.CompanyId, and an unresolved company returns an empty set.
	public static class BranchIncomeStatementDatasets
	{
		public const string Code = "Accounting.IncomeStatementByBranch";

		public static ReportDatasetDefinition Register() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "قائمة الدخل حسب الفرع",
			TitleEn = "Income statement by branch",
			DescriptionAr = "إيرادات كل حساب ومصروفاته لكل فرع في الفترة، مع عمود «بدون فرع» للقيود التي لا تحمل فرعًا. مجموع الفروع يساوي قائمة الدخل.",
			DescriptionEn = "Each account's revenue and expenses per branch for the period, with a «No branch» column for entries that carry none. The branches add up to the income statement.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "Section", TitleAr = "القسم", TitleEn = "Section", WidthMm = 22, Groupable = true },
				new ReportDatasetField { Key = "Branch", TitleAr = "الفرع", TitleEn = "Branch", WidthMm = 34, Groupable = true },
				new ReportDatasetField { Key = "AccountCode", TitleAr = "رمز الحساب", TitleEn = "Account code", WidthMm = 20 },
				new ReportDatasetField { Key = "AccountName", TitleAr = "الحساب", TitleEn = "Account", WidthMm = 56, Groupable = true },
				new ReportDatasetField
				{
					Key = "Amount", TitleAr = "المبلغ", TitleEn = "Amount", Type = ReportFieldType.Money, Align = ReportAlign.End, WidthMm = 28,
					SupportedAggregates = new[] { ReportAggregate.Sum },
				},
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "From", TitleAr = "من تاريخ", TitleEn = "From", Type = ReportFieldType.Date, Required = true, DefaultValue = "month-start",
					HelpTextAr = "بداية الفترة (شاملة).", HelpTextEn = "Start of the period (inclusive).",
				},
				new ReportParameterDescriptor
				{
					Key = "To", TitleAr = "إلى تاريخ", TitleEn = "To", Type = ReportFieldType.Date, Required = true, DefaultValue = "today",
					HelpTextAr = "نهاية الفترة (شاملة).", HelpTextEn = "End of the period (inclusive).",
				},
				AccountingDatasets.CompanyParam(),
			},
		};
	}

	public sealed class BranchIncomeStatementReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingIncomeStatementByBranch";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(BranchIncomeStatementDatasets.Register(), "ki-outline ki-shop", "primary", 175,
				ReportSort.By("Section"));
		}
	}

	public sealed class BranchIncomeStatementDataSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		// No module service here (HyperDatasets.cs: a data source that injects one makes the reporting pack unbuildable on its
		// own). The amounts go out raw - at the ledger's stored scale - and the Viewer rounds them to the currency.
		private const int StoredScale = 4;   // JournalEntryLines.Debit / Credit are decimal(19,4)
		public BranchIncomeStatementDataSource(CrossDbContext db) { _db = db; }

		public string Key => BranchIncomeStatementDatasets.Code;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId;
			var to = (query.Parameters.GetDate("To") ?? DateTime.Today).Date;
			var from = (query.Parameters.GetDate("From") ?? new DateTime(to.Year, to.Month, 1)).Date;
			bool arabic = AccountingSourceHelpers.Arabic(query);
			var st = await BranchPnl.LoadAsync(_db, co, from, to, StoredScale, cancellationToken);
			int count = 0;
			void Add(BranchPnlRow r, string section)
			{
				foreach (var c in st.Columns)
				{
					var v = r.Of(c.BranchId);
					if (v == 0) continue;
					builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
					{
						["Section"] = section,
						["Branch"] = arabic ? c.NameAr : c.NameEn,
						["AccountCode"] = r.Code,
						["AccountName"] = AccountingSourceHelpers.Pick(arabic, r.NameAr, r.NameEn),
						["Amount"] = v,
					});
					count++;
				}
			}
			foreach (var r in st.Revenue) Add(r, arabic ? "الإيرادات" : "Revenue");
			foreach (var r in st.Expenses) Add(r, arabic ? "المصروفات" : "Expenses");
			return builder.Build(false, count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("Section") });
		}
	}
}
