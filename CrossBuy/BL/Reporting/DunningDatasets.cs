using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ACCOUNTING PHASE 1 (item 14): the payment reminder log, as a Report Studio dataset, so it is printed through the
	// reports centre and nowhere else. One row per reminder written (a letter on one channel). With CustomerId it is ONE
	// customer's reminders. READS STORED FIGURES ONLY (the overdue total as it stood when the reminder was written).
	// Company isolation: query.Context.CompanyId; an unresolved company returns an empty set.
	public static class DunningDatasets
	{
		public const string Code = "Accounting.DunningLetters";

		public static ReportDatasetDefinition Register() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "سجل تذكيرات السداد",
			TitleEn = "Payment reminder log",
			DescriptionAr = "كل تذكير كُتب: العميل والمرحلة والقناة والمرسل إليه والمتأخر يومها وحالته. حدّد العميل لطباعة تذكيراته وحده.",
			DescriptionEn = "Every reminder written: customer, level, channel, recipient, the amount overdue that day and its status. Give a customer to print theirs alone.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "Written", TitleAr = "تاريخ الكتابة", TitleEn = "Written", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 22 },
				new ReportDatasetField { Key = "Customer", TitleAr = "العميل", TitleEn = "Customer", WidthMm = 34, Groupable = true },
				new ReportDatasetField { Key = "Level", TitleAr = "المرحلة", TitleEn = "Level", WidthMm = 18, Groupable = true },
				new ReportDatasetField { Key = "Channel", TitleAr = "القناة", TitleEn = "Channel", WidthMm = 16, Groupable = true },
				new ReportDatasetField { Key = "Recipient", TitleAr = "المرسل إليه", TitleEn = "To", WidthMm = 34 },
				new ReportDatasetField
				{
					Key = "Overdue", TitleAr = "المتأخر", TitleEn = "Overdue", Type = ReportFieldType.Money, Format = IssuedChequeDatasets.AmountFormat, Align = ReportAlign.End, WidthMm = 22,
				},
				new ReportDatasetField { Key = "OldestDays", TitleAr = "أيام التأخر", TitleEn = "Days late", Type = ReportFieldType.Integer, Align = ReportAlign.End, WidthMm = 14 },
				new ReportDatasetField { Key = "Status", TitleAr = "الحالة", TitleEn = "Status", WidthMm = 18, Groupable = true },
				new ReportDatasetField { Key = "SentBy", TitleAr = "أرسله", TitleEn = "Sent by", WidthMm = 30, VisibleByDefault = false },
				new ReportDatasetField { Key = "Invoices", TitleAr = "عدد الفواتير", TitleEn = "Invoices", Type = ReportFieldType.Integer, Align = ReportAlign.End, WidthMm = 14, VisibleByDefault = false },
				new ReportDatasetField { Key = "Subject", TitleAr = "الموضوع", TitleEn = "Subject", WidthMm = 50, VisibleByDefault = false },
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "CustomerId", TitleAr = "العميل (المعرّف)", TitleEn = "Customer id", Type = ReportFieldType.Integer,
					HelpTextAr = "اتركه فارغًا لعرض تذكيرات كل العملاء.", HelpTextEn = "Leave empty for every customer.",
				},
				AccountingDatasets.CompanyParam(),
			},
		};

		public static string ChannelTitle(string channel, bool arabic) => channel == DunningChannels.Sms ? (arabic ? "رسالة نصية" : "Text message") : (arabic ? "بريد إلكتروني" : "Email");

		public static string StatusTitle(string status, bool arabic) => status switch
		{
			DunningStatuses.Sent => arabic ? "أُرسل" : "Sent",
			DunningStatuses.Failed => arabic ? "تعذّر" : "Failed",
			_ => arabic ? "بانتظار الإرسال" : "Waiting to be sent",
		};
	}

	public sealed class DunningReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingDunning";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(DunningDatasets.Register(), "ki-outline ki-sms", "primary", 173,
				ReportSort.By("Written"));
		}
	}

	public sealed class DunningDataSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		public DunningDataSource(CrossDbContext db) { _db = db; }

		public string Key => DunningDatasets.Code;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId;
			var customerId = query.Parameters.GetInt("CustomerId");
			bool arabic = AccountingSourceHelpers.Arabic(query);
			int cap = query.MaxRows > 0 ? query.MaxRows : AccountingDatasets.MaxRows;

			var rows = await (
				from l in _db.DunningLetters.AsNoTracking()
				where l.CompanyID == co && (customerId == null || l.CustomerId == customerId)
				join c in _db.Customers.AsNoTracking() on l.CustomerId equals c.ID
				join lv in _db.DunningLevels.AsNoTracking() on l.LevelId equals lv.ID
				join e in _db.Employee.AsNoTracking() on l.SentBy equals (int?)e.ID into ej
				from e in ej.DefaultIfEmpty()
				orderby l.CreatedAt descending, l.ID descending
				select new
				{
					l.CreatedAt, c.Name, c.NameEn, LevelName = lv.Name, LevelNameEn = lv.NameEn, l.Seq, l.Channel, l.Recipient, l.OverdueTotal, l.OldestDays,
					l.Status, l.Mode, Person = e != null ? e.FullName : null, PersonEn = e != null ? e.FullNameEn : null, l.InvoiceCount, l.Subject,
				})
				.Take(cap + 1).ToListAsync(cancellationToken);

			bool truncated = rows.Count > cap;
			if (truncated) rows = rows.Take(cap).ToList();
			foreach (var r in rows)
				builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
				{
					["Written"] = r.CreatedAt.ToLocalTime(),
					["Customer"] = arabic ? r.Name : DisplayName.Or(r.NameEn, r.Name),
					["Level"] = r.Seq + " · " + (arabic ? r.LevelName : DisplayName.Or(r.LevelNameEn, r.LevelName)),
					["Channel"] = DunningDatasets.ChannelTitle(r.Channel, arabic),
					["Recipient"] = r.Recipient,
					["Overdue"] = r.OverdueTotal,
					["OldestDays"] = r.OldestDays,
					["Status"] = DunningDatasets.StatusTitle(r.Status, arabic),
					["SentBy"] = r.Mode == DunningModes.Auto ? (arabic ? "التشغيل اليومي" : "The daily run") : (arabic ? r.Person : DisplayName.Or(r.PersonEn, r.Person ?? "")),
					["Invoices"] = r.InvoiceCount,
					["Subject"] = r.Subject,
				});
			return builder.Build(truncated, truncated ? null : rows.Count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("Written") });
		}
	}
}
