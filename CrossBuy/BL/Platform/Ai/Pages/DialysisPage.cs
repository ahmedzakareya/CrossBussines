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
	// THE DIALYSIS UNIT — a board where the patients are the SAME ONES every week, which changes
	// what a useful answer looks like.
	//
	// EVERY OTHER QUEUE IN THIS HOSPITAL IS STRANGERS. Dialysis is a standing list: the same people,
	// the same shifts, three times a week, for years. So the question is almost never "who is here"
	// — the unit knows — it is "who has NOT come", and that is a question the screen answers badly
	// because an absent patient is a row that is simply not there.
	//
	// A MISSED SESSION IS THE HEADLINE, AND IT IS A CLINICAL FACT, not an administrative one: a
	// patient who misses dialysis gets sicker on a schedule. So the page leads with who is due and
	// has not started, and with who has missed before — the unit's own `Missed30` count, which is
	// the number that says "this is becoming a pattern" rather than "somebody was late today".
	//
	// THE SESSION'S WARNINGS ARE THE UNIT'S, NOT MINE. HospitalDialysisOutcome carries computed
	// warnings — a fluid removal rate too fast, a blood pressure that fell too far. They are
	// repeated here verbatim and never re-derived: a second opinion on a clinical threshold is the
	// last thing this layer should be offering.
	// =================================================================================================
	public sealed class DialysisPage : IPageAi
	{
		public const string PageKey = "hospital.dialysis";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DialysisPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("الغسيل الكلوي", "Dialysis");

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
		private static readonly Screen Me = Screen.At("Hospital", "Dialysis");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// What this screen is about, so a question that names no screen reaches the right one.
		/// The same concepts AnswerAsync tests below - declared once, read by both.
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DialysisBoard, AskVocabulary.DialysisMissed };

		internal static HospitalDialysisService Svc(IServiceProvider sp)
			=> ActivatorUtilities.CreateInstance<HospitalDialysisService>(sp);

		/// The row's state in the unit's words. `State` is a computed string on the board row, so
		/// the few values it takes are translated rather than reasoned about.
		internal static AskText StateText(string s) => s switch
		{
			"Due" => AskText.Of("مستحق ولم يبدأ", "due, not started"),
			"Running" => AskText.Of("على الجهاز الآن", "on the machine now"),
			"Done" => AskText.Of("انتهت جلسته", "finished"),
			"Missed" => AskText.Of("لم يحضر", "missed"),
			_ => AskText.Of(s, s),
		};

		internal static string NameEn(HospitalDialysisBoardRow r) =>
			string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany,
					AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));

			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var now = DateTime.UtcNow;
			var (board, ready) = await Svc(_sp).BoardAsync(ctx, null, null, null, null, 1, 200, now, ct);
			if (!ready)
				return PageReport.Refuse(AskRefusal.NotUnderstood, AskText.Of(
					"وحدة الغسيل الكلوي غير مثبَّتة على قاعدة البيانات هذه.",
					"The dialysis module is not installed on this database."));

			static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

			var figures = new List<PageFigure>
			{
				new("total", AskText.Of("جلسات اليوم", "Sessions today"), N(board.Total)),
				new("due", AskText.Of("مستحقة ولم تبدأ", "Due, not started"), N(board.Due), board.Due > 0),
				new("running", AskText.Of("على الأجهزة الآن", "On the machines now"), N(board.Running)),
				new("done", AskText.Of("انتهت", "Finished"), N(board.Done)),
				new("missed", AskText.Of("لم يحضروا", "Missed"), N(board.Missed), board.Missed > 0),
				new("warned", AskText.Of("جلسات عليها تنبيه", "Sessions with a warning"), N(board.Warned), board.Warned > 0),
			};

			var findings = new List<PageFinding>();
			// MISSED LEADS — see the file header.
			var missed = board.Rows.Where(r => r.State == "Missed").ToList();
			foreach (var r in missed.Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"غياب: {r.Name}"
						+ (string.IsNullOrWhiteSpace(r.Session?.MissedReason) ? " — بلا سبب مسجَّل." : $" — {r.Session!.MissedReason}."),
					$"Missed: {NameEn(r)}"
						+ (string.IsNullOrWhiteSpace(r.Session?.MissedReason) ? " — no reason recorded." : $" — {r.Session!.MissedReason}."))));
			// THE WARNINGS, REPEATED VERBATIM. They are the unit's own thresholds.
			foreach (var r in board.Rows.Where(r => r.Outcome is { Warnings.Count: > 0 }).Take(3))
				findings.Add(new PageFinding(AskText.Of(
					$"تنبيه على جلسة {r.Name}: {string.Join("، ", r.Outcome!.Warnings)}.",
					$"Warning on {NameEn(r)}'s session: {string.Join(", ", r.Outcome!.Warnings)}.")));
			if (board.Due > 0)
				findings.Add(new PageFinding(AskText.Of(
					$"مستحقة ولم تبدأ بعد: {PageSay.Ar(board.Due, Sessions)}.",
					$"Due and not started: {PageSay.En(board.Due, "session", "sessions")}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of(
					"الوحدة ماشية: لا غياب اليوم ولا تنبيه على جلسة.",
					"The unit is running: nobody missed today and no session carries a warning."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"اليوم {PageSay.Ar(board.Total, Sessions)}: {board.Done} انتهت، و{board.Running} على الأجهزة،"
						+ (board.Missed > 0 ? $" و{PageSay.Ar(board.Missed, Patients)} لم يحضروا." : " ولا غياب."),
					$"{PageSay.En(board.Total, "session", "sessions")} today: {board.Done} finished, {board.Running} on the machines,"
						+ (board.Missed > 0 ? $" {board.Missed} missed." : " nobody missed.")),
				Figures = figures,
				Findings = findings,
				AtUtc = now,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDialysisPlans", "HospitalDialysisSessions", "HospitalDialysisObservations" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var said = ArabicLexicon.Said(question);
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool isAr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			if (AskVocabulary.Of(AskVocabulary.NeedsAttention).Any(p => ArabicLexicon.Weigh(said, p) > 0))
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

			bool asksBoard = AskVocabulary.Of(AskVocabulary.DialysisBoard).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			bool asksMissed = AskVocabulary.Of(AskVocabulary.DialysisMissed).Any(p => ArabicLexicon.Weigh(said, p) > 0);
			if (!asksBoard && !asksMissed) return null;

			var now = DateTime.UtcNow;
			var (board, ready) = await Svc(_sp).BoardAsync(ctx, null, null, null, null, 1, 200, now, ct);
			if (!ready) return null;

			var rows = asksMissed && !asksBoard
				? board.Rows.Where(r => r.State == "Missed").ToList()
				: board.Rows.ToList();

			var people = rows
				.OrderBy(r => r.State == "Missed" ? 0 : r.State == "Due" ? 1 : r.State == "Running" ? 2 : 3)
				.ThenBy(r => r.Plan.Shift)
				.Take(30)
				.Select(r => new PagePerson(
					Name: isAr ? r.Name : NameEn(r),
					Detail: string.Join(" · ", new[]
					{
						r.Mrn,
						isAr ? StateText(r.State).Ar : StateText(r.State).En,
						isAr ? $"الوردية {r.Plan.Shift}" : $"shift {r.Plan.Shift}",
						r.MinutesOn is int m ? (isAr ? $"على الجهاز {PageSay.Wait(m).Ar}" : $"on for {PageSay.Wait(m).En}") : null,
						r.State == "Missed" && !string.IsNullOrWhiteSpace(r.Session?.MissedReason) ? r.Session!.MissedReason : null,
						r.Outcome is { Warnings.Count: > 0 }
							? (isAr ? "تنبيه: " + string.Join("، ", r.Outcome.Warnings) : "warning: " + string.Join(", ", r.Outcome.Warnings))
							: null,
					}.Where(x => !string.IsNullOrWhiteSpace(x))),
					Photo: r.Photo ?? string.Empty,
					Initials: HospitalUi.Initials(r.Name),
					Url: "/Hospital/DialysisPatient/" + r.Plan.PatientId.ToString(CultureInfo.InvariantCulture)))
				.ToList();

			var facts = new List<string>();
			if (board.Missed > 0)
				facts.Add(isAr ? $"لم يحضروا اليوم: {PageSay.Ar(board.Missed, Patients)}."
								: $"Missed today: {PageSay.En(board.Missed, "patient", "patients")}.");
			if (board.Due > 0)
				facts.Add(isAr ? $"مستحقة ولم تبدأ: {PageSay.Ar(board.Due, Sessions)}."
								: $"Due and not started: {PageSay.En(board.Due, "session", "sessions")}.");
			if (board.Warned > 0)
				facts.Add(isAr ? $"جلسات عليها تنبيه من الوحدة: {PageSay.Ar(board.Warned, Sessions)}."
								: $"Sessions carrying a unit warning: {PageSay.En(board.Warned, "session", "sessions")}.");

			return new PageAnswer
			{
				Answered = true,
				Facts = facts,
				Spoken = people.Count == 0
					? (asksMissed && !asksBoard
						? AskText.Of("لم يتغيّب أحد اليوم.", "Nobody missed today.")
						: AskText.Of("لا جلسات على لوح اليوم.", "No sessions on today's board."))
					: (asksMissed && !asksBoard
						? AskText.Of($"لم يحضروا: {PageSay.Ar(rows.Count, Patients)}.",
							$"Missed: {PageSay.En(rows.Count, "patient", "patients")}.")
						: AskText.Of($"على لوح اليوم {PageSay.Ar(rows.Count, Sessions)}.",
							$"{PageSay.En(rows.Count, "session", "sessions")} on today's board.")),
				Notes = AskText.Of(
					"التنبيهات على الجلسات تحسبها الوحدة بحدودها الخاصة — تُنقل كما هي ولا تُعاد حسابها هنا.",
					"Session warnings are computed by the unit against its own thresholds — repeated as they are, never recalculated here."),
				People = people,
			};
		}

		internal static readonly PageSay.ArNoun Sessions =
			new("لا جلسات", "جلسة واحدة", "جلستان", "جلسات", "جلسة");
		internal static readonly PageSay.ArNoun Patients = PageSay.Patients;
	}
}
