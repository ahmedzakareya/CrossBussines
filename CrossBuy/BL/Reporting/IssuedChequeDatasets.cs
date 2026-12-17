using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ACCOUNTING PHASE 1 (item 10): the cheques we write, as a Report Studio dataset, so a cheque and the register are
	// printed through the reports centre and nowhere else. With ChequeId it is ONE cheque (the payee, the amount in
	// figures and in words, the date written on it: what a cheque layout prints); without it, the register.
	// READS STORED FIGURES ONLY. Company isolation: query.Context.CompanyId; an unresolved company returns an empty set.
	//
	// DECIMALS. Report Studio formats a Money column with one fixed format, not per currency. So Amount uses a format
	// that never drops a digit (two decimals, three when the third is not zero), and AmountText carries the amount
	// written to the company currency's own precision (1,300.000 for the Kuwaiti dinar): that is the figure a cheque
	// layout should print.
	public static class IssuedChequeDatasets
	{
		public const string Code = "Accounting.IssuedCheques";
		public const string AmountFormat = "#,##0.00#";

		public static ReportDatasetDefinition Register() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "الشيكات الصادرة",
			TitleEn = "Cheques issued",
			DescriptionAr = "الشيكات التي كتبناها: المستفيد والمبلغ بالأرقام وبالحروف والتاريخ المكتوب على الشيك والحالة. حدّد رقم الشيك لطباعة شيك واحد.",
			DescriptionEn = "The cheques we wrote: payee, amount in figures and in words, the date written on the cheque and its status. Give a cheque id to print one cheque.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "ChequeNo", TitleAr = "رقم الشيك", TitleEn = "Cheque no.", WidthMm = 18 },
				new ReportDatasetField { Key = "Bank", TitleAr = "البنك", TitleEn = "Bank", WidthMm = 26, Groupable = true },
				new ReportDatasetField { Key = "Payee", TitleAr = "المستفيد", TitleEn = "Payee", WidthMm = 28 },
				new ReportDatasetField { Key = "IssueDate", TitleAr = "تاريخ الإصدار", TitleEn = "Issue date", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 21 },
				new ReportDatasetField { Key = "DueDate", TitleAr = "تاريخ الشيك", TitleEn = "Cheque date", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 21 },
				new ReportDatasetField
				{
					Key = "Amount", TitleAr = "المبلغ", TitleEn = "Amount", Type = ReportFieldType.Money, Format = AmountFormat, Align = ReportAlign.End, WidthMm = 20,
					SupportedAggregates = new[] { ReportAggregate.Sum },
				},
				new ReportDatasetField { Key = "AmountText", TitleAr = "المبلغ بدقة العملة", TitleEn = "Amount (currency precision)", Align = ReportAlign.End, WidthMm = 28, VisibleByDefault = false },
				new ReportDatasetField { Key = "AmountWords", TitleAr = "المبلغ بالحروف", TitleEn = "Amount in words", WidthMm = 80, VisibleByDefault = false },
				new ReportDatasetField { Key = "Currency", TitleAr = "العملة", TitleEn = "Currency", WidthMm = 14, VisibleByDefault = false },
				new ReportDatasetField { Key = "PostDated", TitleAr = "مؤجل", TitleEn = "Post-dated", WidthMm = 10, VisibleByDefault = false },
				new ReportDatasetField { Key = "Status", TitleAr = "الحالة", TitleEn = "Status", WidthMm = 21, Groupable = true },
				new ReportDatasetField { Key = "EntryNo", TitleAr = "قيد الإصدار", TitleEn = "Issue entry", WidthMm = 26 },
				new ReportDatasetField { Key = "ClearedDate", TitleAr = "تاريخ الصرف", TitleEn = "Paid by the bank on", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 22, VisibleByDefault = false },
				new ReportDatasetField { Key = "Memo", TitleAr = "البيان", TitleEn = "Memo", WidthMm = 40, VisibleByDefault = false },
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "ChequeId", TitleAr = "الشيك (المعرّف)", TitleEn = "Cheque id", Type = ReportFieldType.Integer,
					HelpTextAr = "اتركه فارغًا لعرض السجل كله.", HelpTextEn = "Leave empty for the whole register.",
				},
				AccountingDatasets.CompanyParam(),
			},
		};

		public static string StatusTitle(string status, bool arabic) => status switch
		{
			IssuedChequeStatuses.Outstanding => arabic ? "قائم" : "Outstanding",
			IssuedChequeStatuses.Cleared => arabic ? "صرفه البنك" : "Paid by the bank",
			IssuedChequeStatuses.Voided => arabic ? "ملغى" : "Voided",
			_ => status,
		};
	}

	public sealed class IssuedChequeReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingIssuedCheques";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(IssuedChequeDatasets.Register(), "ki-outline ki-bill", "primary", 171,
				ReportSort.By("DueDate"));
		}
	}

	public sealed class IssuedChequeDataSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		// No module service here (HyperDatasets.cs: a data source that injects one makes the reporting pack unbuildable on its
		// own). The cheque's printed amount takes the decimal places of the currency it names, read from the same row.
		public IssuedChequeDataSource(CrossDbContext db) { _db = db; }

		public string Key => IssuedChequeDatasets.Code;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId;
			var chequeId = query.Parameters.GetInt("ChequeId");
			bool arabic = AccountingSourceHelpers.Arabic(query);
			int cap = query.MaxRows > 0 ? query.MaxRows : AccountingDatasets.MaxRows;
			var cur = await _db.Currencies.AsNoTracking()
				.Where(c => c.ID == _db.Companies.Where(x => x.CompanyID == co).Select(x => x.DefaultCurrencyId).FirstOrDefault())
				.Select(c => new { c.Code, c.DecimalPlaces }).FirstOrDefaultAsync(cancellationToken);
			var currency = cur?.Code;
			// a company with no currency row prints the stored amount as it is, never a guessed 2 decimals
			var fmt = cur != null ? "N" + cur.DecimalPlaces : "#,##0.####";

			var rows = await (
				from c in _db.IssuedCheques.AsNoTracking()
				where c.CompanyID == co && (chequeId == null || c.ID == chequeId)
				join b in _db.BankAccounts.AsNoTracking() on c.BankAccountId equals b.ID
				join e in _db.JournalEntries.AsNoTracking() on c.IssueEntryId equals (int?)e.ID into ej
				from e in ej.DefaultIfEmpty()
				orderby c.DueDate, c.ID
				select new { c.ChequeNo, b.BankName, b.BankNameEn, c.PayeeName, c.IssueDate, c.DueDate, c.Amount, c.Status, EntryNo = e != null ? e.EntryNo : null, c.ClearedDate, c.Memo })
				.Take(cap + 1).ToListAsync(cancellationToken);

			bool truncated = rows.Count > cap;
			if (truncated) rows = rows.Take(cap).ToList();
			foreach (var r in rows)
				builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
				{
					["ChequeNo"] = r.ChequeNo,
					["Bank"] = arabic ? r.BankName : DisplayName.Or(r.BankNameEn, r.BankName),
					["Payee"] = r.PayeeName,
					["IssueDate"] = r.IssueDate,
					["DueDate"] = r.DueDate,
					["Amount"] = r.Status == IssuedChequeStatuses.Voided ? 0m : r.Amount,
					["AmountText"] = r.Amount.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture),
					["AmountWords"] = ReportAmountWords.Of(r.Amount, currency, arabic),
					["Currency"] = currency,
					["PostDated"] = r.DueDate > r.IssueDate ? (arabic ? "نعم" : "Yes") : (arabic ? "لا" : "No"),
					["Status"] = IssuedChequeDatasets.StatusTitle(r.Status, arabic),
					["EntryNo"] = r.EntryNo,
					["ClearedDate"] = r.ClearedDate,
					["Memo"] = r.Memo,
				});
			return builder.Build(truncated, truncated ? null : rows.Count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("DueDate") });
		}
	}
}
