using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE DENTAL INDICATORS SCREEN, read aloud (dental phase 3, commit 82fc994a).
	//
	//   · «مين الطبيب الأعلى إنتاجًا هذا الشهر؟» → the dentists by production, with procedures, patients,
	//     no-shows and acceptance.
	//   · «كم نسبة الغياب؟»                    → missed visits out of the visits that fell due, and by dentist.
	//   · «قد إيه الكراسي مشغولة؟»              → chair utilisation, overall and per chair.
	//   · «كم نسبة قبول الخطط؟» / «الاستدعاء»   → case acceptance (count and value), recall booked and overdue.
	//   · a period in the sentence («آخر 3 شهور», «هذه السنة») picks 90/180/365 days; else 30.
	//
	// EVERY FIGURE IS HospitalDentalKpiService's — this page decides none of them, it only picks which ones the
	// sentence asks for. FACTS, NOT ROWS (see RadiologyPage): the numbers pass through as written; the model
	// rephrasing a ranking is where figures go wrong.
	// =================================================================================================
	public sealed class DentalIndicatorsPage : IPageAi
	{
		public const string PageKey = "hospital.dental.kpis";

		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public DentalIndicatorsPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		/// The screen's own gate (HospitalController.DentalIndicators is `read`; the service asks it again).
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("مؤشرات الأسنان", "Dental indicators");

		private static readonly Screen Me = Screen.At("Hospital", "DentalIndicators");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.DentalKpis };

		/// Built by hand: HospitalDentalService (and the insurance service under it) is not registered in DI.
		private HospitalDentalKpiService Svc()
		{
			var insurance = ActivatorUtilities.CreateInstance<HospitalInsuranceService>(_sp);
			var dental = ActivatorUtilities.CreateInstance<HospitalDentalService>(_sp, insurance);
			return ActivatorUtilities.CreateInstance<HospitalDentalKpiService>(_sp, dental);
		}

		/// <summary>The period the sentence names, in the service's own steps (30/90/180/365). Exposed for the tests.</summary>
		public static int PeriodSaid(string? question)
		{
			var words = ArabicText.Words(question);
			var text = " " + string.Join(" ", words) + " ";
			bool Has(params string[] ws) => ws.Any(w => text.Contains(" " + w + " ", StringComparison.Ordinal));
			if (Has("سنه", "السنه", "سنوي", "العام", "عام", "year", "yearly", "annual", "12") && !Has("نص", "نصف", "half")) return 365;
			if (Has("نص", "نصف", "النص", "النصف", "half", "6", "٦", "سته", "ست")) return 180;
			if (Has("ربع", "الربع", "quarter", "3", "٣", "تلات", "ثلاث", "ثلاثه", "تلت", "90")) return 90;
			return 30;
		}

		/// What the sentence asks about. Exposed for the tests.
		public enum Topic { Summary, Dentists, NoShow, Chairs, Acceptance, Recall, Money, Branches }

		public static Topic TopicOf(string? question)
		{
			var w = ArabicText.Words(question);
			bool Any(Func<string, bool> f) => w.Any(f);
			bool C(string x, string s) => x.Contains(s, StringComparison.Ordinal);
			// dental phase 3i: a branch word wins — «أي فرع فيه غياب أكثر» ranks BRANCHES by no-show.
			if (Any(x => C(x, "فرع") || C(x, "فروع") || x.StartsWith("branch", StringComparison.Ordinal))) return Topic.Branches;
			if (Any(x => C(x, "غياب") || C(x, "تغيب") || C(x, "غاب") || x is "noshow" or "no-show" or "noshows" or "missed" || C(x, "يحضر") || C(x, "حضور")) || (Any(x => x == "no") && Any(x => x is "show" or "shows")))
				return Topic.NoShow;
			if (Any(x => C(x, "كرسي") || C(x, "كراسي") || C(x, "انشغال") || C(x, "اشغال") || C(x, "استغلال") || x.StartsWith("chair", StringComparison.Ordinal) || x.StartsWith("utili", StringComparison.Ordinal) || x is "busy"))
				return Topic.Chairs;
			if (Any(x => C(x, "استدعاء") || C(x, "الاستدعاء") || x.StartsWith("recall", StringComparison.Ordinal) || C(x, "وقائي") || x is "preventive"))
				return Topic.Recall;
			if (Any(x => C(x, "قبول") || C(x, "قبلوا") || C(x, "رفضوا") || x.StartsWith("accept", StringComparison.Ordinal) || x is "declined"))
				return Topic.Acceptance;
			if (Any(x => C(x, "طبيب") || C(x, "اطباء") || C(x, "دكتور") || C(x, "دكاتره") || x.StartsWith("dentist", StringComparison.Ordinal) || x.StartsWith("doctor", StringComparison.Ordinal)))
				return Topic.Dentists;
			if (Any(x => C(x, "انتاج") || C(x, "دخل") || C(x, "تحصيل") || C(x, "محصل") || C(x, "فوتر") || x.StartsWith("produc", StringComparison.Ordinal) || x.StartsWith("revenue", StringComparison.Ordinal) || x.StartsWith("collect", StringComparison.Ordinal)))
				return Topic.Money;
			return Topic.Summary;
		}

		private static readonly PageSay.ArNoun Procs = new("لا إجراءات", "إجراء واحد", "إجراءان", "إجراءات", "إجراءً");
		private static readonly PageSay.ArNoun Chairs = new("لا كراسي", "كرسي واحد", "كرسيان", "كراسٍ", "كرسيًا");
		private static readonly PageSay.ArNoun HoursN = new("أقل من ساعة", "ساعة واحدة", "ساعتان", "ساعات", "ساعة");
		private static string A(int n, PageSay.ArNoun w) => PageSay.Ar(n, w);

		private static string P(int? p) => p == null ? "—" : p.Value.ToString(CultureInfo.InvariantCulture) + "%";
		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		private static AskText Period(int days) => days switch
		{
			90 => AskText.Of("آخر 90 يومًا", "the last 90 days"),
			180 => AskText.Of("آخر 180 يومًا", "the last 180 days"),
			365 => AskText.Of("آخر سنة", "the last year"),
			_ => AskText.Of("آخر 30 يومًا", "the last 30 days"),
		};

		private async Task<(HospitalDentalKpis? K, Func<decimal, string> M)> LoadAsync(CrossBuy.Models.Platform.BusinessContext ctx, int days, CancellationToken ct)
		{
			var k = await Svc().KpisAsync(ctx, days, DateTime.UtcNow, DateTime.Now, ct);
			var cur = await _sp.GetRequiredService<HospitalFacilityService>().CurrencyAsync(ctx, ct);
			// Isolated left-to-right: «386.000 KWD» beside an Arabic count otherwise reorders on screen.
			return (k, v => "\u2066" + (cur == null ? v.ToString("N2", CultureInfo.InvariantCulture) : cur.Format(v) + " " + cur.Code) + "\u2069");
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null)
				return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var (k, M) = await LoadAsync(ctx, 30, ct);
			if (k == null)
				return PageReport.Refuse(AskRefusal.NotPermitted, AskText.Of("مؤشرات الأسنان تحتاج صلاحية القراءة في المستشفى.", "Dental indicators need the hospital read permission."));

			var findings = new List<PageFinding>();
			if (k.NoShowPct is > 15)
				findings.Add(new PageFinding(AskText.Of($"نسبة الغياب {P(k.NoShowPct)}: {N(k.NoShows)} من {N(k.Due)} زيارة مستحقة.", $"No-show is {P(k.NoShowPct)}: {N(k.NoShows)} of {N(k.Due)} visits due.")));
			if (k.RecallOverdue > 0)
				findings.Add(new PageFinding(AskText.Of($"استدعاءات متأخرة بلا حجز: {N(k.RecallOverdue)}.", $"{N(k.RecallOverdue)} recalls are overdue with no booking.")));
			if (k.UtilisationPct is < 50)
				findings.Add(new PageFinding(AskText.Of($"انشغال الكراسي {P(k.UtilisationPct)} فقط.", $"Chair utilisation is only {P(k.UtilisationPct)}.")));
			if (findings.Count == 0)
				findings.Add(new PageFinding(AskText.Of("لا مؤشر خارج الحدود في آخر 30 يومًا.", "No indicator is out of bounds in the last 30 days."), false));

			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					// a missing figure is SAID, never a «—» inside a sentence (the tiles below keep their «—»).
					$"آخر 30 يومًا: إنتاج {M(k.Production)}، وعدد الإجراءات {N(k.Procedures)}، "
						+ (k.NoShowPct == null ? "ولا بيانات غياب بعد" : $"والغياب {P(k.NoShowPct)}") + "، "
						+ (k.UtilisationPct == null ? "ولا حجوزات على الكراسي." : $"وانشغال الكراسي {P(k.UtilisationPct)}."),
					$"Last 30 days: {M(k.Production)} produced from {N(k.Procedures)} procedures, "
						+ (k.NoShowPct == null ? "no no-show data yet" : $"no-show {P(k.NoShowPct)}") + ", "
						+ (k.UtilisationPct == null ? "and no chair bookings." : $"chair utilisation {P(k.UtilisationPct)}.")),
				Figures = new List<PageFigure>
				{
					new("production", AskText.Of("الإنتاج", "Production"), M(k.Production)),
					new("collected", AskText.Of("المدفوع للخطط", "Paid toward plans"), M(k.Collected)),
					new("utilisation", AskText.Of("انشغال الكراسي", "Chair utilisation"), P(k.UtilisationPct), k.UtilisationPct is < 50),
					new("noShow", AskText.Of("الغياب", "No-show"), P(k.NoShowPct), k.NoShowPct is > 15),
					new("acceptance", AskText.Of("قبول الخطط", "Case acceptance"), P(k.AcceptancePct)),
					new("recallOverdue", AskText.Of("استدعاء متأخر", "Recall overdue"), N(k.RecallOverdue), k.RecallOverdue > 0),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "HospitalDentalPlanLines", "HospitalAppointments", "HospitalDentalRecalls", "HospitalDeposits", "HospitalDentalPlanPhases" },
					Authority = EntityRegistry.ScopeHospital + ":" + HospitalActions.Read,
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			bool ar = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			int days = PeriodSaid(question);
			var (k, M) = await LoadAsync(ctx, days, ct);
			if (k == null) return null;
			var per = Period(days);
			string Dn(HospitalDentistKpi d) => string.IsNullOrWhiteSpace(d.Name) && string.IsNullOrWhiteSpace(d.NameEn)
				? (ar ? "بلا طبيب محدد" : "no dentist set")
				: ar ? d.Name : DisplayName.Or(d.NameEn, d.Name);
			string Ch(HospitalChairKpi c) => ar ? c.Name : DisplayName.Or(c.NameEn, c.Name);

			switch (TopicOf(question))
			{
				case Topic.Dentists:
				{
					// A dentist with nothing in the period says nothing; work with no dentist on it is named as such.
					var ds = k.Dentists.Where(d => d.Procedures > 0 || d.Visits > 0 || d.Accepted + d.Declined > 0).OrderByDescending(d => d.Production).ToList();
					if (ds.Count == 0 || ds[0].Production == 0 && ds[0].Procedures == 0)
						return Say(AskText.Of($"لا عمل منجز لأي طبيب في {per.Ar}.", $"No dentist completed work in {per.En}."));
					var top = ds[0];
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"الأعلى إنتاجًا في {per.Ar}: {Dn(top)} بـ{M(top.Production)}، وعدد الإجراءات {N(top.Procedures)}، وعدد المرضى {N(top.Patients)}.",
							$"Top producer in {per.En}: {Dn(top)} with {M(top.Production)} from {N(top.Procedures)} procedures for {N(top.Patients)} patients."),
						Facts = ds.Take(15).Select(d => ar
							? $"• {Dn(d)} — {M(d.Production)} — {A(d.Procedures, Procs)} — المرضى {N(d.Patients)} — الغياب {P(d.NoShowPct)} — القبول {P(d.AcceptancePct)}"
							: $"• {Dn(d)} — {M(d.Production)} — {N(d.Procedures)} procedures — {N(d.Patients)} patients — no-show {P(d.NoShowPct)} — acceptance {P(d.AcceptancePct)}").ToList(),
						Notes = Defined(ar, "الإنتاج: أتعاب الأعمال المنجزة في الفترة بعد خصم الخطة، منسوبة لطبيب العمل وإلا لطبيب الخطة.", "Production: the fees of work completed in the period after any plan discount, credited to the line's dentist, else the plan's."),
					};
				}
				case Topic.NoShow:
					if (k.Due == 0)
						return Say(AskText.Of($"لا زيارات مستحقة في {per.Ar}، فلا نسبة غياب بعد.", $"No visits fell due in {per.En}, so there is no no-show rate yet."));
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"نسبة الغياب في {per.Ar}: {P(k.NoShowPct)} — {N(k.NoShows)} من {N(k.Due)} زيارة مستحقة.",
							$"No-show in {per.En}: {P(k.NoShowPct)} — {N(k.NoShows)} of {N(k.Due)} visits due."),
						Facts = k.Dentists.Where(d => d.Visits > 0).OrderByDescending(d => d.NoShowPct ?? -1).Take(15).Select(d => ar
							? $"• {Dn(d)} — {N(d.NoShows)} من {N(d.Visits)} — {P(d.NoShowPct)}"
							: $"• {Dn(d)} — {N(d.NoShows)} of {N(d.Visits)} — {P(d.NoShowPct)}").ToList(),
						Notes = Defined(ar, "الزيارة المستحقة: حضر المريض أو دخل الكرسي أو انتهت أو غاب؛ الحجز المنتظر لا يُحسب.", "A visit due: the patient came, was in the chair, was done or missed it; a booking still waiting is not counted."),
					};
				case Topic.Chairs:
					// no working day to measure against: the hospital tab's wording (62f51e46), never «خلال 0 أيام»
					if (k.UtilisationPct == null || k.OpenDays == 0)
						return Say(AskText.Of($"لم يُحجز أي كرسي في {per.Ar}، فلا يوجد يوم عمل يُقاس عليه. الكراسي النشطة: {A(k.Chairs, Chairs)}.",
							$"No chair was booked in {per.En}, so there is no working day to measure against. Active chairs: {N(k.Chairs)}."));
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"انشغال الكراسي في {per.Ar}: {P(k.UtilisationPct)} — محجوز {A(k.BookedMinutes / 60, HoursN)} على {A(k.Chairs, Chairs)} في {A(k.OpenDays, PageSay.Days)} عمل.",
							$"Chair utilisation in {per.En}: {P(k.UtilisationPct)} — {N(k.BookedMinutes / 60)} hours booked on {N(k.Chairs)} chairs over {N(k.OpenDays)} working days."),
						Facts = k.ChairRows.OrderByDescending(c => c.UtilisationPct ?? -1).Take(15).Select(c => ar
							? $"• {c.Name} — {P(c.UtilisationPct)} — {A(c.Visits, PageSay.Visits)} — غياب {N(c.NoShows)} — إنتاج {M(c.Production)}"
							: $"• {Ch(c)} — {P(c.UtilisationPct)} — {N(c.Visits)} visits — {N(c.NoShows)} no-shows — {M(c.Production)} produced").ToList(),
						Notes = Defined(ar, "الانشغال: الدقائق المحجوزة (بلا الغياب والإلغاء) من 8 ساعات لكل كرسي في كل يوم حُجز فيه أحد.", "Utilisation: minutes booked (no-shows and cancellations excluded) over 8 hours a chair on each day anyone was booked."),
					};
				case Topic.Acceptance:
					if (k.AcceptancePct == null)
						return Say(AskText.Of($"لا خطط علاج قُبلت أو رُفضت في {per.Ar}، فلا نسبة قبول بعد.", $"No treatment plan was accepted or declined in {per.En}, so there is no acceptance rate yet."));
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"قبول الخطط في {per.Ar}: {P(k.AcceptancePct)} بالعدد ({N(k.Accepted)} قُبلت و{N(k.Declined)} رُفضت)، و{P(k.AcceptedValuePct)} بالقيمة ({M(k.AcceptedValue)} من {M(k.ProposedValue)}).",
							$"Case acceptance in {per.En}: {P(k.AcceptancePct)} by count ({N(k.Accepted)} accepted, {N(k.Declined)} declined), {P(k.AcceptedValuePct)} by value ({M(k.AcceptedValue)} of {M(k.ProposedValue)})."),
						Facts = k.Dentists.Where(d => d.Accepted + d.Declined > 0).OrderByDescending(d => d.AcceptancePct ?? -1).Take(15).Select(d => ar
							? $"• {Dn(d)} — {P(d.AcceptancePct)} ({N(d.Accepted)} من {N(d.Accepted + d.Declined)})"
							: $"• {Dn(d)} — {P(d.AcceptancePct)} ({N(d.Accepted)} of {N(d.Accepted + d.Declined)})").ToList(),
					};
				case Topic.Recall:
					if (k.RecallBookedPct == null)
						return Say(AskText.Of($"لا استدعاءات مستحقة خلال شهر، والمتأخر بلا حجز {N(k.RecallOverdue)}. زيارات وقائية منجزة في {per.Ar}: {N(k.PreventiveDone)}.",
							$"No recalls fall due within a month; {N(k.RecallOverdue)} are overdue with no booking. Preventive visits done in {per.En}: {N(k.PreventiveDone)}."));
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"الاستدعاء: {P(k.RecallBookedPct)} من الاستدعاءات المستحقة خلال شهر لها حجز، والمتأخر بلا حجز {N(k.RecallOverdue)}. زيارات وقائية منجزة في {per.Ar}: {N(k.PreventiveDone)}.",
							$"Recall: {P(k.RecallBookedPct)} of the recalls due within a month are booked, and {N(k.RecallOverdue)} are overdue with no booking. Preventive visits done in {per.En}: {N(k.PreventiveDone)}."),
						Notes = Defined(ar, "رسائل الاستدعاء تُرسل من «الاستدعاء والتعقيم».", "Recall messages are sent from “Recall & sterilisation”."),
					};
				case Topic.Money:
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"في {per.Ar}: إنتاج {M(k.Production)}، وعدد الإجراءات {N(k.Procedures)}، وعدد المرضى {N(k.Patients)}؛ فُوتر منه {M(k.Billed)}، والخصومات {M(k.DiscountGiven)}، والمدفوع للخطط {M(k.Collected)}.",
							$"In {per.En}: {M(k.Production)} produced from {N(k.Procedures)} procedures for {N(k.Patients)} patients; {M(k.Billed)} of it billed, {M(k.DiscountGiven)} given in discounts, {M(k.Collected)} paid toward plans."),
						Notes = Defined(ar, "المدفوع للخطط: الدفعات المقدمة والأقساط على خطط الأسنان ناقص المرتجع.", "Paid toward plans: deposits and instalments against dental plans, less refunds."),
					};
				case Topic.Branches:
					return await BranchesAsync(ctx, k, question, ar, per, M, ct);
				default:
					return null;
			}
		}

		// ---------------------------------------------------------------------------------------------
		// BY BRANCH (dental phase 3i, commit fd1242ae) — HospitalDentalKpis.Branches, and the chairs a branch holds.
		// ---------------------------------------------------------------------------------------------

		/// What a branch ranking is sorted by. Exposed for the tests.
		public enum BranchSort { Busy, Missed, Production }

		public static BranchSort BranchSortOf(string? question)
		{
			var w = ArabicText.Words(question);
			bool C(string x, string s) => x.Contains(s, StringComparison.Ordinal);
			if (w.Any(x => C(x, "غياب") || C(x, "غاب") || C(x, "تغيب") || x is "missed" or "noshow" or "no-show" || C(x, "يحضر"))) return BranchSort.Missed;
			if (w.Any(x => C(x, "انتاج") || C(x, "دخل") || C(x, "ايراد") || x.StartsWith("produc", StringComparison.Ordinal) || x.StartsWith("revenue", StringComparison.Ordinal))) return BranchSort.Production;
			return BranchSort.Busy;
		}

		/// Does the sentence ask for the chairs a branch holds (rather than a ranking)? Exposed for the tests.
		public static bool AsksChairsIn(string? question)
		{
			var w = ArabicText.Words(question);
			bool rank = w.Any(x => x.Contains("انشغال", StringComparison.Ordinal) || x.Contains("مشغول", StringComparison.Ordinal) || x is "busiest" or "busy" or "utilisation" or "utilization");
			return !rank && w.Any(x => x.Contains("كرسي", StringComparison.Ordinal) || x.Contains("كراسي", StringComparison.Ordinal) || x.StartsWith("chair", StringComparison.Ordinal));
		}

		/// The branch the sentence names: every word of three letters or more of either name, «ال» and a joined «ب/ل/في» off. Exposed for the tests.
		public static HospitalBranchOption? BranchNamed(string? question, IReadOnlyList<HospitalBranchOption> branches)
		{
			static string Bare(string w) => w.Length > 4 && w.StartsWith("ال", StringComparison.Ordinal) ? w[2..] : w;
			var said = ArabicText.Words(question).SelectMany(w => new[] { Bare(w), w.Length > 3 && (w[0] == 'ب' || w[0] == 'ل') ? Bare(w[1..]) : "" }).Where(w => w.Length > 0).ToHashSet();
			var generic = new HashSet<string> { "فرع", "branch", "clinic", "عياده", "main", "رئيسي" };
			int Hits(HospitalBranchOption b) => ArabicText.Words(b.Name).Concat(ArabicText.Words(b.NameEn)).Select(Bare).Where(w => w.Length >= 3 && !generic.Contains(w)).Distinct().Count(said.Contains);
			var scored = branches.Select(b => (b, n: Hits(b))).Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return null;
			int best = scored.Max(x => x.n);
			var top = scored.Where(x => x.n == best).ToList();
			return top.Count == 1 ? top[0].b : null;
		}

		/// Does the sentence put a name after the word «فرع» / "branch" (one we may not know)? Exposed for the tests.
		public static bool NamesSomeBranch(string? question)
		{
			var w = ArabicText.Words(question).ToList();
			int i = w.FindIndex(x => x.Contains("فرع", StringComparison.Ordinal) || x == "branch");
			var notAName = new HashSet<string> { "اكثر", "الاكثر", "اقل", "فيه", "عنده", "لديه", "has", "with", "most", "least", "the" };
			return i >= 0 && i + 1 < w.Count && w[i + 1].Length >= 3 && !notAName.Contains(w[i + 1]);
		}

		private async Task<PageAnswer> BranchesAsync(CrossBuy.Models.Platform.BusinessContext ctx, HospitalDentalKpis k, string question, bool ar, AskText per, Func<decimal, string> M, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var options = await HospitalDentalBranchRules.OptionsAsync(db, ctx.CompanyId, ct);
			var chairs = await db.Set<CrossBuy.Models.Context.Hospital.HospitalDentalChair>().AsNoTracking()
				.Where(c => c.CompanyId == ctx.CompanyId && c.IsActive).OrderBy(c => c.SortOrder).Select(c => new { c.Name, c.NameEn, c.BranchId }).ToListAsync(ct);
			string Bn(int? id) => options.FirstOrDefault(o => o.Id == id) is { } o ? (ar ? o.Name : o.NameEn) : (ar ? "المنشأة كلها" : "the whole facility");
			if (!chairs.Any(c => c.BranchId != null))
				return Say(AskText.Of("لا كرسي أسنان مربوط بفرع بعد، فكل الكراسي للمنشأة كلها. يُحدَّد فرع الكرسي من نافذة «الكراسي» في جدول الكراسي.",
					"No dental chair has a branch yet, so every chair belongs to the whole facility. A chair's branch is set in the Chairs window of the chair schedule."));

			var named = BranchNamed(question, options);
			if (named != null && AsksChairsIn(question))
			{
				var inIt = chairs.Where(c => c.BranchId == named.Id).ToList();
				var shared = chairs.Where(c => c.BranchId == null).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"في فرع {named.Name}: {A(inIt.Count, Chairs)}" + (shared.Count > 0 ? $"، ويظهر فيه أيضًا {A(shared.Count, Chairs)} للمنشأة كلها." : "."),
						$"Branch {named.NameEn} has {N(inIt.Count)} chairs" + (shared.Count > 0 ? $", and {N(shared.Count)} facility-wide chairs show there too." : ".")),
					Facts = inIt.Select(c => "• " + (ar ? c.Name : DisplayName.Or(c.NameEn, c.Name)))
						.Concat(shared.Select(c => "• " + (ar ? c.Name : DisplayName.Or(c.NameEn, c.Name)) + (ar ? " (للمنشأة كلها)" : " (facility-wide)"))).ToList(),
				};
			}

			if (named == null && AsksChairsIn(question))
			{
				// a chairs question that names no branch we know: say so, and show where every chair is.
				bool saidOne = NamesSomeBranch(question);
				var groups = chairs.GroupBy(c => c.BranchId).OrderBy(g => g.Key == null).ToList();
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						(saidOne ? "لم أجد فرعًا بهذا الاسم. " : "") + $"الكراسي النشطة {A(chairs.Count, Chairs)}، موزعة هكذا:",
						(saidOne ? "I found no branch by that name. " : "") + $"There are {N(chairs.Count)} active chairs, spread like this:"),
					Facts = groups.Select(g => $"• {Bn(g.Key)}: " + string.Join(ar ? "، " : ", ", g.Select(c => ar ? c.Name : DisplayName.Or(c.NameEn, c.Name)))).ToList(),
				};
			}

			var sort = BranchSortOf(question);
			var rows = (sort switch
			{
				BranchSort.Missed => k.Branches.OrderByDescending(b => b.NoShowPct ?? -1).ThenByDescending(b => b.NoShows),
				BranchSort.Production => k.Branches.OrderByDescending(b => b.Production),
				_ => k.Branches.OrderByDescending(b => b.UtilisationPct ?? -1).ThenByDescending(b => b.BookedMinutes),
			}).ToList();
			if (rows.Count == 0)
				return Say(AskText.Of($"لا زيارات في أي فرع في {per.Ar}.", $"No visits in any branch in {per.En}."));
			if (sort == BranchSort.Busy && rows.All(b => b.UtilisationPct == null && b.BookedMinutes == 0))
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"لا حجوزات على كراسي الأسنان في {per.Ar}، فلا فرع أكثر انشغالًا من غيره.",
						$"No dental chair bookings in {per.En}, so no branch is busier than another."),
					Facts = rows.Select(b => b.BranchId == null ? Bn(null) : (ar ? b.Name : DisplayName.Or(b.NameEn, b.Name)))
						.Zip(rows, (n, b) => ar ? $"• {n} — {A(b.Chairs, Chairs)}" : $"• {n} — {N(b.Chairs)} chairs").ToList(),
				};
			var top = rows[0];
			string TopName = top.BranchId == null ? Bn(null) : (ar ? top.Name : DisplayName.Or(top.NameEn, top.Name));
			string NameOf(HospitalBranchKpi b) => b.BranchId == null ? Bn(null) : (ar ? b.Name : DisplayName.Or(b.NameEn, b.Name));
			var spoken = sort switch
			{
				BranchSort.Missed => AskText.Of($"الأكثر غيابًا في {per.Ar}: {TopName} بنسبة {P(top.NoShowPct)} ({N(top.NoShows)} زيارة فائتة).",
					$"Most missed visits in {per.En}: {TopName}, {P(top.NoShowPct)} ({N(top.NoShows)} missed)."),
				BranchSort.Production => AskText.Of($"الأعلى إنتاجًا في {per.Ar}: {TopName} بـ{M(top.Production)}.", $"Highest production in {per.En}: {TopName}, {M(top.Production)}."),
				_ => AskText.Of($"الأكثر انشغالًا في {per.Ar}: {TopName} بانشغال {P(top.UtilisationPct)} على {A(top.Chairs, Chairs)}.",
					$"Busiest in {per.En}: {TopName}, {P(top.UtilisationPct)} utilisation on {N(top.Chairs)} chairs."),
			};
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = rows.Take(15).Select(b => ar
					? $"• {NameOf(b)} — {A(b.Chairs, Chairs)} — انشغال {P(b.UtilisationPct)} — {A(b.Visits, PageSay.Visits)} — غياب {P(b.NoShowPct)} — إنتاج {M(b.Production)}"
					: $"• {NameOf(b)} — {N(b.Chairs)} chairs — {P(b.UtilisationPct)} utilisation — {N(b.Visits)} visits — {P(b.NoShowPct)} no-show — {M(b.Production)} produced").ToList(),
				Notes = Defined(ar, "الزيارة تبقى في فرع الكرسي الذي حُجزت عليه حتى لو نُقل الكرسي لاحقًا. الكراسي بلا فرع تُحسب للمنشأة كلها.",
					"A visit stays in the branch of the chair it was booked on, even if the chair moves later. Chairs with no branch count for the whole facility."),
			};
		}

		private static PageAnswer Say(AskText t) => new() { Answered = true, Spoken = t };
		private static AskText Defined(bool _, string ar, string en) => AskText.Of(ar, en);
	}
}
