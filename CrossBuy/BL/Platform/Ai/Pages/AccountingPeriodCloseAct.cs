using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE FISCAL PERIODS SCREEN, read aloud — and closing a month, said instead of pressed.
	//
	//   · «اقفل الشهر المحاسبي»          → the oldest month that has ended and is not closed.
	//   · «اقفل شهر نوفمبر» / "close period 11" / «اقفل الشهر الماضي»
	//
	// Found by the agent evaluation set (fresh.none.gap-02): «اقفل الشهر المحاسبي» had no act, so it fell
	// on billing.close — a hospital bill — because «اقفل» is that act's verb. The honest fix was the act
	// the sentence asks for, not a word taken away from the bill.
	//
	// NOTHING HERE DECIDES WHETHER A MONTH MAY CLOSE. IAccountingPeriodControlService already does, for the
	// screen (AccountingController.SetPeriodStatus): authority (period-close — chief or accountant), the
	// company taken from the period's own fiscal year, readiness (blocking findings never close; warnings
	// close only when somebody says so, and that is recorded), and an audit row for every transition.
	// This act READS that service's readiness into the plan and CALLS that service on confirm.
	//
	// WARNINGS ARE SHOWN, NOT SWALLOWED. A month with warnings gets a plan that cannot run, listing them,
	// and a choice «أقفل رغم التحذيرات» — pressing it is the explicit override the service asks for, and
	// the service writes the overridden warnings into the period's history with the actor's name.
	// =================================================================================================
	public sealed class AccPeriodsPage : IPageAi
	{
		public const string PageKey = "acc.periods";
		private readonly IServiceProvider _sp;
		public AccPeriodsPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read` — the Periods screen carries no stronger gate to look at it.
		public string Action => "read";
		public AskText Title => AskText.Of("الفترات المالية", "Fiscal periods");
		private static Screen Me => Screen.At("Accounting", "Periods");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var rows = await _sp.GetRequiredService<IFiscalPeriodService>().ListAsync(scope.CompanyId);
			var today = DateTime.Today;
			var ended = rows.Where(r => r.EndDate.Date < today && r.Status != AccountingPeriodStatuses.Closed)
				.OrderBy(r => r.StartDate).ToList();
			var current = rows.FirstOrDefault(r => r.StartDate.Date <= today && r.EndDate.Date >= today);
			var lastClosed = rows.Where(r => r.Status == AccountingPeriodStatuses.Closed).OrderByDescending(r => r.EndDate).FirstOrDefault();

			string N(int v) => v.ToString(CultureInfo.InvariantCulture);
			return new PageReport
			{
				Answered = true,
				Spoken = rows.Count == 0
					? AskText.Of("لا توجد فترات مالية لهذه الشركة بعد.", "This company has no fiscal periods yet.")
					: ended.Count == 0
						? AskText.Of("كل الأشهر المنتهية مقفلة.", "Every month that has ended is closed.")
						: AskText.Of($"أشهر انتهت ولم تُقفل بعد: {N(ended.Count)}؛ أقدمها {AccPeriodCloseAction.Name(ended[0], true)}.",
							$"{N(ended.Count)} month(s) have ended and are not closed; the oldest is {AccPeriodCloseAction.Name(ended[0], false)}."),
				Figures = new List<PageFigure>
				{
					new("unclosed", AskText.Of("أشهر منتهية غير مقفلة", "Ended months not closed"), N(ended.Count)),
					new("current", AskText.Of("حالة الشهر الحالي", "This month's status"), current == null ? "—" : AccPeriodCloseAction.StatusText(current.Status, true)),
					new("lastClosed", AskText.Of("آخر شهر مقفل", "Last closed month"), lastClosed == null ? "—" : AccPeriodCloseAction.Name(lastClosed, true)),
				},
				Findings = ended.Take(5).Select(r => new PageFinding(AskText.Of(
					$"{AccPeriodCloseAction.Name(r, true)} — {AccPeriodCloseAction.StatusText(r.Status, true)}",
					$"{AccPeriodCloseAction.Name(r, false)} — {AccPeriodCloseAction.StatusText(r.Status, false)}"))).ToList(),
			};
		}
	}

	// «اقفل الشهر المحاسبي»
	public sealed class AccPeriodCloseAction : IPageAction
	{
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public AccPeriodCloseAction(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => AccPeriodsPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => new[] { AccJournalsPage.PageKey };
		public string Module => EntityRegistry.ScopeAccounting;
		/// The authority SetPeriodStatus asks for a close: period-close (chief accountant or accountant).
		public string Action => AccountingActions.PeriodClose;
		public string Key => "acc.period.close";
		/// A closed month is re-opened by the chief accountant, with a reason the period history keeps.
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("إقفال شهر محاسبي", "Close an accounting month");
		public AskText Example => AskText.Of("اقفل الشهر المحاسبي", "Close the accounting month");

		/// <summary>EVERY PHRASE NAMES THE PERIOD — «الشهر», «الفترة», "month", "period".</summary>
		/// <remarks>«اقفل» alone is a hospital bill (billing.close), a shift, a till. Only the verb WITH the
		/// period is this act.</remarks>
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"اقفل الشهر", "اقفال الشهر", "قفل الشهر", "سكر الشهر", "اغلق الشهر", "اغلاق الشهر",
			"اقفل الفتره", "اقفال الفتره", "اغلق الفتره", "اغلاق الفتره", "اقفل شهر", "اغلق شهر",
			"اقفال الفتره الماليه", "اقفال نهايه الشهر",
			"close the month", "close month", "month end close", "close the period", "close period", "period close",
		};

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("من القائمة: المحاسبة ← «الفترات المالية».", "From the menu: Accounting → “Fiscal periods”."),
			AskText.Of("راجع جاهزية الشهر: القيود غير المتوازنة تمنع الإقفال، والتحذيرات تحتاج تأكيدًا صريحًا.",
				"Check the month's readiness: unbalanced journals stop the close, warnings need an explicit override."),
			AskText.Of("اضغط «إقفال» أمام الشهر. إعادة فتحه لرئيس الحسابات فقط، مع ذكر السبب.",
				"Press “Close” on the month. Only the chief accountant can reopen it, with a reason."),
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

		private static readonly string[] ArMonths = { "يناير", "فبراير", "مارس", "ابريل", "مايو", "يونيو", "يوليو", "اغسطس", "سبتمبر", "اكتوبر", "نوفمبر", "ديسمبر" };
		private static readonly string[] LevantMonths = { "", "شباط", "اذار", "نيسان", "ايار", "حزيران", "تموز", "اب", "ايلول", "", "", "" };
		private static readonly string[] EnMonths = { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };

		/// "November 2026" / «نوفمبر 2026» — what the person sees, never a period id.
		public static string Name(FiscalPeriodRow r, bool ar)
			=> (ar ? ArMonths[r.StartDate.Month - 1] : CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(r.StartDate.Month))
				+ " " + r.StartDate.Year.ToString(CultureInfo.InvariantCulture);

		public static string StatusText(string status, bool ar) => status switch
		{
			AccountingPeriodStatuses.Open => ar ? "مفتوح" : "Open",
			AccountingPeriodStatuses.SoftClosed => ar ? "قيد الإقفال" : "Closing",
			AccountingPeriodStatuses.Closed => ar ? "مقفل" : "Closed",
			_ => status,
		};

		/// <summary>The month the sentence names: 1–12, or −1 for "last month", or null when none is named.</summary>
		/// <remarks>Exposed for the tests. A pressed choice carries `_p123` and is read before this.</remarks>
		public static int? MonthIn(string? question)
		{
			var words = ArabicText.Words(Regex.Replace(question ?? "", @"_p\d+", " ")).Select(w => w.ToLowerInvariant()).ToArray();
			for (int i = 0; i < words.Length; i++)
			{
				var w = words[i];
				var bare = w.StartsWith("ل", StringComparison.Ordinal) && w.Length > 3 ? w[1..] : w;
				// "may" is also the modal ("may I…"): a month only after for/of/month/period.
				if (w == "may" && !(i > 0 && words[i - 1] is "for" or "of" or "month" or "period")) continue;
				for (int m = 0; m < 12; m++)
					if (w == ArMonths[m] || bare == ArMonths[m] || w == EnMonths[m] || (LevantMonths[m].Length > 0 && w == LevantMonths[m]))
						return m + 1;
				if (w is "الماضي" or "السابق" or "فات") return -1;
				if (w == "last" && i + 1 < words.Length && words[i + 1] == "month") return -1;
				if (w == "previous" && i + 1 < words.Length && words[i + 1] is "month" or "period") return -1;
				// «شهر 11», «الشهر ١١», "month 11", "period 11"
				if (w is "شهر" or "الشهر" or "month" or "period" or "الفتره" or "فتره" && i + 1 < words.Length
					&& int.TryParse(Digits(words[i + 1]), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 12)
					return n;
			}
			return null;
		}

		/// Arabic-Indic and Persian digits to Latin, so «١١» reads as 11.
		private static string Digits(string w) => new(w.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰')) : c).ToArray());

		private static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"_p(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}

		private static bool Overriding(string q) => Regex.IsMatch(q, @"(?<![\p{L}\d])_override\b");

		private static readonly AskText FMonth = AskText.Of("الشهر", "Month");
		private static readonly AskText FStatus = AskText.Of("حالته الآن", "Status now");
		private static readonly AskText FReady = AskText.Of("الجاهزية", "Readiness");
		private static readonly AskText NoCompany = AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request.");

		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// The period the sentence means, from the company's own periods.
		public static (FiscalPeriodRow? Pick, AskText? Why) Choose(string q, IReadOnlyList<FiscalPeriodRow> rows, DateTime today)
		{
			if (Pressed(q) is int id)
				return rows.FirstOrDefault(r => r.Id == id) is FiscalPeriodRow p ? (p, null)
					: (null, AskText.Of("هذه الفترة غير موجودة في شركتك.", "That period is not in your company."));

			var month = MonthIn(q);
			if (month == -1)
			{
				var last = today.AddMonths(-1);
				var p = rows.FirstOrDefault(r => r.StartDate.Date <= last.Date && r.EndDate.Date >= last.Date);
				return p != null ? (p, null) : (null, AskText.Of("لا توجد فترة مالية للشهر الماضي.", "There is no fiscal period for last month."));
			}
			if (month is int m)
			{
				// The most recent period of that month that has started — "November" in December is this
				// year's November, not next year's.
				var p = rows.Where(r => r.StartDate.Month == m && r.StartDate.Date <= today).OrderByDescending(r => r.StartDate).FirstOrDefault();
				return p != null ? (p, null) : (null, AskText.Of("لا توجد فترة مالية لهذا الشهر.", "There is no fiscal period for that month."));
			}

			// Nothing named: the OLDEST month that has ended and is still not closed. Months close in order —
			// closing November while October is open would seal a later month over an earlier one that can
			// still change. Whoever means another month names it.
			var ended = rows.Where(r => r.EndDate.Date < today && r.Status != AccountingPeriodStatuses.Closed)
				.OrderBy(r => r.EndDate).ToList();
			if (ended.Count == 0)
				return (null, AskText.Of("كل الأشهر المنتهية مقفلة. اذكر الشهر الذي تقصده.", "Every month that has ended is closed. Name the month you mean."));
			return (ended[0], null);
		}

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoCompany);
			var q = question ?? "";
			bool ar = IsAr;

			var rows = await _sp.GetRequiredService<IFiscalPeriodService>().ListAsync(scope.CompanyId);
			if (rows.Count == 0)
				return Blocked(FMonth, AskText.Of("لا توجد فترات مالية لهذه الشركة بعد — تُنشأ مع السنة المالية.", "This company has no fiscal periods yet — they are created with the fiscal year."));

			var (period, why) = Choose(q, rows, DateTime.Today);
			if (period == null) return Blocked(FMonth, why!);

			var keep = new List<PagePlanField>
			{
				new("month", FMonth, Name(period, ar)),
				new("status", FStatus, StatusText(period.Status, ar)),
			};
			if (period.Status == AccountingPeriodStatuses.Closed)
				return Blocked(FStatus, AskText.Of($"{Name(period, true)} مقفل بالفعل.", $"{Name(period, false)} is already closed."), null, keep.ToArray());
			if (period.EndDate.Date >= DateTime.Today)
				return Blocked(FMonth, AskText.Of($"{Name(period, true)} لم ينتهِ بعد؛ يُقفل الشهر بعد آخر يوم فيه.",
					$"{Name(period, false)} has not ended yet; a month is closed after its last day."), null, keep.ToArray());

			// THE SERVICE'S OWN READINESS — read, never re-derived.
			var readiness = await _sp.GetRequiredService<IAccountingPeriodControlService>().ReadinessAsync(ctx, period.Id, ct);
			// A reconciliation check is NAMED by the identity it expects («A == B»); failing, it means A does not
			// match B — said in words, not as an operator.
			string Line(PeriodExceptionRow i) => (ar ? i.MessageAr : i.MessageEn).Replace(" == ", ar ? " لا يطابق " : " does not match ") + (i.Count > 1 ? $" ({i.Count.ToString(CultureInfo.InvariantCulture)})" : "");

			if (readiness.HasBlocking)
				return Blocked(FReady, AskText.Of(
					"لا يُقفل الشهر: " + string.Join("، ", readiness.Blocking.Select(i => i.MessageAr)) + ". عالجها من شاشة القيود أولًا.",
					"The month cannot close: " + string.Join(", ", readiness.Blocking.Select(i => i.MessageEn)) + ". Deal with them on the journal screen first."),
					null, keep.ToArray());

			bool overriding = Overriding(q);
			if (readiness.HasWarnings && !overriding)
			{
				var warned = keep.Concat(readiness.Warnings.Select((w, n) =>
					new PagePlanField("warn" + n.ToString(CultureInfo.InvariantCulture), AskText.Of("تحذير", "Warning"), Line(w)))).ToArray();
				var force = q.Trim() + (Pressed(q) == null ? " _p" + period.Id.ToString(CultureInfo.InvariantCulture) : "") + " _override";
				return Blocked(FReady, AskText.Of("على هذا الشهر تحذيرات. الإقفال رغمها قرار يُسجَّل باسمك في سجل الفترة.",
					"This month has warnings. Closing over them is a decision recorded under your name in the period history."),
					new[] { new PageChoice(ar ? "أقفل رغم التحذيرات (يُسجَّل)" : "Close despite the warnings (recorded)", null, null, force) },
					warned);
			}
			keep.Add(new PagePlanField("ready", FReady, readiness.HasWarnings
				? (ar ? "تحذيرات — ستُسجَّل في سجل الفترة مع الإقفال" : "Warnings — recorded in the period history with the close")
				: (ar ? "جاهز: لا شيء يمنع الإقفال" : "Ready: nothing stands in the way")));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُقفل {Name(period, true)}؛ بعدها لا يُرحَّل فيه أي قيد، وإعادة فتحه لرئيس الحسابات مع ذكر السبب.",
					$"{Name(period, false)} will be closed; nothing can be posted into it after that, and only the chief accountant can reopen it, with a reason."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["period"] = period.Id.ToString(CultureInfo.InvariantCulture),
					["override"] = readiness.HasWarnings ? "1" : "0",
					["nameAr"] = Name(period, true), ["nameEn"] = Name(period, false),
				},
			};
		}

		public async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("period"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return new PageDone(false, NoCompany, "no_company");

			// The service asks everything again — authority, company, readiness — and writes the history.
			var (ok, err) = await _sp.GetRequiredService<IAccountingPeriodControlService>()
				.CloseAsync(ctx, id, overrideWarnings: p.GetValueOrDefault("override") == "1", ct);
			if (!ok) return new PageDone(false, AskText.Of($"لم يُقفل الشهر: {err}", $"The month was not closed: {err}"), err);
			return new PageDone(true, AskText.Of($"أُقفل {p.GetValueOrDefault("nameAr")}.", $"{p.GetValueOrDefault("nameEn")} is closed."),
				null, null, "/Accounting/Periods");
		}
	}
}
