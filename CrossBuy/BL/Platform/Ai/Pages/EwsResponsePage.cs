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
	// THE EARLY-WARNING RESPONSE (sg32) — which alerts nobody has answered, and which went up the line.
	//
	// THE QUESTION THIS SCREEN IS ASKED is "is any deteriorating patient waiting for someone": an alert past
	// its answer time leads, named with the patient; then the ones sent to a doctor because nobody answered.
	// With tracking off the screen says so, rather than reporting an empty list as "all answered".
	// =================================================================================================
	public sealed class EwsResponsePage : IPageAi
	{
		public const string PageKey = "hospital.ews-response";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public EwsResponsePage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الإنذار المبكر: الاستجابة", "Early warning response");

		private static readonly Screen Me = Screen.At("Hospital", "EwsAlerts");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var svc = ActivatorUtilities.CreateInstance<HospitalEwsResponseService>(_sp);
			var (settings, settingsReady) = await svc.SettingsAsync(ctx, ct);
			var (rows, open, ready) = await svc.ListAsync(ctx, null, "open", 1, 50, ct);
			if (!ready || !settingsReady)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of("جداول الاستجابة للإنذار المبكر غير مثبَّتة على قاعدة البيانات هذه.", "The early warning response tables are not installed on this database."));
			if (!settings.TrackResponse)
				return new PageReport { Answered = true, Spoken = AskText.Of("تتبّع الاستجابة للإنذار المبكر مُطفأ في هذه المنشأة، فلا تُحفظ الإنذارات ولا تُرفع إلى الأطباء.", "Early warning response tracking is off for this facility: alerts are not kept or sent up the line.") };
			var now = DateTime.UtcNow;
			var late = rows.Where(r => r.Alert.ResponseDueAt < now).ToList();
			int sent = rows.Count(r => r.Alert.EscalatedAt != null || r.Alert.OnCallAt != null);
			var figures = new List<PageFigure>
			{
				new("open", AskText.Of("لم يُجَب عنها", "Not answered"), N(open), open > 0),
				new("late", AskText.Of("تجاوزت وقت الإجابة", "Past their answer time"), N(late.Count), late.Count > 0),
				new("sent", AskText.Of("رُفعت إلى طبيب", "Sent to a doctor"), N(sent), sent > 0),
			};
			var findings = late.Take(5).Select(r => new PageFinding(AskText.Of(
				$"{r.Patient} ({r.Mrn}): إنذار {r.Alert.Scale} لم يُجَب عنه منذ {N((int)(now - r.Alert.RaisedAt).TotalMinutes)} دقيقة.",
				$"{r.PatientEn} ({r.Mrn}): a {r.Alert.Scale} alert unanswered for {N((int)(now - r.Alert.RaisedAt).TotalMinutes)} min."))).ToList();
			var spoken = open > 0
				? AskText.Of($"{N(open)} إنذار مبكر لم يُجَب عنه، منها {N(late.Count)} تجاوز وقته و{N(sent)} رُفع إلى طبيب.", $"{N(open)} early warning alert(s) not answered, {N(late.Count)} past their time and {N(sent)} sent to a doctor.")
				: AskText.Of("كل الإنذارات المبكرة المحفوظة أُجيب عنها.", "Every kept early warning alert has been answered.");
			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
