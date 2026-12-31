using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE ICD-10 DIAGNOSIS CODES SCREEN, read aloud (SQL-163, sg51a): how many of the hospital's active ICD-10 codes carry a
	// SNOMED CT concept. Read only; no act: the map is the hospital's, entered on the screen under its own licence.
	// =================================================================================================
	public sealed class DiagnosisCodesPage : IPageAi
	{
		public const string PageKey = "hospital.diagnosis-codes";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DiagnosisCodesPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.DiagnosisCodes is `manage`, like the catalogue's seed).
		public string Action => HospitalActions.Manage;
		public AskText Title => AskText.Of("رموز التشخيص ICD-10", "ICD-10 diagnosis codes");

		private static readonly Screen Me = Screen.At("Hospital", "DiagnosisCodes");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// The sentence the figures make. Exposed for the tests.
		public static AskText Sentence(HospitalDiagnosisCatalogCounts c) => !c.Installed
			? AskText.Of("عمود SNOMED CT لرموز التشخيص لم يُنشأ بعد (SQL-163).", "The SNOMED CT column of the diagnosis codes is not created yet (SQL-163).")
			: AskText.Of($"رموز التشخيص ICD-10 الفعّالة: {N(c.Codes)}، يحمل منها مفهوم SNOMED CT: {N(c.WithSnomed)}.",
				$"Active ICD-10 diagnosis codes: {N(c.Codes)}, {N(c.WithSnomed)} of them with a SNOMED CT concept.");

		/// sg53: diagnosis catalogue imports read but not applied. Exposed for the tests.
		public static AskText Waiting(int n) => AskText.Of($"ملفات استيراد لرموز التشخيص قُرئت ولم تُطبَّق بعد: {N(n)} — طبّقها من «آخر عمليات الاستيراد» أو اتركها.",
			$"{N(n)} diagnosis code import files read but not applied yet — apply them from “The latest imports”, or leave them.");

		public static readonly AskText FullListMissing = AskText.Of("القائمة الكاملة ICD-10-CM لم تُحمَّل بعد: لا يجد الطبيب إلا رموز المستشفى. حمّلها من زر «تحميل القائمة الكاملة».",
			"The full ICD-10-CM list is not loaded yet: a doctor finds the hospital's own codes only. Load it with “Load the full list”.");

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			if (!await _sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Manage, null, ct))
				return PageReport.Refuse(AskRefusal.NotPermitted, AskText.Of("رموز التشخيص تحتاج صلاحية إدارة المستشفى.", "The diagnosis codes need the hospital management permission."));
			var c = await ActivatorUtilities.CreateInstance<HospitalDiagnosisCatalogService>(_sp).CountsAsync(ctx, ct);
			var findings = new List<PageFinding>();
			if (c.Installed && c.Codes > 0 && c.WithSnomed == 0)
				findings.Add(new PageFinding(AskText.Of("لا يحمل أي رمز مفهوم SNOMED CT بعد: التشخيصات تُسجَّل بـ ICD-10 وحده حتى تُدخَل المفاهيم من إصدار SNOMED CT المرخَّص للمستشفى.",
					"No code carries a SNOMED CT concept yet: diagnoses are recorded with ICD-10 alone until concepts from the hospital's licensed SNOMED CT release are entered.")));
			// SQL-207: the full ICD-10-CM list the doctor's search reads after the hospital's own codes
			var full = await ActivatorUtilities.CreateInstance<HospitalReferenceListService>(_sp).Icd10CountAsync(ct);
			if (full == 0) findings.Add(new PageFinding(FullListMissing));
			var waiting = await ActivatorUtilities.CreateInstance<HospitalSnomedImportService>(_sp).WaitingAsync(ctx, HospitalSnomedImportKind.Dx, ct);   // sg53
			if (waiting > 0) findings.Add(new PageFinding(Waiting(waiting)));
			return new PageReport
			{
				Answered = true,
				Spoken = Sentence(c),
				Figures = new List<PageFigure>
				{
					new("codes", AskText.Of("رموز ICD-10", "ICD-10 codes"), N(c.Codes)),
					new("fullList", AskText.Of("رموز القائمة الكاملة ICD-10-CM", "Codes of the full ICD-10-CM list"), N(full ?? 0)),
					new("withSnomed", AskText.Of("تحمل مفهوم SNOMED CT", "With a SNOMED CT concept"), N(c.WithSnomed)),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDiagnosisCodes", "HospitalSnomedImports", "HospitalIcd10References" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Manage,
				},
			};
		}

		/// No question of its own beyond the screen's figures: the report answers «how many codes carry a concept».
		public Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default) => Task.FromResult<PageAnswer?>(null);
	}
}
