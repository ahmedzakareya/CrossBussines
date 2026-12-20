using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// NERVE FUNCTION TESTS (Sudoscan) — what waits to be signed, and who came out severe.
	//
	// THE QUESTION THIS SCREEN IS ASKED is "what is waiting on the doctor, and who is getting worse": a
	// test the device has already read waits only for the signature and leads; a severe grade is named
	// with the patient; a patient whose feet fell since the last test is named with the change.
	// =================================================================================================
	public sealed class NerveFunctionPage : IPageAi
	{
		public const string PageKey = "hospital.nerve-function";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public NerveFunctionPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.ClinicalRead;
		public AskText Title => AskText.Of("فحوص وظائف الأعصاب", "Nerve function tests");

		private static readonly Screen Me = Screen.At("Hospital", "NerveFunction");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static string D(decimal v) => v.ToString("0.0", CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var svc = ActivatorUtilities.CreateInstance<HospitalNerveService>(_sp);
			var (rows, total, waiting, severe, ready) = await svc.ListAsync(ctx, null, null, null, 1, ct);
			if (!ready)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of("جدول فحوص وظائف الأعصاب غير مثبَّت على قاعدة البيانات هذه.", "The nerve function table is not installed on this database."));

			int deviceRead = rows.Count(r => r.Study.Status == HospitalNerveStatus.Requested && r.Study.DeviceReadAt != null);
			var figures = new List<PageFigure>
			{
				new("waiting", AskText.Of("تنتظر التوقيع", "Waiting to be signed"), N(waiting), waiting > 0),
				new("device", AskText.Of("قرأها الجهاز وتنتظر الطبيب", "Read by the device, waiting for the doctor"), N(deviceRead), deviceRead > 0),
				new("severe", AskText.Of("بدرجة شديدة", "Graded severe"), N(severe), severe > 0),
				new("total", AskText.Of("كل الفحوص", "All tests"), N(total)),
			};
			var findings = new List<PageFinding>();
			foreach (var r in rows.Where(r => r.Study.Grade == HospitalNerveGrade.Severe).Take(5))
				findings.Add(new PageFinding(AskText.Of($"{r.Patient}: درجة شديدة في الفحص {r.Study.StudyNo}.", $"{r.PatientEn}: graded severe on {r.Study.StudyNo}.")));
			foreach (var r in rows.Where(r => r.Study.Status == HospitalNerveStatus.Reported && r.Previous != null).Take(20))
			{
				var now = HospitalNerveRules.Mean(r.Study.FootLeft, r.Study.FootRight); var before = HospitalNerveRules.Mean(r.Previous!.FootLeft, r.Previous.FootRight);
				if (now is decimal a && before is decimal b && b - a >= 10)
					findings.Add(new PageFinding(AskText.Of($"{r.Patient}: انخفض متوسط القدمين من {D(b)} إلى {D(a)} ميكروسيمنز منذ الفحص السابق.", $"{r.PatientEn}: the feet fell from {D(b)} to {D(a)} µS since the last test.")));
			}
			var spoken = waiting > 0
				? AskText.Of($"{N(waiting)} فحص ينتظر توقيع الطبيب، منها {N(deviceRead)} قرأها الجهاز؛ و{N(severe)} بدرجة شديدة.", $"{N(waiting)} test(s) wait for the doctor's signature, {N(deviceRead)} of them read by the device; {N(severe)} graded severe.")
				: AskText.Of($"لا فحص ينتظر التوقيع؛ {N(total)} فحص في القائمة، {N(severe)} منها بدرجة شديدة.", $"No test waits for a signature; {N(total)} test(s) in the list, {N(severe)} graded severe.");
			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
