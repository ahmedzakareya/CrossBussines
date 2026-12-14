using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ACCOUNTING PHASE 1 (item 13): the supplier payment run, as a Report Studio dataset, so a run is printed (for the
	// approver, for the bank) through the reports centre and nowhere else. One row per invoice in the run. With RunId it
	// is ONE run; without it, every run. READS STORED FIGURES ONLY. Company isolation: query.Context.CompanyId; an
	// unresolved company returns an empty set.
	public static class PaymentRunDatasets
	{
		public const string Code = "Accounting.PaymentRuns";

		public static ReportDatasetDefinition Register() => new()
		{
			DatasetCode = Code,
			Module = "Accounting",
			TitleAr = "دفعات الموردين المجمّعة",
			TitleEn = "Supplier payment runs",
			DescriptionAr = "فواتير كل دفعة: المورد والفاتورة والمبلغ وتاريخ الدفع والحالة وسند الصرف. حدّد رقم الدفعة لطباعة دفعة واحدة.",
			DescriptionEn = "The invoices of each run: supplier, invoice, amount, payment date, status and payment voucher. Give a run id to print one run.",
			DataSourceKey = Code,
			RequiredPermissionKey = AccountingReportPermissions.View,
			MaxRows = AccountingDatasets.MaxRows,
			RowCapPolicy = ReportRowCapPolicy.TruncateAndDeclare,
			Fields = new[]
			{
				new ReportDatasetField { Key = "RunNo", TitleAr = "رقم الدفعة", TitleEn = "Run no.", WidthMm = 22, Groupable = true },
				new ReportDatasetField { Key = "Supplier", TitleAr = "المورد", TitleEn = "Supplier", WidthMm = 32, Groupable = true },
				new ReportDatasetField { Key = "InvoiceNo", TitleAr = "رقم الفاتورة", TitleEn = "Invoice no.", WidthMm = 22 },
				new ReportDatasetField { Key = "InvoiceDate", TitleAr = "تاريخ الفاتورة", TitleEn = "Invoice date", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 21 },
				new ReportDatasetField
				{
					Key = "Amount", TitleAr = "المبلغ", TitleEn = "Amount", Type = ReportFieldType.Money, Format = IssuedChequeDatasets.AmountFormat, Align = ReportAlign.End, WidthMm = 21,
					SupportedAggregates = new[] { ReportAggregate.Sum },
				},
				new ReportDatasetField { Key = "PayDate", TitleAr = "تاريخ الدفع", TitleEn = "Payment date", Type = ReportFieldType.Date, Format = "yyyy-MM-dd", WidthMm = 21 },
				new ReportDatasetField { Key = "Status", TitleAr = "الحالة", TitleEn = "Status", WidthMm = 18, Groupable = true },
				new ReportDatasetField { Key = "PaymentNo", TitleAr = "سند الصرف", TitleEn = "Payment voucher", WidthMm = 22 },
				new ReportDatasetField { Key = "VendorInvoiceNo", TitleAr = "رقم فاتورة المورد", TitleEn = "Supplier's invoice no.", WidthMm = 22, VisibleByDefault = false },
				new ReportDatasetField { Key = "Bank", TitleAr = "البنك الدافع", TitleEn = "Paying bank", WidthMm = 26, VisibleByDefault = false },
				new ReportDatasetField { Key = "Iban", TitleAr = "IBAN المورد", TitleEn = "Supplier IBAN", WidthMm = 40, VisibleByDefault = false },
				new ReportDatasetField { Key = "Currency", TitleAr = "العملة", TitleEn = "Currency", WidthMm = 14, VisibleByDefault = false },
			},
			Parameters = new[]
			{
				new ReportParameterDescriptor
				{
					Key = "RunId", TitleAr = "الدفعة (المعرّف)", TitleEn = "Run id", Type = ReportFieldType.Integer,
					HelpTextAr = "اتركه فارغًا لعرض كل الدفعات.", HelpTextEn = "Leave empty for every run.",
				},
				AccountingDatasets.CompanyParam(),
			},
		};

		public static string StatusTitle(string status, bool arabic) => status switch
		{
			PaymentRunStatuses.Draft => arabic ? "مسودة" : "Draft",
			PaymentRunStatuses.Approved => arabic ? "معتمدة" : "Approved",
			PaymentRunStatuses.Paid => arabic ? "مدفوعة" : "Paid",
			PaymentRunStatuses.Cancelled => arabic ? "ملغاة" : "Cancelled",
			_ => status,
		};
	}

	public sealed class PaymentRunReportDefinitionProvider : IReportDefinitionProvider
	{
		public string ProviderName => "AccountingPaymentRuns";

		public IEnumerable<ReportDefinition> GetDefinitions()
		{
			yield return AccountingReportDefinitionProvider.Build(PaymentRunDatasets.Register(), "ki-outline ki-bank", "primary", 172,
				ReportSort.By("PayDate"));
		}
	}

	public sealed class PaymentRunDataSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		public PaymentRunDataSource(CrossDbContext db) { _db = db; }

		public string Key => PaymentRunDatasets.Code;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var context = query.Context;
			var columns = query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns;
			var builder = new ReportDataSetBuilder(columns);
			if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);

			int co = context.CompanyId;
			var runId = query.Parameters.GetInt("RunId");
			bool arabic = AccountingSourceHelpers.Arabic(query);
			int cap = query.MaxRows > 0 ? query.MaxRows : AccountingDatasets.MaxRows;

			var rows = await (
				from l in _db.PaymentRunLines.AsNoTracking()
				where l.CompanyID == co && (runId == null || l.PaymentRunId == runId)
				join r in _db.PaymentRuns.AsNoTracking() on l.PaymentRunId equals r.ID
				join v in _db.Vendors.AsNoTracking() on l.VendorId equals v.ID
				join i in _db.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals i.ID
				join b in _db.BankAccounts.AsNoTracking() on r.BankAccountId equals b.ID
				join p in _db.Payments.AsNoTracking() on l.PaymentId equals (int?)p.ID into pj
				from p in pj.DefaultIfEmpty()
				join vb in _db.VendorBankAccounts.AsNoTracking() on l.VendorId equals vb.VendorId into vbj
				from vb in vbj.DefaultIfEmpty()
				join c in _db.Currencies.AsNoTracking() on r.CurrencyId equals (int?)c.ID into cj
				from c in cj.DefaultIfEmpty()
				orderby r.PayDate, r.ID, v.Name, i.InvoiceDate, i.ID
				select new
				{
					r.RunNo, v.Name, v.NameEn, i.InvoiceNo, i.VendorInvoiceNo, i.InvoiceDate, l.Amount, r.PayDate, r.Status,
					PaymentNo = p != null ? p.PaymentNo : null, b.BankName, b.BankNameEn, Iban = vb != null ? vb.Iban : null, Currency = c != null ? c.Code : null,
				})
				.Take(cap + 1).ToListAsync(cancellationToken);

			bool truncated = rows.Count > cap;
			if (truncated) rows = rows.Take(cap).ToList();
			foreach (var r in rows)
				builder.AddRow(new Dictionary<string, object?>(StringComparer.Ordinal)
				{
					["RunNo"] = r.RunNo,
					["Supplier"] = arabic ? r.Name : DisplayName.Or(r.NameEn, r.Name),
					["InvoiceNo"] = r.InvoiceNo,
					["InvoiceDate"] = r.InvoiceDate,
					// a cancelled run paid nothing: its lines print, but add nothing to the total
					["Amount"] = r.Status == PaymentRunStatuses.Cancelled ? 0m : r.Amount,
					["PayDate"] = r.PayDate,
					["Status"] = PaymentRunDatasets.StatusTitle(r.Status, arabic),
					["PaymentNo"] = r.PaymentNo,
					["VendorInvoiceNo"] = r.VendorInvoiceNo,
					["Bank"] = arabic ? r.BankName : DisplayName.Or(r.BankNameEn, r.BankName),
					["Iban"] = r.Iban,
					["Currency"] = r.Currency,
				});
			return builder.Build(truncated, truncated ? null : rows.Count, Array.Empty<ReportFilter>(), new[] { ReportSort.By("PayDate") });
		}
	}
}
