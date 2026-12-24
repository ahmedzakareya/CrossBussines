using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// HOSPITAL — the printed reports of two diagnostic units, each ONE row:
	//   · the ENDOSCOPY report (H217): the procedure, the scope and the cycle that cleared it, sedation, indication,
	//     findings, interventions, complications, recommendations, the colonoscopy quality figures, the biopsies and
	//     the pathology case they opened; the endoscopist from the shared header.
	//   · the CARDIAC STUDY report (H218): ECG intervals with the calculated QTc, or the echo's ejection fraction,
	//     chambers, valves, wall motion and pericardium; the interpretation; a critical finding stated; the reader.
	// Only a completed / reported study prints; another company's id is an empty set.
	// ============================================================================================
	internal static class HospitalProcedureRows
	{
		/// The practitioner record of an employee (the header's doctor block reads practitioners).
		public static async Task<int?> PractitionerOfAsync(CrossDbContext db, int companyId, int? employeeId, CancellationToken ct) =>
			employeeId is int e ? await db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == companyId && p.EmployeeId == e).Select(p => (int?)p.ID).FirstOrDefaultAsync(ct) : null;
	}

	public sealed class HospitalEndoReportSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		private readonly IServiceProvider? _services;   // the restricted-file gate is resolved on use
		public HospitalEndoReportSource(CrossDbContext db, IServiceProvider? services = null) { _db = db; _services = services; }
		public string Key => HospitalDocumentDatasetCodes.EndoReport;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var ctx = query.Context; var ct = cancellationToken;
			var builder = new ReportDataSetBuilder(query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns);
			if (ctx.CompanyId <= 0) return builder.Build(totalRowCount: 0);
			var id = query.Parameters.GetInt("EndoscopyId");
			if (id is not > 0) return builder.Build(totalRowCount: 0);
			var p = await _db.Set<HospitalEndoscopy>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == id.Value && x.CompanyId == ctx.CompanyId && x.Status == HospitalEndoStatus.Completed, ct);
			if (p == null) return builder.Build(totalRowCount: 0);
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == p.PatientId && x.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return builder.Build(totalRowCount: 0);
			bool ar = AccountingSourceHelpers.Arabic(query);
			var scope = await _db.Set<HospitalScope>().AsNoTracking().Where(s => s.ID == p.ScopeId && s.CompanyId == ctx.CompanyId).Select(s => new { s.Serial, s.Model }).FirstOrDefaultAsync(ct);
			var cycle = await _db.Set<HospitalScopeCycle>().AsNoTracking().Where(c => c.ID == p.CycleId && c.CompanyId == ctx.CompanyId).Select(c => new { c.At, c.Agent }).FirstOrDefaultAsync(ct);
			var caseNo = p.PathCaseId is int pc ? await _db.Set<HospitalPathCase>().AsNoTracking().Where(c => c.ID == pc && c.CompanyId == ctx.CompanyId).Select(c => c.CaseNo).FirstOrDefaultAsync(ct) : null;
			var doc = await HospitalProcedureRows.PractitionerOfAsync(_db, ctx.CompanyId, p.EndoscopistEmployeeId, ct);

			if (await HospitalDocumentGate.RefusalAsync(_services, _db, query, patient.ID, ct) is { } refused) return builder.Build(totalRowCount: 0, notice: refused);   // a restricted file prints only for whom it opens (H64)
			var header = await HospitalDocumentRows.HeaderAsync(_db, ctx, ar, patient, doc, p.ProcNo, p.CompletedAt ?? p.StartedAt, p.StartedAt, ct);
			header["LineNo"] = 1;
			header["Procedure"] = p.Kind switch
			{
				HospitalEndoKind.Gastroscopy => ar ? "منظار المعدة" : "Gastroscopy",
				HospitalEndoKind.Colonoscopy => ar ? "منظار القولون" : "Colonoscopy",
				HospitalEndoKind.Bronchoscopy => ar ? "منظار القصبات" : "Bronchoscopy",
				_ => ar ? "تصوير القنوات الصفراوية بالمنظار" : "ERCP",
			};
			header["Sedation"] = p.Sedation switch
			{
				HospitalEndoSedation.Deep => ar ? "تهدئة عميقة" : "Deep sedation",
				HospitalEndoSedation.Moderate => ar ? "تهدئة متوسطة" : "Moderate sedation",
				_ => ar ? "بلا تهدئة" : "No sedation",
			};
			header["Scope"] = scope == null ? null : scope.Serial + (string.IsNullOrWhiteSpace(scope.Model) ? "" : " · " + scope.Model)
				+ (cycle == null ? "" : (ar ? " — عُقّم " : " — reprocessed ") + cycle.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " · " + cycle.Agent);
			header["Indication"] = p.Indication;
			header["Findings"] = p.Findings;
			header["Interventions"] = p.Interventions;
			header["Complications"] = string.IsNullOrWhiteSpace(p.Complications) ? (ar ? "لا مضاعفات" : "None") : p.Complications;
			header["Recommendations"] = p.Recommendations;
			header["Quality"] = p.Kind != HospitalEndoKind.Colonoscopy ? null
				: (ar ? (p.CecumReached == true ? "بلغ الأعور" : "لم يبلغ الأعور") : (p.CecumReached == true ? "Caecum reached" : "Caecum not reached"))
				  + (p.WithdrawalMinutes is int w ? (ar ? $" · زمن السحب {w} دقيقة" : $" · withdrawal {w} min") : "")
				  + (p.BowelPrepScore is int b ? (ar ? $" · بوسطن {b}" : $" · Boston {b}") : "");
			header["Biopsies"] = p.Biopsies == 0 ? (ar ? "لم تؤخذ خزعات" : "No biopsy taken")
				: (ar ? $"{p.Biopsies} أوعية خزعات" : $"{p.Biopsies} biopsy jars") + (caseNo == null ? "" : (ar ? " — حالة الأنسجة " : " — pathology case ") + caseNo);
			builder.AddRow(header);
			return builder.Build(totalRowCount: 1);
		}
	}

	public sealed class HospitalCardioReportSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		private readonly IServiceProvider? _services;   // the restricted-file gate is resolved on use
		public HospitalCardioReportSource(CrossDbContext db, IServiceProvider? services = null) { _db = db; _services = services; }
		public string Key => HospitalDocumentDatasetCodes.CardioReport;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var ctx = query.Context; var ct = cancellationToken;
			var builder = new ReportDataSetBuilder(query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns);
			if (ctx.CompanyId <= 0) return builder.Build(totalRowCount: 0);
			var id = query.Parameters.GetInt("CardioStudyId");
			if (id is not > 0) return builder.Build(totalRowCount: 0);
			var s = await _db.Set<HospitalCardioStudy>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == id.Value && x.CompanyId == ctx.CompanyId && x.Status == HospitalCardioStatus.Reported, ct);
			if (s == null) return builder.Build(totalRowCount: 0);
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == s.PatientId && x.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return builder.Build(totalRowCount: 0);
			bool ar = AccountingSourceHelpers.Arabic(query);
			var doc = await HospitalProcedureRows.PractitionerOfAsync(_db, ctx.CompanyId, s.ReportedByEmployeeId, ct);
			bool ecg = s.Kind == HospitalCardioKind.Ecg;

			if (await HospitalDocumentGate.RefusalAsync(_services, _db, query, patient.ID, ct) is { } refused) return builder.Build(totalRowCount: 0, notice: refused);   // a restricted file prints only for whom it opens (H64)
			var header = await HospitalDocumentRows.HeaderAsync(_db, ctx, ar, patient, doc, s.StudyNo, s.ReportedAt ?? s.RequestedAt, s.RequestedAt, ct);
			header["LineNo"] = 1;
			bool holter = s.Kind == HospitalCardioKind.Holter;   // SQL-139
			header["Study"] = ecg ? (ar ? "تخطيط القلب الكهربائي (12 قطبًا)" : "12-lead electrocardiogram")
				: holter ? (ar ? "تخطيط القلب المتنقل (هولتر)" : "Ambulatory ECG (Holter)") : (ar ? "صدى القلب عبر الصدر" : "Transthoracic echocardiogram");
			header["Indication"] = s.Indication;
			header["Measurements"] = holter ? HospitalHolterRules.ReportText(s, ar) : ecg
				? (ar ? $"النبض {s.HeartRate} · النظم {s.Rhythm}" : $"Rate {s.HeartRate} · rhythm {s.Rhythm}") + $"\nPR {s.PrMs} ms · QRS {s.QrsMs} ms · QT {s.QtMs} ms · QTc {s.QtcMs} ms (Bazett) · " + (ar ? "المحور " : "axis ") + s.Axis + "°"
				: (ar ? $"الكسر القذفي {s.EfPercent}%" : $"Ejection fraction {s.EfPercent}%")
				  + (string.IsNullOrWhiteSpace(s.Chambers) ? "" : "\n" + (ar ? "حجرات القلب: " : "Chambers: ") + s.Chambers)
				  + (string.IsNullOrWhiteSpace(s.Valves) ? "" : "\n" + (ar ? "الصمامات: " : "Valves: ") + s.Valves)
				  + (string.IsNullOrWhiteSpace(s.WallMotion) ? "" : "\n" + (ar ? "حركة الجدار: " : "Wall motion: ") + s.WallMotion)
				  + (string.IsNullOrWhiteSpace(s.Pericardium) ? "" : "\n" + (ar ? "التامور: " : "Pericardium: ") + s.Pericardium);
			header["Interpretation"] = s.Interpretation;
			header["Critical"] = s.Critical ? (ar ? "نتيجة حرجة: " : "CRITICAL: ") + s.CriticalWhy?.Replace(";", " · ") : null;
			header["SignedAt"] = s.ReportedAt?.ToLocalTime();
			builder.AddRow(header);
			return builder.Build(totalRowCount: 1);
		}
	}

	/// SQL-117 — the words of a signed nerve function test, as the report prints them (pure: the tests read them).
	public static class HospitalNerveReportText
	{
		private static string N(decimal? v) => v is decimal d ? d.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "—";
		public static string GradeName(string? g, bool ar) => g switch
		{
			HospitalNerveGrade.Normal => ar ? "طبيعي" : "Normal",
			HospitalNerveGrade.Moderate => ar ? "اعتلال متوسط" : "Moderate dysfunction",
			HospitalNerveGrade.Severe => ar ? "اعتلال شديد" : "Severe dysfunction",
			_ => "—",
		};

		/// Two lines: the hands, then the feet - left, right, mean and left-right asymmetry.
		public static string Readings(HospitalNerveStudy s, bool ar)
		{
			string Line(string arName, string enName, decimal? l, decimal? r) =>
				(ar ? arName + ": يسار " + N(l) + " · يمين " + N(r) + " · المتوسط " + N(HospitalNerveRules.Mean(l, r)) + " · عدم التماثل " + HospitalNerveRules.Asymmetry(l, r) + "%"
					: enName + ": left " + N(l) + " · right " + N(r) + " · mean " + N(HospitalNerveRules.Mean(l, r)) + " · asymmetry " + HospitalNerveRules.Asymmetry(l, r) + "%");
			return Line("اليدان", "Hands", s.HandLeft, s.HandRight) + "\n" + Line("القدمان", "Feet", s.FootLeft, s.FootRight);
		}

		/// The grade kept with the signed report, each side's grade, the cardiac autonomic risk, and the cut-offs used.
		public static string Result(HospitalNerveStudy s, bool ar)
		{
			string feet = GradeName(HospitalNerveRules.FeetGrade(s), ar), hands = GradeName(HospitalNerveRules.HandsGrade(s), ar);
			var line1 = ar ? GradeName(s.Grade, ar) + " (القدمان: " + feet + " · اليدان: " + hands + ")" : GradeName(s.Grade, ar) + " (feet: " + feet + " · hands: " + hands + ")";
			var can = s.CanRisk is int c ? "\n" + (ar ? "خطر اعتلال الأعصاب القلبية الذاتية: " : "Cardiac autonomic neuropathy risk: ") + c + "%" : "";
			var cut = "\n" + (ar
				? $"حدود الشركة المصنعة: القدمان {N(HospitalNerveRules.FeetNormalFrom)} فأكثر طبيعي وأقل من {N(HospitalNerveRules.FeetSevereBelow)} شديد؛ اليدان {N(HospitalNerveRules.HandsNormalFrom)} فأكثر طبيعي وأقل من {N(HospitalNerveRules.HandsSevereBelow)} شديد"
				: $"Manufacturer's cut-offs: feet {N(HospitalNerveRules.FeetNormalFrom)} or more normal, below {N(HospitalNerveRules.FeetSevereBelow)} severe; hands {N(HospitalNerveRules.HandsNormalFrom)} or more normal, below {N(HospitalNerveRules.HandsSevereBelow)} severe");
			return line1 + can + cut;
		}
	}

	public sealed class HospitalNerveReportSource : IReportDataSource
	{
		private readonly CrossDbContext _db;
		private readonly IServiceProvider? _services;   // the restricted-file gate is resolved on use
		public HospitalNerveReportSource(CrossDbContext db, IServiceProvider? services = null) { _db = db; _services = services; }
		public string Key => HospitalDocumentDatasetCodes.NerveReport;

		public async Task<ReportDataSet> FetchAsync(ReportDataQuery query, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(query);
			var ctx = query.Context; var ct = cancellationToken;
			var builder = new ReportDataSetBuilder(query.RequestedColumns.Count > 0 ? query.RequestedColumns : query.Definition.Columns);
			if (ctx.CompanyId <= 0) return builder.Build(totalRowCount: 0);
			var id = query.Parameters.GetInt("NerveStudyId");
			if (id is not > 0) return builder.Build(totalRowCount: 0);
			// only a SIGNED test prints: a device reading the doctor has not confirmed is never a report
			var s = await _db.Set<HospitalNerveStudy>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == id.Value && x.CompanyId == ctx.CompanyId && x.Status == HospitalNerveStatus.Reported, ct);
			if (s == null) return builder.Build(totalRowCount: 0);
			var patient = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == s.PatientId && x.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return builder.Build(totalRowCount: 0);
			bool ar = AccountingSourceHelpers.Arabic(query);
			var doc = await HospitalProcedureRows.PractitionerOfAsync(_db, ctx.CompanyId, s.ReportedByEmployeeId, ct);

			if (await HospitalDocumentGate.RefusalAsync(_services, _db, query, patient.ID, ct) is { } refused) return builder.Build(totalRowCount: 0, notice: refused);   // a restricted file prints only for whom it opens (H64)
			var header = await HospitalDocumentRows.HeaderAsync(_db, ctx, ar, patient, doc, s.StudyNo, s.ReportedAt ?? s.RequestedAt, s.RequestedAt, ct);
			header["LineNo"] = 1;
			header["Study"] = ar ? "التوصيل الكهروكيميائي للجلد (Sudoscan)" : "Electrochemical skin conductance (Sudoscan)";
			header["Indication"] = s.Indication;
			header["Readings"] = HospitalNerveReportText.Readings(s, ar);
			header["Result"] = HospitalNerveReportText.Result(s, ar);
			header["Interpretation"] = s.Interpretation;
			header["Device"] = string.IsNullOrEmpty(s.DeviceName) ? (ar ? "أُدخلت القراءات من مطبوعة الجهاز" : "Readings typed from the device printout")
				: (ar ? "قراءة الجهاز " : "Device reading ") + s.DeviceName + (s.DeviceReadAt is DateTime at ? " · " + HospitalNursingService.UtcToWard(at).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "");
			header["SignedAt"] = s.ReportedAt?.ToLocalTime();
			builder.AddRow(header);
			return builder.Build(totalRowCount: 1);
		}
	}
}
