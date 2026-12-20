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
	// EXTERNAL CONSULTANTS — patients shared with doctors outside the hospital, and what came back.
	//
	// THE QUESTION THIS SCREEN IS ASKED is "who is waiting on whom": an opinion that came back and sits
	// unread waits on OUR doctor, and leads; a share with no opinion yet waits on the consultant. A share
	// that ends within a day is named, because after it ends the consultant can no longer read the record
	// and an unanswered question is lost with it.
	// =================================================================================================
	public sealed class ExternalConsultPage : IPageAi
	{
		public const string PageKey = "hospital.external-consult";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public ExternalConsultPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Consult;
		public AskText Title => AskText.Of("الاستشاريون من الخارج", "External consultants");

		private static readonly Screen Me = Screen.At("Hospital", "ExternalConsult");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var svc = ActivatorUtilities.CreateInstance<HospitalExternalConsultService>(_sp);
			if (!await svc.ReadyAsync(ctx, ct))
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of("جداول الاستشاريين من الخارج غير مثبَّتة على قاعدة البيانات هذه.",
					"The external consultants tables are not installed on this database."));

			var now = DateTime.UtcNow;
			var live = (await svc.GrantsAsync(ctx, null, "live", 1, now, ct));
			var liveRows = live.Rows;
			int pending = await svc.PendingOpinionsAsync(ctx, ct);
			var consultants = await svc.ActiveConsultantsAsync(ctx, ct);
			var settings = await svc.SettingsAsync(ctx, ct);
			var endingSoon = liveRows.Where(r => r.Grant.ValidTo <= now.AddHours(24) && r.Opinions == 0).ToList();
			int unanswered = liveRows.Count(r => r.Opinions == 0);

			var figures = new List<PageFigure>
			{
				new("pending", AskText.Of("آراء تنتظر الطبيب المعالج", "Opinions waiting for the treating doctor"), N(pending), pending > 0),
				new("live", AskText.Of("مرضى مشارَكون الآن", "Patients shared now"), N(live.Total)),
				new("unanswered", AskText.Of("بلا رأي بعد", "No opinion yet"), N(unanswered), unanswered > 0),
				new("ending", AskText.Of("تنتهي خلال يوم بلا رأي", "Ending within a day with no opinion"), N(endingSoon.Count), endingSoon.Count > 0),
				new("consultants", AskText.Of("استشاريون نشطون", "Active consultants"), N(consultants.Count)),
			};
			var findings = new List<PageFinding>();
			foreach (var r in endingSoon)
				findings.Add(new PageFinding(AskText.Of($"تنتهي مشاركة {r.Patient} مع {r.Consultant} خلال يوم ولم يصل رأي بعد.",
					$"{r.PatientEn}'s share with {r.ConsultantEn ?? r.Consultant} ends within a day and no opinion has come back.")));

			var fee = settings.Paid
				? AskText.Of($"الاستشارة مدفوعة: {settings.DefaultFee.ToString("0.###", CultureInfo.InvariantCulture)} ما لم يكن للاستشاري أجره.", $"Consultations are charged: {settings.DefaultFee.ToString("0.###", CultureInfo.InvariantCulture)} unless the consultant has their own fee.")
				: AskText.Of("الاستشارات غير مدفوعة.", "Consultations are not charged.");
			var spoken = pending > 0
				? AskText.Of($"{N(pending)} رأي من الخارج ينتظر قرار الطبيب المعالج، و{N(live.Total)} مريض مشارَك الآن. {fee.Ar}", $"{N(pending)} opinion(s) from abroad wait for the treating doctor, and {N(live.Total)} patient(s) are shared now. {fee.En}")
				: AskText.Of($"لا رأي ينتظر القرار؛ {N(live.Total)} مريض مشارَك الآن، {N(unanswered)} منهم بلا رأي بعد. {fee.Ar}", $"No opinion is waiting; {N(live.Total)} patient(s) are shared now, {N(unanswered)} with no opinion yet. {fee.En}");
			return new PageReport { Answered = true, Spoken = spoken, Figures = figures, Findings = findings };
		}
	}
}
