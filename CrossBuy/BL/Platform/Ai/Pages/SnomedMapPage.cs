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
	// THE SNOMED CT ALLERGY CODES SCREEN, read aloud (SNOMED step 4, SQL-159): how many of the allergen list's items carry
	// a code, how many "falls under" pairs are recorded, and how many of each are test rows. Read only; no act: the map is
	// the pharmacist's, entered on the screen under the hospital's own licence.
	// =================================================================================================
	public sealed class SnomedMapPage : IPageAi
	{
		public const string PageKey = "hospital.snomed-map";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public SnomedMapPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.SnomedMap is `pharmacy`, like the drug record it serves).
		public string Action => HospitalActions.Pharmacy;
		public AskText Title => AskText.Of("رموز SNOMED CT للحساسية", "SNOMED CT allergy codes");

		private static readonly Screen Me = Screen.At("Hospital", "SnomedMap");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		/// The sentence the figures make. Exposed for the tests.
		/// sg50b: imports read and kept, not applied yet. Exposed for the tests.
		public static AskText Waiting(int n) => AskText.Of($"ملفات استيراد قُرئت ولم تُطبَّق بعد: {N(n)} — طبّقها من «آخر عمليات الاستيراد» أو اتركها.",
			$"{N(n)} imported files read but not applied yet — apply them from “The latest imports”, or leave them.");

		public static AskText Sentence(HospitalSnomedMapCounts c) => !c.Installed
			? AskText.Of("جداول SNOMED CT لم تُنشأ بعد (SQL-159): فحوص الحساسية تعمل بالأسماء وحدها.", "The SNOMED CT tables are not created yet (SQL-159): allergy checks run on names only.")
			: AskText.Of($"رموز قائمة مُسبِّبات الحساسية: {N(c.Codes)} من {N(c.Items)}، التجريبي منها {N(c.TestCodes)}. أزواج «يندرج تحت»: {N(c.Pairs)}، التجريبي منها {N(c.TestPairs)}.",
				$"Allergen list codes: {N(c.Codes)} of {N(c.Items)}, {N(c.TestCodes)} of them test. “Falls under” pairs: {N(c.Pairs)}, {N(c.TestPairs)} of them test.");

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			if (!await _sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Pharmacy, null, ct))
				return PageReport.Refuse(AskRefusal.NotPermitted, AskText.Of("رموز SNOMED CT تحتاج صلاحية الصيدلية في المستشفى.", "The SNOMED CT codes need the hospital pharmacy permission."));
			var c = await ActivatorUtilities.CreateInstance<HospitalSnomedMapService>(_sp).CountsAsync(ctx, ct);
			var findings = new List<PageFinding>();
			if (c.Installed && c.Codes == 0 && c.Pairs == 0)
				findings.Add(new PageFinding(AskText.Of("لم يُدخَل أي رمز بعد: فحوص الحساسية تعمل بالأسماء وحدها حتى تُدخَل رموز من إصدار SNOMED CT المرخَّص للمستشفى.",
					"No code entered yet: allergy checks run on names only until codes from the hospital's licensed SNOMED CT release are entered.")));
			var waiting = await ActivatorUtilities.CreateInstance<HospitalSnomedImportService>(_sp).WaitingAsync(ctx, HospitalSnomedImportKind.Pairs, ct);   // sg50b; sg53: the pairs' imports only
			if (waiting > 0)
				findings.Add(new PageFinding(Waiting(waiting)));
			if (c.TestCodes + c.TestPairs > 0)
				findings.Add(new PageFinding(AskText.Of($"صفوف تجريبية: {N(c.TestCodes + c.TestPairs)} — احذفها أو ألغِ علامتها قبل التشغيل الفعلي.",
					$"{N(c.TestCodes + c.TestPairs)} test rows — remove them or clear their mark before going live.")));
			return new PageReport
			{
				Answered = true,
				Spoken = Sentence(c),
				Figures = new List<PageFigure>
				{
					new("codes", AskText.Of("رموز القائمة", "List codes"), N(c.Codes)),
					new("testCodes", AskText.Of("رموز تجريبية", "Test codes"), N(c.TestCodes), c.TestCodes > 0),
					new("pairs", AskText.Of("أزواج يندرج تحت", "Falls-under pairs"), N(c.Pairs)),
					new("testPairs", AskText.Of("أزواج تجريبية", "Test pairs"), N(c.TestPairs), c.TestPairs > 0),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalSnomedAllergenCodes", "HospitalSnomedAllergenMembers", "HospitalSnomedImports" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Pharmacy,
				},
			};
		}

		/// No question of its own beyond the screen's figures: the report answers «how many codes and pairs, how many test».
		public Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default) => Task.FromResult<PageAnswer?>(null);
	}
}
