using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// THE HOSPITAL DOCUMENT GATE — a restricted file opens only for its care team, the privileged, or inside a
	// break-glass window (HospitalRestrictedAccessService, H64). A paper printed from a patient's file is that file, so a
	// hospital document source asks this gate before it reads anything, and a closed file is an empty set. The access
	// service is resolved on use, not injected: the reporting pack must build from its four platform services alone
	// (ReportingDiWiringTests).
	// ============================================================================================
	public static class HospitalDocumentGate
	{
		public static async Task<bool> OpensAsync(IServiceProvider services, CrossDbContext db, BusinessContext ctx, int patientId, CancellationToken ct)
		{
			if (ctx.CompanyId <= 0 || patientId <= 0) return false;
			var restricted = new HospitalRestrictedAccessService(db, services.GetRequiredService<CrossBuy.BL.IHospitalAccessService>());
			var (access, _) = await restricted.AccessAsync(ctx, patientId, ctx.EmployeeId, DateTime.UtcNow, ct);
			return HospitalFileAccess.Allows(access);
		}
	}

	// ============================================================================================
	// 10a — the CHART SUMMARY as a document: the shared header (the facility, the patient), then one row per line of
	// HospitalChartSummaryService — the very builder the screen reads — grouped by section in the layout. Every section
	// that has nothing says so in a row of its own, so the paper never leaves a reader guessing. Another company's id,
	// or a file the caller may not open, is an empty set.
	// ============================================================================================
	public sealed class HospitalChartSummarySource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		private readonly IServiceProvider _services;
		public HospitalChartSummarySource(CrossDbContext db, IServiceProvider services) { _db = db; _services = services; }
		public string Key => HospitalDocumentDatasetCodes.ChartSummary;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var ctx = query.Context; var ct = cancellationToken;
			var builder = new ReportDataSetBuilder(query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns);
			if (ctx.CompanyId <= 0) return builder.Build(totalRowCount: 0);
			var id = query.Parameters.GetInt("PatientId");
			if (id is not > 0) return builder.Build(totalRowCount: 0);
			if (!await HospitalDocumentGate.OpensAsync(_services, _db, ctx, id.Value, ct)) return builder.Build(totalRowCount: 0);
			var now = DateTime.UtcNow;
			var summary = await new HospitalChartSummaryService(_db).BuildAsync(ctx, id.Value, now, ct);
			if (summary == null) return builder.Build(totalRowCount: 0);
			bool ar = AccountingSourceHelpers.Arabic(query);

			var header = await HospitalDocumentRows.HeaderAsync(_db, ctx, ar, summary.Patient, null, summary.Patient.Mrn, now, now, ct);
			header["BloodGroup"] = summary.Patient.BloodGroup;
			int n = 0;
			foreach (var section in HospitalChartSection.All)
			{
				var lines = summary.Of(section).ToList();
				if (lines.Count == 0) { builder.AddRow(Row(header, ++n, section, ar, HospitalChartSummaryText.Empty(section, ar), null, null, null, false, null, null)); continue; }
				foreach (var l in lines)
				{
					var (item, value, flag, abnormal) = HospitalChartSummaryText.Line(l, ar);
					builder.AddRow(Row(header, ++n, section, ar, item, l.Code, value, flag, abnormal, l.When, l.Until));
				}
			}
			return builder.Build(totalRowCount: n);
		}

		private static Dictionary<string, object?> Row(Dictionary<string, object?> header, int n, string section, bool ar, string item, string? code, string? value, string? flag,
			bool abnormal, DateTime? when, DateTime? until)
		{
			var row = new Dictionary<string, object?>(StringComparer.Ordinal)
			{
				["LineNo"] = n, ["Section"] = section, ["SectionTitle"] = HospitalChartSummaryText.Section(section, ar), ["Item"] = item, ["Code"] = code,
				["Value"] = value, ["FlagText"] = flag, ["Abnormal"] = abnormal ? "1" : "", ["When"] = when, ["Until"] = until,
			};
			return HospitalDocumentRows.Merge(header, row);
		}
	}

	/// The document's words (Report Studio papers carry their two languages in code, as every hospital source does; the
	/// screen says the same in the resources). Fusha only.
	public static class HospitalChartSummaryText
	{
		public static string Section(string s, bool ar) => s switch
		{
			HospitalChartSection.Problems => ar ? "المشكلات النشطة والتشخيصات" : "Active problems and diagnoses",
			HospitalChartSection.Allergies => ar ? "الحساسية" : "Allergies",
			HospitalChartSection.Medications => ar ? "الأدوية الحالية" : "Current medications",
			HospitalChartSection.Vitals => ar ? "آخر العلامات الحيوية" : "Last vital signs",
			HospitalChartSection.Lab => ar ? "آخر نتائج المختبر" : "Recent laboratory results",
			HospitalChartSection.Radiology => ar ? "آخر تقارير الأشعة" : "Recent imaging reports",
			HospitalChartSection.OpenOrders => ar ? "طلبات لم تكتمل" : "Open orders",
			HospitalChartSection.Appointments => ar ? "المواعيد القادمة" : "Upcoming appointments",
			HospitalChartSection.Stay => ar ? "الإقامة" : "Stay",
			HospitalChartSection.Operation => ar ? "العملية" : "Operation",
			_ => s,
		};

		public static string Empty(string s, bool ar) => s switch
		{
			HospitalChartSection.Problems => ar ? "لا توجد مشكلات نشطة مسجلة" : "No active problem recorded",
			HospitalChartSection.Allergies => ar ? "لا توجد حساسية مسجلة" : "No allergy recorded",
			HospitalChartSection.Medications => ar ? "لا توجد أدوية حالية مسجلة" : "No current medication recorded",
			HospitalChartSection.Vitals => ar ? "لم تُسجَّل علامات حيوية" : "No vital signs recorded",
			HospitalChartSection.Lab => ar ? "لا توجد نتائج مختبر معتمدة" : "No verified laboratory result",
			HospitalChartSection.Radiology => ar ? "لا توجد تقارير أشعة موقّعة" : "No signed imaging report",
			HospitalChartSection.OpenOrders => ar ? "لا توجد طلبات مفتوحة" : "No open order",
			HospitalChartSection.Appointments => ar ? "لا توجد مواعيد قادمة" : "No upcoming appointment",
			HospitalChartSection.Stay => ar ? "لا توجد إقامة مسجلة" : "No stay recorded",
			HospitalChartSection.Operation => ar ? "لا توجد عملية مسجلة" : "No operation recorded",
			_ => "",
		};

		/// One line in the reader's language: the item, the value, the flag's words, and whether the record marked it.
		public static (string Item, string? Value, string? Flag, bool Abnormal) Line(HospitalChartLine l, bool ar)
		{
			string Pick(string? a, string? e) => HospitalDocumentRows.P(ar, a, e);
			switch (l.Section)
			{
				case HospitalChartSection.Allergies:
					if (l.Kind == "NoKnown") return (ar ? "لا حساسية معروفة" : "No known allergy", null, null, false);
					return (Pick(l.Name, l.NameEn), Pick(l.Value, l.ValueEn) is { Length: > 0 } r ? r : null, Severity(l.Flag, ar), true);
				case HospitalChartSection.Medications:
					return (Pick(l.Name, l.NameEn), Pick(l.Value, l.ValueEn) is { Length: > 0 } v ? v : null,
						l.Kind == "Outpatient" ? (ar ? "وصفة خارجية" : "Outpatient") : l.Flag == "PRN" ? (ar ? "عند الحاجة" : "As needed") : (ar ? "في القسم" : "On the ward"), false);
				case HospitalChartSection.Vitals:
					var risk = l.Flag switch
					{
						HospitalNews2Risk.High => ar ? "خطورة عالية" : "High risk",
						HospitalNews2Risk.Medium => ar ? "خطورة متوسطة" : "Medium risk",
						HospitalNews2Risk.LowSingle => ar ? "منخفضة مع قيمة 3" : "Low, a single 3",
						HospitalNews2Risk.Low => ar ? "خطورة منخفضة" : "Low risk",
						_ => null,
					};
					return (l.Name + (l.Code == null ? "" : " " + l.Code), l.Value, risk, HospitalChartSummaryRules.Alarming(l.Flag));
				case HospitalChartSection.Lab:
					var flag = l.Flag switch
					{
						HospitalLabFlag.High => ar ? "مرتفع" : "High",
						HospitalLabFlag.Low => ar ? "منخفض" : "Low",
						HospitalLabFlag.CriticalHigh => ar ? "مرتفع حرج" : "Critical high",
						HospitalLabFlag.CriticalLow => ar ? "منخفض حرج" : "Critical low",
						_ => null,
					};
					return (Pick(l.Name, l.NameEn), l.Value, flag, HospitalChartSummaryRules.Abnormal(l.Flag));
				case HospitalChartSection.Radiology:
					return (Pick(l.Name, l.NameEn), Pick(l.Value, l.ValueEn) is { Length: > 0 } imp ? imp : null, l.Flag == "Critical" ? (ar ? "نتيجة حرجة" : "Critical finding") : null, l.Flag == "Critical");
				case HospitalChartSection.OpenOrders:
					return (Pick(l.Name, l.NameEn), Status(l.Value, ar), l.Flag == HospitalLabPriority.Stat ? "STAT" : null, false);
				case HospitalChartSection.Appointments:
					return (Pick(l.Name, l.NameEn), l.Value, Status(l.Flag, ar), false);
				case HospitalChartSection.Stay:
					return (l.Name.Length > 0 ? l.Name : (ar ? "بلا تشخيص مسجل" : "No diagnosis recorded"), Status(l.Value, ar), null, false);
				case HospitalChartSection.Operation:
					return (Pick(l.Name, l.NameEn), Status(l.Value, ar), null, false);
				default:
					return (Pick(l.Name, l.NameEn), Pick(l.Value, l.ValueEn) is { Length: > 0 } x ? x : null, l.Flag, false);
			}
		}

		/// An allergy's severity as the form recorded it, in words.
		public static string? Severity(string? code, bool ar) => code switch
		{
			HospitalAllergenCatalog.Mild => ar ? "خفيفة" : "Mild",
			HospitalAllergenCatalog.Moderate => ar ? "متوسطة" : "Moderate",
			HospitalAllergenCatalog.Severe => ar ? "شديدة" : "Severe",
			_ => code,
		};

		/// The status codes a summary line can carry, in words (radiology's "Arrived" and an appointment's are one word).
		public static string? Status(string? code, bool ar) => code switch
		{
			null => null,
			HospitalLabStatus.Ordered => ar ? "مطلوب" : "Ordered",
			HospitalLabStatus.Collected => ar ? "سُحبت العينة" : "Collected",
			HospitalLabStatus.Received => ar ? "استُلمت في المختبر" : "Received",
			HospitalLabStatus.Resulted => ar ? "صدرت النتيجة" : "Resulted",
			HospitalRadStatus.Scheduled => ar ? "مجدول" : "Scheduled",
			HospitalRadStatus.Arrived => ar ? "حضر المريض" : "Arrived",
			HospitalRadStatus.Scanning => ar ? "قيد التصوير" : "Scanning",
			HospitalRadStatus.Reporting => ar ? "قيد كتابة التقرير" : "Reporting",
			HospitalAppointmentStatus.Booked => ar ? "محجوز" : "Booked",
			HospitalAdmissionStatus.Active => ar ? "مقيم الآن" : "In hospital now",
			HospitalAdmissionStatus.Discharged => ar ? "خرج" : "Discharged",
			HospitalSurgeryStatus.Planned => ar ? "مجدولة" : "Planned",
			HospitalSurgeryStatus.InProgress => ar ? "جارية" : "In progress",
			HospitalSurgeryStatus.Done => ar ? "تمت" : "Done",
			_ => code,
		};
	}
}
