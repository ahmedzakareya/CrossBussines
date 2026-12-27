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
	// THE LABORATORY BENCH, READ ALOUD — the third screen to claim the assistant.
	//
	// THE LAB IS A PIPELINE, NOT A QUEUE, and that is the whole difference from the two screens
	// before it. The desk has people waiting and the pharmacy has prescriptions waiting; the bench
	// has an order moving through five states — ordered, collected, received, resulted, verified —
	// and the question that matters is never "how many" but "where is it stuck". So the report
	// states the PIPELINE, and the findings name the stage that has stopped moving.
	//
	// A CRITICAL RESULT IS NOT A STATISTIC. An unacknowledged critical is a patient whose doctor
	// has not been told something dangerous, and it is the one number on this screen that must
	// never be read out in the middle of a list. It leads the report, it leads the findings, and
	// it has a question of its own, so nobody has to guess the right way to ask.
	//
	// THE SAME NUMBERS AS THE SCREEN. StatsAsync and WorklistAsync, with the controller's own
	// clock (DateTime.Today.ToUniversalTime()), are exactly the calls HospitalController.Lab
	// makes. The assistant may never hold a number the tile beside it disagrees with.
	//
	// WHAT A ROW SAYS. The patient, the accession number, the test, the priority, the state and
	// how long it has been there — every one of which the worklist already prints. The assistant
	// is not a new disclosure surface; it reads the screen the person is standing in front of, and
	// it gates on that screen's own permission.
	// =================================================================================================
	public sealed class LabPage : IPageAi
	{
		public const string PageKey = "hospital.lab";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public LabPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate. Working the bench (lab) and releasing a result (lab-verify) are
		/// stricter, and they belong to the ACTS, not to reading what is already drawn.
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("المختبر", "Laboratory");

		/// <summary>Where this screen is in the menu, and the way to it.</summary>
		/// <remarks>
		/// THIRTEEN HOSPITAL SCREENS DECLARED NEITHER OF THESE, and the seven screens outside
		/// the hospital declared both. So every how-to answer about the hospital named no
		/// place and offered no link: the layer worked and had nothing to say. Taken from
		/// MainMenu.Hospital() rather than written from memory — a path somebody cannot find
		/// is worse than no path, because they go looking and blame themselves.
		/// </remarks>
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Hospital", "Lab");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.LabCritical, AskVocabulary.LabQueue };

		internal static HospitalLabService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalLabService>(sp);

		/// The controller's clock, copied rather than re-derived — the day boundary decides every
		/// figure on the screen and an hour's drift would report a different hospital.
		private static DateTime DayStart() => DateTime.Today.ToUniversalTime();

		/// The Arabic for each pipeline state. The constants are English codes by design
		/// (a code column holds a code, never prose), so the screen's wording lives here.
		private static AskText Stage(string status) => status switch
		{
			HospitalLabStatus.Ordered => AskText.Of("مطلوبة", "Ordered"),
			HospitalLabStatus.Collected => AskText.Of("سُحبت العينة", "Collected"),
			HospitalLabStatus.Received => AskText.Of("وصلت المختبر", "Received"),
			HospitalLabStatus.Resulted => AskText.Of("أُدخلت النتيجة", "Resulted"),
			HospitalLabStatus.Verified => AskText.Of("معتمدة", "Verified"),
			_ => AskText.Of(status, status),
		};

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			var svc = Svc(_sp);
			var now = DateTime.UtcNow;
			var s = await svc.StatsAsync(ctx, DayStart(), ct);
			var work = await svc.WorklistAsync(ctx, null, null, ct);

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				// THE CRITICALS FIRST. Not because they are the biggest number — they are usually
				// the smallest — but because the order of a report states what matters.
				new("criticals", AskText.Of("نتائج حرجة بلا تبليغ", "Criticals not acknowledged"),
					N(s.OpenCriticals), s.OpenCriticals > 0),
				new("awaiting", AskText.Of("تنتظر الاعتماد", "Awaiting verification"),
					N(s.AwaitingVerification), s.AwaitingVerification > 0),
				new("today", AskText.Of("طلبات اليوم", "Orders today"), N(s.OrdersToday)),
				new("tat", AskText.Of("متوسط زمن الإنجاز", "Average turnaround"),
					s.AvgTurnaroundMinutes is int t ? PageSay.WaitText(t) : "—"),
			};
			// The pipeline, state by state — the shape of the bench rather than a total.
			foreach (var st in HospitalLabStatus.All)
				figures.Add(new PageFigure("pipe." + st, Stage(st),
					N(s.Pipeline.GetValueOrDefault(st)), false));

			// An urgent order that has not reached the bench is the bench's own backlog.
			int stat = work.Count(r => r.Priority == HospitalLabPriority.Stat
				&& r.Status != HospitalLabStatus.Verified);
			int uncollected = work.Count(r => r.Status == HospitalLabStatus.Ordered
				&& (now - DateTime.SpecifyKind(r.OrderedAt, DateTimeKind.Utc)).TotalHours >= 4);

			var findings = new List<PageFinding>();
			if (s.OpenCriticals > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"نتائج حرجة لم يُبلَّغ عنها الطبيب بعد: {PageSay.Ar(s.OpenCriticals, PageSay.Results)} — هذه أول ما يُعمل.",
					$"Critical results not yet acknowledged: {PageSay.En(s.OpenCriticals, "result", "results")} — these come first.")));
			if (stat > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"عاجل وما زال مفتوحًا: {PageSay.Ar(stat, PageSay.Orders)}.",
					$"Stat and still open: {PageSay.En(stat, "order", "orders")}.")));
			if (s.AwaitingVerification > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"أُدخلت ولم تُعتمد: {PageSay.Ar(s.AwaitingVerification, PageSay.Results)}؛ الطبيب لا يراها قبل الاعتماد.",
					$"Entered but not verified: {PageSay.En(s.AwaitingVerification, "result", "results")}; the doctor does not see them until they are.")));
			if (uncollected > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"مضى عليه أكثر من أربع ساعات ولم تُسحب عينته: {PageSay.Ar(uncollected, PageSay.Orders)}.",
					$"More than four hours old with no specimen collected: {PageSay.En(uncollected, "order", "orders")}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"المختبر منضبط: لا نتيجة حرجة معلّقة، ولا نتيجة تنتظر الاعتماد.",
					"The lab is clear: nothing critical pending, nothing waiting to be verified."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					(s.OpenCriticals > 0 ? $"تنتظر التبليغ: {PageSay.Ar(s.OpenCriticals, PageSay.Results)} حرجة. " : "")
						+ $"اليوم {PageSay.Ar(s.OrdersToday, PageSay.Orders)}، و{PageSay.Ar(s.AwaitingVerification, PageSay.Results)} تنتظر الاعتماد"
						+ (s.AvgTurnaroundMinutes is int a1 ? $"، ومتوسط الإنجاز {PageSay.Wait(a1).Ar}." : "."),
					(s.OpenCriticals > 0 ? $"{s.OpenCriticals} critical results await acknowledgement. " : "")
						+ $"{s.OrdersToday} orders today, {s.AwaitingVerification} awaiting verification"
						+ (s.AvgTurnaroundMinutes is int a2 ? $", average turnaround {PageSay.Wait(a2).En}." : ".")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalLabOrders", "HospitalLabResults", "HospitalPatients" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			var isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;

			// p138b: «هل جهاز التحاليل متصل؟» names the lab but asks about the device ports - the interfaces screen's own answer,
			// under its own right, tried first as the front desk does (it was answered with the orders list)
			if (await HospitalListenerAnswers.AnswerAsync(_sp, ctx, question, ct) is PageAnswer ports) return ports;

			bool Asked(string concept) =>
				AskVocabulary.Of(concept).Any(p => ArabicLexicon.Weigh(said, p) > 0);

			// THE CRITICALS ARE ASKED FIRST, and answered even when the answer is none. A critical
			// result is the one thing on this screen somebody may be checking because they are
			// worried, and "لم أفهم" is the wrong reply to that question.
			if (Asked(AskVocabulary.LabCritical))
			{
				var all = await Svc(_sp).WorklistAsync(ctx, null, null, ct);
				var open = all.Where(r => r.CriticalOpen).OrderBy(r => r.OrderedAt).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = open.Count == 0
						? AskText.Of("لا توجد نتائج حرجة معلّقة.", "No critical results are pending.")
						: AskText.Of($"{PageSay.Ar(open.Count, PageSay.Results)} حرجة لم يُبلَّغ عنها بعد.",
							$"{open.Count} critical results have not been acknowledged."),
					Notes = open.Count == 0 ? null : AskText.Of(
						"التبليغ يُسجَّل من شاشة النتيجة نفسها، ويُقرأ على الطبيب ويُعاد عليه.",
						"Acknowledgement is recorded on the result screen itself, read to the doctor and read back."),
					People = open.Select(r => Row(r, now, isAr)).ToList(),
				};
			}

			if (Asked(AskVocabulary.NeedsAttention))
			{
				var report = await ReportAsync(scope, ct);
				if (!report.Answered) return null;
				var needs = report.Findings.Where(f => f.Attention)
					.Select(f => f.Text.ForCulture(CultureInfo.CurrentUICulture)).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = needs.Count == 0
						? AskText.Of("لا شيء يستدعي تدخُّلًا الآن.", "Nothing needs a hand right now.")
						: AskText.Of($"ما يحتاج انتباهك: {PageSay.Ar(needs.Count, PageSay.Things)}.",
							$"Needs your attention: {PageSay.En(needs.Count, "item", "items")}."),
					Facts = needs,
				};
			}

			if (!Asked(AskVocabulary.LabQueue)) return null;

			var rows = await Svc(_sp).WorklistAsync(ctx, null, null, ct);
			var openRows = rows.Where(r => r.Status != HospitalLabStatus.Verified)
				.OrderByDescending(r => r.Priority == HospitalLabPriority.Stat)
				.ThenBy(r => r.OrderedAt).ToList();

			// COMPUTED, NOT INFERRED. Asked to compare timestamps across twenty rows a small model
			// names the wrong one often enough to matter, so the derived answers are worked out
			// here and STATED as sentences the model only has to read back.
			var facts = new List<string>();
			var oldest = openRows.FirstOrDefault(r => r.Priority != HospitalLabPriority.Stat)
				?? openRows.FirstOrDefault();
			if (oldest != null)
				facts.Add(isAr
					? $"أقدم طلب مفتوح: {oldest.PatientName} — {oldest.Name} ({oldest.AccessionNo}) منذ {PageSay.Wait(Mins(oldest.OrderedAt, now)).Ar}، حالته {Stage(oldest.Status).Ar}."
					: $"Oldest open order: {oldest.PatientNameEn} — {oldest.NameEn} ({oldest.AccessionNo}), {PageSay.Wait(Mins(oldest.OrderedAt, now)).En} ago, {Stage(oldest.Status).En}.");
			foreach (var st in HospitalLabStatus.All.Where(x => x != HospitalLabStatus.Verified))
			{
				int n = openRows.Count(r => r.Status == st);
				if (n > 0) facts.Add(isAr
					? $"في حالة «{Stage(st).Ar}»: {PageSay.Ar(n, PageSay.Orders)}."
					: $"{PageSay.En(n, "order is", "orders are")} {Stage(st).En}.");
			}
			int statN = openRows.Count(r => r.Priority == HospitalLabPriority.Stat);
			if (statN > 0) facts.Add(isAr
				? $"منها عاجل يتقدَّم على الباقي: {PageSay.Ar(statN, PageSay.Orders)}."
				: $"{statN} of them are stat and jump the queue.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = openRows.Count == 0
					? AskText.Of("لا توجد طلبات مفتوحة على المنضدة.", "No open orders on the bench.")
					: AskText.Of($"مفتوح في المختبر: {PageSay.Ar(openRows.Count, PageSay.Orders)}.",
						$"{PageSay.En(openRows.Count, "open order", "open orders")} in the lab."),
				People = openRows.Take(25).Select(r => Row(r, now, isAr)).ToList(),
			};
		}

		/// One worklist row as a person-shaped line: the patient leads it, because that is who the
		/// order belongs to, and the test, state and age follow — exactly the columns the screen draws.
		private static PagePerson Row(HospitalLabRow r, DateTime now, bool isAr) => new(
			Name: isAr ? r.PatientName : (string.IsNullOrWhiteSpace(r.PatientNameEn) ? r.PatientName : r.PatientNameEn),
			Detail: string.Join(" · ", new[]
			{
				r.AccessionNo,
				isAr ? r.Name : (string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn),
				isAr ? Stage(r.Status).Ar : Stage(r.Status).En,
				r.Priority == HospitalLabPriority.Stat ? (isAr ? "عاجل" : "Stat")
					: r.Priority == HospitalLabPriority.Urgent ? (isAr ? "مستعجل" : "Urgent") : null,
				r.CriticalOpen ? (isAr ? "نتيجة حرجة بلا تبليغ" : "critical, not acknowledged") : null,
				isAr ? $"منذ {PageSay.Wait(Mins(r.OrderedAt, now)).Ar}" : PageSay.Wait(Mins(r.OrderedAt, now)).En + " ago",
			}.Where(x => !string.IsNullOrWhiteSpace(x))),
			Photo: r.PatientPhoto ?? string.Empty,
			Initials: HospitalUi.Initials(r.PatientName),
			Url: "/Hospital/Lab/" + r.Id.ToString(CultureInfo.InvariantCulture));

		private static int Mins(DateTime fromUtc, DateTime nowUtc) =>
			Math.Max(0, (int)(nowUtc - DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).TotalMinutes);
	}
}
