using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hr;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE TWO THINGS PEOPLE SAY ABOUT LEAVE.
	//
	//   · REQUEST — «أريد إجازة سنوية من 15 إلى 17 ديسمبر». For MYSELF, and only for myself.
	//   · DECIDE  — «وافق على إجازة سارة» / «ارفض إجازة سارة». A request whose current step is MINE.
	//
	// THE SCREEN'S RULES, ASKED THROUGH THE SCREEN'S OWN CODE.
	//   · Request: HR's self-service right about the caller (PageAuthority.Self), the gate PeopleController
	//     .CreateLeave asks through SelfServiceSubjectAsync. The working days, the balance and the policy
	//     (HrLeaveEligibility) are asked in the plan, so nobody is shown a Save the workflow will refuse;
	//     ILeaveWorkflowService.CreateAsync asks them all again and builds the approval chain itself.
	//     A type whose policy needs a medical certificate stays on the screen: a file is not said.
	//   · Decide: offered to every employee, then asked of the ROW in the plan AND the run through
	//     HrApprovalTurn.MayDecideLeaveAsync — the gate DecideLeave, the leave API and the ESS API all spell.
	//     Only requests whose CURRENT step is mine are candidates: the workflow refuses anyone else.
	// =================================================================================================

	/// <summary>The days a leave sentence names. Null start = no day was said; nothing is guessed.</summary>
	public static class LeaveRange
	{
		private static readonly (string Word, int Month)[] MonthWords =
		{
			("يناير", 1), ("فبراير", 2), ("مارس", 3), ("ابريل", 4), ("أبريل", 4), ("إبريل", 4), ("مايو", 5),
			("يونيو", 6), ("يونيه", 6), ("يوليو", 7), ("يوليه", 7), ("اغسطس", 8), ("أغسطس", 8), ("سبتمبر", 9),
			("اكتوبر", 10), ("أكتوبر", 10), ("نوفمبر", 11), ("ديسمبر", 12),
			("كانون الثاني", 1), ("شباط", 2), ("آذار", 3), ("نيسان", 4), ("أيار", 5), ("حزيران", 6), ("تموز", 7),
			("أيلول", 9), ("تشرين الأول", 10), ("تشرين الثاني", 11), ("كانون الأول", 12),
			("january", 1), ("jan", 1), ("february", 2), ("feb", 2), ("march", 3), ("mar", 3), ("april", 4), ("apr", 4),
			("may", 5), ("june", 6), ("jun", 6), ("july", 7), ("jul", 7), ("august", 8), ("aug", 8), ("september", 9),
			("sept", 9), ("sep", 9), ("october", 10), ("oct", 10), ("november", 11), ("nov", 11), ("december", 12), ("dec", 12),
		};

		// Matched on FOLDED text, so the words are folded the same way once, here.
		private static readonly Dictionary<string, int> Months = MonthWords
			.GroupBy(m => ArabicText.Fold(m.Word)).ToDictionary(g => g.Key, g => g.First().Month, StringComparer.Ordinal);

		private static readonly Regex DayMonth = new(
			@"(?<!\d)(\d{1,2})(?:\s+(?:(?:الي|حتي|لغايه|to|until|till|through|و)\s+)?ل?(\d{1,2}))?\s+(?:من\s+)?(?:شهر\s+)?("
			+ string.Join("|", Months.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")(?:\s+(\d{4}))?(?![\p{L}\d])",
			RegexOptions.CultureInvariant);

		private static readonly Regex Iso = new(@"(?<!\d)(\d{4})-(\d{1,2})-(\d{1,2})(?!\d)", RegexOptions.CultureInvariant);
		private static readonly Regex Written = new(@"(?<![\d/.])(\d{1,2})\s*[/.]\s*(\d{1,2})(?:\s*[/.]\s*(\d{2,4}))?(?![\d/.])", RegexOptions.CultureInvariant);

		private static readonly Regex CountedDays = new(@"(?<!\d)(\d{1,2})\s*(?:يوم|ايام|days?)(?![\p{L}])", RegexOptions.CultureInvariant);
		private static readonly (string Folded, int Days)[] SaidDays = new (string, int)[]
		{
			("اسبوعين", 14), ("two weeks", 14), ("اسبوع", 7), ("a week", 7), ("one week", 7),
			("يومين", 2), ("two days", 2), ("ثلاث ايام", 3), ("ثلاثه ايام", 3), ("three days", 3),
			("اربع ايام", 4), ("اربعه ايام", 4), ("four days", 4), ("خمس ايام", 5), ("خمسه ايام", 5), ("five days", 5),
		}.Select(x => (ArabicText.Fold(x.Item1), x.Item2)).ToArray();

		/// The year a date WITHOUT one falls in: this year, unless that day is more than a month gone —
		/// «15 يناير» said in December is next January, not eleven months ago.
		private static DateTime? At(int year, int month, int day, bool yearSaid, DateTime today)
		{
			try
			{
				var d = new DateTime(year, month, day);
				if (!yearSaid && d < today.AddDays(-31)) d = d.AddYears(1);
				return d;
			}
			catch (ArgumentOutOfRangeException) { return null; }
		}

		/// <summary>A range as a reader of THAT language reads it.</summary>
		/// <remarks>
		/// Each date is wrapped in a left-to-right isolate (U+2066 … U+2069), and the arrow points the way
		/// the line is read. Joined with a bare "→" in an Arabic line, «2026-11-09 → 2026-11-10» was drawn
		/// as «10-11-2026 → 09-11-2026» — the digit groups reordered and the arrow aimed at the start.
		/// </remarks>
		public static string Shown(DateTime start, DateTime end, bool ar)
		{
			static string One(DateTime d) => "\u2066" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\u2069";
			return start.Date == end.Date ? One(start) : One(start) + (ar ? " ← " : " → ") + One(end);
		}

		public static (DateTime? Start, DateTime? End) Read(string sentence, DateTime today)
		{
			var raw = sentence ?? "";
			var f = " " + ArabicText.Fold(raw) + " ";
			DateTime? start = null, end = null;

			// 1. dates written out: 2026-12-15, 15/12, 15/12/2026 — off the RAW sentence (folding erases / and -)
			var dates = new List<DateTime>();
			foreach (Match m in Iso.Matches(raw))
				if (At(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
					int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), true, today) is DateTime d) dates.Add(d);
			foreach (Match m in Written.Matches(Iso.Replace(raw, " ")))
			{
				bool ys = m.Groups[3].Success;
				int y = ys ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : today.Year;
				if (y < 100) y += 2000;
				if (At(y, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ys, today) is DateTime d) dates.Add(d);
			}
			if (dates.Count > 0) { start = dates.Min(); if (dates.Count > 1) end = dates.Max(); }

			// 2. day numbers with a month: «من 15 إلى 17 ديسمبر», «15-17 december», «20 يناير»
			if (start == null && DayMonth.Match(f) is { Success: true } dm)
			{
				int month = Months[dm.Groups[3].Value];
				bool ys = dm.Groups[4].Success;
				int year = ys ? int.Parse(dm.Groups[4].Value, CultureInfo.InvariantCulture) : today.Year;
				int d1 = int.Parse(dm.Groups[1].Value, CultureInfo.InvariantCulture);
				if (!dm.Groups[2].Success) start = At(year, month, d1, ys, today);
				else
				{
					// THE MONTH IS SAID ONCE, AFTER THE SECOND DAY, so it belongs to the END. «من 28 إلى 2 يناير»
					// is 28 December to 2 January: a first day larger than the second is the month before.
					end = At(year, month, int.Parse(dm.Groups[2].Value, CultureInfo.InvariantCulture), ys, today);
					if (end is DateTime last)
					{
						int m1 = d1 > last.Day ? (month == 1 ? 12 : month - 1) : month;
						int y1 = d1 > last.Day && month == 1 ? last.Year - 1 : last.Year;
						start = At(y1, m1, d1, true, today);
						if (start == null) end = null;   // «31 إلى 2 مارس»: no 31 February — nothing is guessed
					}
				}
			}

			// 3. a day said in words: today, tomorrow, the day after, a weekday — the appointments reader,
			//    taken only when it actually heard one (it answers "today" for a sentence that names no day)
			if (start == null)
			{
				var (day, said) = AppointmentsPage.DayIn(raw, today);
				bool todaySaid = f.Contains(" اليوم ") || f.Contains(" النهارده ") || f.Contains(" today ");
				if (said.En != "today" || todaySaid) start = day;
			}
			if (start == null) return (null, null);

			// 4. how long: «لمدة 3 أيام», «يومين», «أسبوع»
			if (end == null)
			{
				int? n = CountedDays.Match(f) is { Success: true } c ? int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture) : null;
				n ??= SaidDays.Where(s => f.Contains(" " + s.Folded + " ")).Select(s => (int?)s.Days).FirstOrDefault();
				end = n is int k && k > 0 ? start.Value.AddDays(k - 1) : start;
			}
			return (start, end);
		}
	}

	public abstract class HrLeaveActBase : IPageAction
	{
		protected readonly IServiceProvider Sp;
		protected readonly IBusinessContextAccessor Context;

		protected HrLeaveActBase(IServiceProvider sp, IBusinessContextAccessor context)
		{
			Sp = sp ?? throw new ArgumentNullException(nameof(sp));
			Context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public string Page => HrLeavesPage.PageKey;
		public IReadOnlyCollection<string> AlsoOn => Array.Empty<string>();
		public string Module => EntityRegistry.ScopeHr;
		/// Offered to whoever may raise their own requests — every employee. The decide act asks the
		/// ROW-level gate on top of this, in plan and run.
		public string Action => PageAuthority.Self(HrActions.EmployeeRequest);
		public abstract string Key { get; }
		public abstract PageUndo Undo { get; }
		public abstract AskText Title { get; }
		public abstract AskText Example { get; }
		public abstract IReadOnlyCollection<string> Keywords { get; }
		public abstract IReadOnlyList<AskText> Steps { get; }
		public abstract IReadOnlyList<PageField> Reads { get; }

		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);
		public abstract Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default);
		public abstract Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default);

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		protected static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		protected static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		protected static readonly AskText NoEmployee = AskText.Of(
			"لا يوجد موظف مرتبط بهذا الحساب، ولا تُطلب الإجازات ولا تُعتمد بدونه.",
			"No employee is linked to this account, and leave is neither requested nor decided without one.");

		/// A pressed choice carries `_15` — UNDERSCORE and digits, never letters (see AccountingMoneyActBase:
		/// letters tip ReplyLanguage, and a number glued to `_` is never read as a date or an amount).
		protected static int? Pressed(string q)
		{
			var m = Regex.Match(q, @"(?<!_)_(\d{1,9})\b");
			return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
		}
		protected static readonly Regex TokenRx = new(@"_+\d+\b", RegexOptions.CultureInvariant);
		protected static string Token(int id) => " _" + id.ToString(CultureInfo.InvariantCulture);

		protected PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null, params PagePlanField[] before)
			=> new()
			{
				Page = Page,
				Fields = before.Append(new PagePlanField("blocked", label, null, problem)).ToList(),
				Choices = choices ?? Array.Empty<PageChoice>(),
			};

		/// The workflow's own refusals are English keys; the shared resources carry their Arabic. A
		/// sentence built with a figure in it (the overlap one) has no key, and is shown as it came.
		protected string Localized(string? error)
		{
			if (string.IsNullOrWhiteSpace(error)) return "";
			var l = Sp.GetService<IStringLocalizer<CrossBuy.SharedResources>>();
			return l == null ? error : l[error].Value;
		}

		protected static string Initials(string name) =>
			string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(s => s[0]));
	}

	// -------------------------------------------------------------------------------------------------
	// «أريد إجازة سنوية من 15 إلى 17 ديسمبر»
	// -------------------------------------------------------------------------------------------------
	public sealed class HrLeaveRequestAction : HrLeaveActBase
	{
		public HrLeaveRequestAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "hr.leave.request";
		/// The request waits for its approvers; one of them can reject it or return it for review.
		public override PageUndo Undo => PageUndo.Correctable;
		public override AskText Title => AskText.Of("طلب إجازة لي", "Request leave for myself");
		public override AskText Example => AskText.Of("أريد إجازة سنوية من 15 إلى 17 ديسمبر", "Annual leave from 15 to 17 December");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"اطلب اجازة", "طلب اجازة", "اريد اجازة", "أريد إجازة", "عايز اجازة", "محتاج اجازة", "قدم اجازة", "قدملي اجازة",
			"اجازة سنوية", "اجازة مرضية", "اجازة من", "اجازة بكرة", "اجازة لمدة", "اخد اجازة", "آخذ إجازة",
			"request leave", "take leave", "leave from", "annual leave", "sick leave", "time off", "day off",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("اضغط «طلب جديد».", "Press “New Request”."),
			AskText.Of("اختر نوع الإجازة وتاريخ البداية والنهاية، واكتب السبب إن شئت.", "Choose the leave type, the start and end dates, and a reason if you like."),
			AskText.Of("أرفق الشهادة الطبية إن كانت اللائحة تطلبها، ثم اضغط «إرسال».", "Attach the medical certificate if the policy needs one, then press “Submit”."),
		};

		private static readonly PageField TypeField = new("leaveType", AskText.Of("نوع الإجازة", "Leave type"),
			AskText.Of("نوع الإجازة كما قيل في الجملة (سنوية، مرضية…)، أو لا شيء إن لم يُذكر.",
				"The kind of leave as said in the sentence (annual, sick…), or null if none is named. Example: in «أريد إجازة عارضة يوم الأحد» it is «عارضة»."));
		public override IReadOnlyList<PageField> Reads => new[] { TypeField };

		private static readonly AskText FType = AskText.Of("نوع الإجازة", "Leave type");
		private static readonly AskText FDates = AskText.Of("المدة", "Dates");
		private static readonly AskText FDays = AskText.Of("أيام العمل", "Working days");
		private static readonly AskText FLeft = AskText.Of("الرصيد المتبقي", "Balance left");
		private static readonly AskText FReason = AskText.Of("السبب", "Reason");

		private static readonly HashSet<string> GenericWords = new(
			new[] { "اجازة", "إجازة", "اجازه", "leave", "vacation" }.SelectMany(ArabicLexicon.NameSafeStems), StringComparer.Ordinal);

		/// The words that tell one leave type from another — its name minus «إجازة» / "leave".
		private static List<string> Distinct(string? name) =>
			ArabicText.Fold(name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 1 && !GenericWords.Contains(w)).ToList();

		private static bool Names(HashSet<string> said, string? name)
		{
			var want = Distinct(name);
			return want.Count > 0 && want.All(said.Contains);
		}

		private static readonly string[] ReasonMarkers = { "بسبب", "لان", "لأن", "عشان", "because", "reason" };

		private static string? ReasonIn(string q)
		{
			var clean = TokenRx.Replace(q, " ");
			foreach (var m in ReasonMarkers)
			{
				int i = clean.IndexOf(m, StringComparison.OrdinalIgnoreCase);
				if (i >= 0)
				{
					var r = clean[(i + m.Length)..].Trim(' ', ':', '،', ',', '.');
					return r.Length >= 2 ? (r.Length > 300 ? r[..300] : r) : null;
				}
			}
			return null;
		}

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoEmployee);
			reading ??= PageReading.Nothing;
			var q = question ?? "";
			var db = Sp.GetRequiredService<CrossDbContext>();
			var keep = new List<PagePlanField>();
			bool ar = IsAr;

			// ---- WHICH KIND ----
			var types = await db.LeaveTypes.AsNoTracking().OrderBy(t => t.ID)
				.Select(t => new { t.ID, t.NameAr, t.NameEn }).ToListAsync(ct);
			if (types.Count == 0)
				return Blocked(FType, AskText.Of("لا توجد أنواع إجازات معرَّفة لشركتك.", "No leave types are defined for your company."));
			string Shown(int id) { var t = types.First(x => x.ID == id); return ar ? (t.NameAr ?? "").Trim() : DisplayName.Or(t.NameEn, t.NameAr ?? "").Trim(); }

			int? type = Pressed(q) is int pt && types.Any(t => t.ID == pt) ? pt : null;
			if (type == null)
			{
				var said = ArabicText.Fold(TokenRx.Replace(q, " ") + " " + (reading.Said(TypeField.Key) ?? ""))
					.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
				var hits = types.Where(t => Names(said, t.NameAr) || Names(said, t.NameEn)).ToList();
				if (hits.Count == 1) type = hits[0].ID;
				else
				{
					// both names on the button: two types that read alike in one language (the data has one —
					// «إجازة سنوية» whose English name is "sick leave") must still be told apart
					var offer = (hits.Count > 1 ? hits : types).Take(12).Select(t => new PageChoice(
						ar ? (t.NameAr ?? "").Trim() : DisplayName.Or(t.NameEn, t.NameAr ?? "").Trim(),
						ar ? t.NameEn : t.NameAr, null, q.Trim() + Token(t.ID))).ToList();
					return Blocked(FType, hits.Count > 1
						? AskText.Of("أكثر من نوع يطابق ما قلت. اختر:", "More than one type matches. Choose:")
						: AskText.Of("أي نوع من الإجازات؟", "Which kind of leave?"), offer);
				}
			}
			keep.Add(new PagePlanField("type", FType, Shown(type.Value)));

			// ---- WHEN ----
			var (start, end) = LeaveRange.Read(TokenRx.Replace(q, " "), DateTime.Today);
			if (start is not DateTime s || end is not DateTime e)
				return Blocked(FDates, AskText.Of("متى؟ اذكر الأيام، مثل: من 15 إلى 17 ديسمبر، أو بكرة لمدة يومين.",
					"When? Say the days — for example: from 15 to 17 December, or tomorrow for two days."), null, keep.ToArray());
			if (e < s)
				return Blocked(FDates, AskText.Of("تاريخ النهاية قبل تاريخ البداية.", "The end date is before the start date."), null, keep.ToArray());
			keep.Add(new PagePlanField("dates", FDates, LeaveRange.Shown(s, e, ar)));

			// ---- THE CERTIFICATE THE POLICY ASKS FOR — a file, so it stays on the screen ----
			var eligibility = new HrLeaveEligibility(db);
			if ((await eligibility.CertificateTypesAsync(me, ct)).Contains(type.Value))
				return Blocked(FType, AskText.Of(
					"لائحة الشركة تشترط إرفاق شهادة طبية مع هذا النوع، والملف لا يُرفق بالكلام. قدّم الطلب من «طلب جديد» على الشاشة وأرفقها هناك.",
					"The company policy needs a medical certificate with this type, and a file cannot be said. Use “New Request” on the screen and attach it there."),
					null, keep.ToArray());

			// ---- THE WORKFLOW'S OWN FIGURES: working days, balance, policy ----
			var dash = Sp.GetRequiredService<ILeaveDashboardService>();
			int days = await dash.WorkingDaysAsync(me, s, e);
			if (days <= 0)
				return Blocked(FDays, AskText.Of("كل الأيام التي اخترتها أيام راحة. اختر أيام عمل.",
					"Every day you chose is a rest day. Choose working days."), null, keep.ToArray());
			keep.Add(new PagePlanField("days", FDays, N(days)));

			int remaining = await dash.RemainingForTypeAsync(me, type.Value);
			if (days > remaining)
				return Blocked(FLeft, AskText.Of($"الرصيد لا يكفي: المتبقي {N(Math.Max(0, remaining))} والمطلوب {N(days)}.",
					$"Not enough balance: {N(Math.Max(0, remaining))} left and {N(days)} requested."), null, keep.ToArray());
			keep.Add(new PagePlanField("left", FLeft, N(remaining)));

			int forYear = s.Year == DateTime.UtcNow.Year ? remaining : await dash.RemainingForTypeInYearAsync(me, type.Value, s.Year);
			if (await eligibility.CheckAsync(me, type.Value, s, days, forYear) is HrLeaveRefusal refused)
				return Blocked(FType, AskText.Of(refused.Ar, refused.En), null, keep.ToArray());

			var reason = ReasonIn(q);
			if (reason != null) keep.Add(new PagePlanField("reason", FReason, reason));

			return new PagePlan
			{
				Page = Page,
				Summary = AskText.Of(
					$"سيُقدَّم طلب {Shown(type.Value)} باسمك ({LeaveRange.Shown(s, e, true)})، ويذهب إلى من يعتمده.",
					$"A {Shown(type.Value)} request will be filed for you ({LeaveRange.Shown(s, e, false)}) and sent to its approver."),
				Fields = keep,
				Parameters = new Dictionary<string, string?>
				{
					["type"] = N(type.Value),
					["typeName"] = Shown(type.Value),
					["start"] = D(s),
					["end"] = D(e),
					["reason"] = reason,
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return new PageDone(false, NoEmployee, "no_employee");
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("type"), out var type)
				|| !DateTime.TryParseExact(p.GetValueOrDefault("start"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
				|| !DateTime.TryParseExact(p.GetValueOrDefault("end"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			// The certificate rule again: a policy can change between plan and run, and CreateAsync does not ask it.
			if ((await new HrLeaveEligibility(Sp.GetRequiredService<CrossDbContext>()).CertificateTypesAsync(me, ct)).Contains(type))
				return new PageDone(false, AskText.Of(HrLeaveEligibility.CertificateMissing.Ar, HrLeaveEligibility.CertificateMissing.En), "certificate");

			var (ok, error, req) = await Sp.GetRequiredService<ILeaveWorkflowService>().CreateAsync(me, type, s, e, p.GetValueOrDefault("reason"));
			var name = p.GetValueOrDefault("typeName") ?? "";
			if (!ok)
			{
				var why = Localized(error);
				return new PageDone(false, AskText.Of($"لم يُقدَّم الطلب: {why}", $"Not filed: {why}"), "refused");
			}
			bool decided = req?.Status == 1;
			return new PageDone(true, decided
				? AskText.Of($"قُدِّم طلب {name} واعتُمد مباشرة، لأنه لا أحد فوقك في سلسلة الاعتماد.", $"The {name} request was filed and approved at once — nobody is above you in the approval chain.")
				: AskText.Of($"قُدِّم طلب {name} وأُرسل إلى من يعتمده.", $"The {name} request was filed and sent to its approver."),
				null, req?.ID, "/People/Leaves");
		}
	}

	// -------------------------------------------------------------------------------------------------
	// «وافق على إجازة سارة» / «ارفض إجازة سارة»
	// -------------------------------------------------------------------------------------------------
	public sealed class HrLeaveDecideAction : HrLeaveActBase
	{
		public HrLeaveDecideAction(IServiceProvider sp, IBusinessContextAccessor context) : base(sp, context) { }

		public override string Key => "hr.leave.decide";
		/// A decision moves the request up the chain or ends it, and the requester is told. It is not taken back.
		public override PageUndo Undo => PageUndo.Final;
		public override AskText Title => AskText.Of("اعتماد طلب إجازة أو رفضه", "Approve or reject a leave request");
		public override AskText Example => AskText.Of("وافق على إجازة سارة", "Approve Sara's leave");
		public override IReadOnlyCollection<string> Keywords => new[]
		{
			"وافق على اجازة", "وافق على الاجازة", "اعتمد اجازة", "اعتمد الاجازة", "ارفض اجازة", "ارفض الاجازة", "رفض اجازة",
			"موافقة على اجازة", "وافق على طلب", "اعتمد طلب", "ارفض طلب",
			"approve leave", "approve the leave", "reject leave", "reject the leave", "decline leave",
		};
		public override IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of("في «طلبات بانتظار قراري» اضغط الطلب.", "In “Awaiting my decision”, open the request."),
			AskText.Of("اضغط «موافقة» أو «رفض»، أو «إعادة للمراجعة» مع ملاحظة.", "Press “Approve” or “Reject”, or “Return for review” with a note."),
		};

		private static readonly PageField WhoField = new("requester", AskText.Of("صاحب الطلب", "Requester"),
			AskText.Of("اسم الموظف صاحب طلب الإجازة كما قيل في الجملة، أو لا شيء إن لم يُذكر.",
				"The name of the employee whose leave it is, as said in the sentence, or null if nobody is named. Example: in «وافق على إجازة ليلى» it is «ليلى»; in «approve Laila's leave» it is «Laila»."));
		public override IReadOnlyList<PageField> Reads => new[] { WhoField };

		private static readonly AskText FWho = AskText.Of("صاحب الطلب", "Requester");
		private static readonly AskText FDecision = AskText.Of("القرار", "Decision");

		// Rejection is asked FIRST: «لا توافق» holds «توافق», and a refusal read as a yes is the costly error.
		private static readonly string[] RejectWords = { "ارفض", "رفض", "لا توافق", "لا تعتمد", "reject", "decline", "refuse", "deny" };
		private static readonly string[] ApproveWords = { "وافق", "اعتمد", "موافقة", "approve", "accept" };

		private static bool? Decision(string q)
		{
			var f = " " + ArabicText.Fold(q) + " ";
			bool Has(string w) => f.Contains(" " + ArabicText.Fold(w) + " ") || f.Contains(" " + ArabicText.Fold(w));
			if (RejectWords.Any(Has)) return false;
			if (ApproveWords.Any(Has)) return true;
			return null;
		}

		private static readonly HashSet<string> Drop = new(
			new[] { "وافق", "اعتمد", "ارفض", "رفض", "على", "علي", "اجازة", "الاجازة", "إجازة", "طلب", "موافقة", "approve", "reject",
				"decline", "the", "leave", "request", "of", "for", "s" }
				.SelectMany(ArabicLexicon.NameSafeStems), StringComparer.Ordinal);

		private static bool AllIn(List<string> typed, HrLeavesPage.Waiting w)
		{
			var have = (ArabicText.Fold(w.Name) + " " + ArabicText.Fold(w.NameEn ?? ""))
				.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
			return typed.Count > 0 && typed.All(have.Contains);
		}

		public override async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return PagePlan.Refuse(Page, AskRefusal.NoCompany, NoEmployee);
			reading ??= PageReading.Nothing;
			var q = question ?? "";
			var db = Sp.GetRequiredService<CrossDbContext>();
			bool ar = IsAr;

			var waiting = await HrLeavesPage.WaitingOnAsync(db, me, scope.CompanyId, ct);
			if (waiting.Count == 0)
				return Blocked(FWho, AskText.Of("لا توجد طلبات إجازة بانتظار قرارك.", "No leave request is waiting for your decision."));

			PageChoice Offer(HrLeavesPage.Waiting w) => new(w.Shown(ar), w.TypeShown(ar) + " — " + w.Span(ar), w.Photo, q.Trim() + Token(w.Id), Initials(w.Name));

			HrLeavesPage.Waiting? pick = Pressed(q) is int id ? waiting.FirstOrDefault(w => w.Id == id) : null;
			if (pick == null)
			{
				var typed = ArabicText.Fold(TokenRx.Replace(q, " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries)
					.Where(w => !w.Any(char.IsDigit)).Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 1 && !Drop.Contains(w)).ToList();
				var hits = typed.Count == 0 ? waiting : waiting.Where(w => AllIn(typed, w)).ToList();
				hits = PageSubject.Narrow(hits, reading.Said(WhoField.Key), x => x,
					s => waiting.Where(w => AllIn(ArabicText.Fold(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ArabicLexicon.NameSafeStem).ToList(), w)).ToList());
				if (hits.Count == 0)
					return Blocked(FWho, AskText.Of("لا يوجد طلب بانتظار قرارك بهذا الاسم. اختر:", "No request waiting for you has that name. Choose:"),
						waiting.Take(12).Select(Offer).ToList());
				if (hits.Count > 1)
					return Blocked(FWho, AskText.Of("أي طلب؟", "Which request?"), hits.Take(12).Select(Offer).ToList());
				pick = hits[0];
			}

			// THE ROW'S OWN GATE, the one DecideLeave asks — not the list above, which is only who is waiting.
			if (!await HrApprovalTurn.MayDecideLeaveAsync(db, Sp.GetRequiredService<IHrAccessService>(), ctx, pick.Id, ct))
				return Blocked(FWho, AskText.Of("لا تملك اعتماد هذا الطلب.", "You may not decide this request."));

			var who = new PagePlanField("requester", FWho, pick.Shown(ar), Photo: pick.Photo ?? "", Detail: pick.TypeShown(ar) + " — " + pick.Span(ar), Initials: Initials(pick.Name));
			var decision = Decision(TokenRx.Replace(q, " "));
			if (decision == null)
				return Blocked(FDecision, AskText.Of("موافقة أم رفض؟", "Approve or reject?"), new[]
				{
					new PageChoice(ar ? "موافقة" : "Approve", null, null, q.Trim() + (ar ? " وافق" : " approve")),
					new PageChoice(ar ? "رفض" : "Reject", null, null, q.Trim() + (ar ? " ارفض" : " reject")),
				}, who);

			var fields = new List<PagePlanField>
			{
				who,
				new("days", AskText.Of("أيام العمل", "Working days"), N(pick.Days)),
				new("decision", FDecision, decision.Value ? (ar ? "موافقة" : "Approve") : (ar ? "رفض" : "Reject")),
			};
			return new PagePlan
			{
				Page = Page,
				Summary = decision.Value
					? AskText.Of($"ستُعتمد إجازة {pick.Name} ({pick.Span(true)})، وينتقل الطلب إلى من يليك في السلسلة إن وُجد.",
						$"{pick.Shown(false)}'s leave ({pick.Span(false)}) will be approved, moving on to the next approver if there is one.")
					: AskText.Of($"ستُرفض إجازة {pick.Name} ({pick.Span(true)})، ويُبلَّغ صاحبها.",
						$"{pick.Shown(false)}'s leave ({pick.Span(false)}) will be rejected, and they will be told."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["request"] = N(pick.Id),
					["approve"] = decision.Value ? "1" : "0",
					["name"] = pick.Shown(ar),
				},
			};
		}

		public override async Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			var ctx = await Context.TryGetCurrentAsync(ct);
			if (ctx?.EmployeeId is not int me || me <= 0) return new PageDone(false, NoEmployee, "no_employee");
			var p = plan.Parameters;
			if (!int.TryParse(p.GetValueOrDefault("request"), out var id) || p.GetValueOrDefault("approve") is not ("1" or "0"))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");
			bool approve = p["approve"] == "1";

			// ASKED AGAIN, NOT REMEMBERED: the turn may have moved, or been delegated, since the plan.
			var db = Sp.GetRequiredService<CrossDbContext>();
			if (!await HrApprovalTurn.MayDecideLeaveAsync(db, Sp.GetRequiredService<IHrAccessService>(), ctx, id, ct))
				return new PageDone(false, AskText.Of("لم تعد تملك اعتماد هذا الطلب.", "You may no longer decide this request."), "forbidden");

			var (ok, error) = await Sp.GetRequiredService<ILeaveWorkflowService>().DecideAsync(id, me, approve, null);
			var name = p.GetValueOrDefault("name") ?? "";
			if (!ok)
			{
				var why = Localized(error);
				return new PageDone(false, AskText.Of($"لم يُسجَّل القرار: {why}", $"Not recorded: {why}"), "refused");
			}
			return new PageDone(true, approve
				? AskText.Of($"اعتُمدت إجازة {name}.", $"{name}'s leave is approved.")
				: AskText.Of($"رُفضت إجازة {name}.", $"{name}'s leave is rejected."), null, id, "/People/Leaves");
		}
	}
}
