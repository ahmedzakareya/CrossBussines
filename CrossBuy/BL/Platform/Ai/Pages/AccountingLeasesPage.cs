using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE LEASES SCREEN (IFRS 16), read aloud — accounting item 22 (a66efc7f / 8b595901).
	//
	//   · «كم التزام الإيجار الآن؟ وهل الدفتر يساوي الجدول؟» → the lease liability per lease and in total, and for each
	//     lease whether its liability account in the ledger equals the schedule (and by how much it differs).
	//   · «ما المستحق هذا الشهر وما الذي رُحّل؟»           → this month's lease months: posted (with the entry), a draft
	//     waiting for the chief accountant, waiting, or failed (with the reason); plus earlier months still due.
	//   · «كم الفائدة مقابل الاستهلاك هذه السنة؟»          → interest versus right-of-use depreciation, this month and
	//     the year to date, scheduled and posted.
	//   · «كيف أرحّل المستحق؟»                             → the how-to (the page task): «Run due now».
	//
	// EVERY FIGURE IS LeaseService.GetAsync's: ScheduleLiability (the schedule after the last month still in the ledger),
	// LedgerLiability (this lease's posted entries on its liability account), the lines and their entries. This layer
	// decides none of it and posts nothing: posting is «Run due now», through JournalEntryService, by a person.
	// =================================================================================================
	public sealed class AccLeasesPage : IPageAi
	{
		public const string PageKey = "acc.leases";
		private readonly IServiceProvider _sp;
		private readonly IBusinessContextAccessor _context;

		public AccLeasesPage(IServiceProvider sp, IBusinessContextAccessor context)
		{
			_sp = sp ?? throw new ArgumentNullException(nameof(sp));
			_context = context ?? throw new ArgumentNullException(nameof(context));
		}

		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.Leases };
		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read`, the [AccPerm("read")] on Leases.
		public string Action => "read";
		public AskText Title => AskText.Of("عقود الإيجار (IFRS 16)", "Leases (IFRS 16)");
		private static readonly Screen Me = Screen.At("Accounting", "Leases");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		public IReadOnlyList<PageTask> Tasks => new[]
		{
			new PageTask(
				Key: "acc.leases.run-due",
				Title: AskText.Of("ترحيل أشهر الإيجار المستحقة", "Post the lease months that are due"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeAccounting,
				Action: "post",
				Keywords: new[]
				{
					"ترحيل المستحق", "ارحل المستحق", "ترحيل اشهر الايجار", "ترحيل قيود الايجار", "تشغيل المستحق الان", "قيد الايجار الشهري",
					"post what's due", "post the lease months", "run due now", "post lease entries",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + " واضغط «تشغيل المستحق الآن» لكل العقود، أو افتح عقدًا واضغطه فيه لذلك العقد وحده، ثم أكّد.",
						"Open " + Me.Where.En + " and press «Run due now» for every lease, or open one lease and press it there for that lease alone; then confirm."),
					AskText.Of("كل شهر مستحق حتى اليوم يُرحَّل بقيد واحد: فائدة الالتزام، والدفعة، واستهلاك أصل حق الاستخدام.",
						"Each month due up to today is posted as one entry: the liability's interest, the payment, and the right-of-use asset's depreciation."),
					AskText.Of("القيد الذي يتجاوز حد الاعتماد يُحفظ مسودة لاعتماد رئيس الحسابات، ولا يدخل الدفتر حتى يُعتمد.",
						"An entry above the approval threshold is saved as a draft for the chief accountant, and is not in the ledger until approved."),
					AskText.Of("الشهر الذي يفشل يبقى «فشل» مع سببه أمامه، ويُعاد في التشغيل التالي بعد إصلاح السبب. يحتاج الترحيل صلاحية الترحيل في المحاسبة.",
						"A month that fails stays «Failed» with its reason beside it, and is tried again on the next run once the reason is fixed. Posting needs the accounting post permission."),
				}),
			// The new-lease dialog (accounting 0e93a0c7): its accounts start from the account map, and the right-of-use lists hold no cash.
			new PageTask(
				Key: "acc.leases.new",
				Title: AskText.Of("إنشاء عقد إيجار جديد", "Create a new lease"),
				Where: Me.Where,
				Url: Me.Url,
				Module: EntityRegistry.ScopeAccounting,
				Action: "post",
				Keywords: new[]
				{
					"عقد ايجار جديد", "انشاء عقد ايجار", "اضافه عقد ايجار", "حسابات عقد الايجار", "حساب اصل حق الاستخدام", "لماذا لا يظهر حساب النقديه",
					"new lease", "create a lease", "add a lease", "lease accounts", "right-of-use account",
				},
				Steps: new[]
				{
					AskText.Of("افتح " + Me.Where.Ar + " واضغط «عقد إيجار جديد».", "Open " + Me.Where.En + " and press «New lease»."),
					AskText.Of("خمسة حسابات تُملأ من «الإعدادات › ربط الحسابات»: أصل حق الاستخدام، ومجمع الإهلاك، والالتزام، والفائدة، والإهلاك. الدور غير المربوط يترك حقله فارغًا ومطلوبًا. حساب الدفع لا يُملأ أبدًا: تختاره أنت.",
						"Five accounts start from «Settings › Account mapping»: the right-of-use asset, accumulated depreciation, the liability, interest and depreciation. An unmapped role leaves its field empty and required. The payment account is never filled in: you choose it."),
					AskText.Of("قائمتا أصل حق الاستخدام ومجمع إهلاكه لا تعرضان حساب نقدية أو بنك، والحفظ بحساب نقدية فيهما يُرفض برسالة تحت الحقل.",
						"The right-of-use asset and accumulated depreciation lists offer no cash or bank account, and saving with a cash account there is refused with a message under the field."),
					AskText.Of("أدخل الدفعات والمدة ومعدل الاقتراض السنوي ثم احفظ: يُحفظ العقد مسودة، و«تفعيل» يسجّل قيد الاعتراف. يحتاج ذلك صلاحية الترحيل في المحاسبة.",
						"Enter the payments, the term and the annual borrowing rate, then save: the lease is saved as a draft, and «Activate» records the recognition entry. This needs the accounting post permission."),
				}),
		};

		internal static readonly PageSay.ArNoun Leases = new("لا عقود", "عقد واحد", "عقدان", "عقود", "عقدًا");
		internal static readonly PageSay.ArNoun Months = new("لا أشهر", "شهر واحد", "شهران", "أشهر", "شهرًا");

		private static bool Has(string? q, params string[] stems) => ArabicText.Words(q).Any(w => stems.Any(s => w.Contains(s, StringComparison.Ordinal)));
		public static bool AsksDue(string? q) => Has(q, "مستحق", "يستحق", "استحق", "رحل", "ترحيل", "مرحل", "due", "posted", "post", "overdue");
		public static bool AsksSplit(string? q) => Has(q, "فائد", "استهلاك", "اهلاك", "interest", "depreciat");

		private static string M(decimal v, int dp) => "⁦" + v.ToString("#,0." + new string('0', Math.Max(0, dp)), CultureInfo.InvariantCulture).TrimEnd('.') + "⁩";
		private static string D(DateTime d) => "⁦" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩";
		private static AskText Name(Lease l) => AskText.Of($"⁦{l.LeaseNo}⁩ «{l.Name}»", $"{l.LeaseNo} “{DisplayName.Or(l.NameEn, l.Name)}”");
		/// A month still counts as posted only while its entry is in the ledger (LeaseService's own rule).
		private static bool InLedger(LeaseLineRow l) => l.Status == LeaseLineStatuses.Posted && l.EntryStatus == "Posted";
		private static bool Booked(LeaseDetail d) => d.Lease.Status is LeaseStatuses.Active or LeaseStatuses.Completed;

		/// <summary>The leases a sentence names: by number, else by the most name words said. Exposed for the tests.</summary>
		public static List<LeaseDetail> Named(string? q, IReadOnlyList<LeaseDetail> all)
		{
			var byNo = all.Where(d => ArabicText.SaysCode(q, d.Lease.LeaseNo)).ToList();
			if (byNo.Count > 0) return byNo;
			var said = ArabicText.Words(q).Where(w => w.Length >= 3).ToHashSet(StringComparer.Ordinal);
			var scored = all.Select(d => (d, n: ArabicText.Words(d.Lease.Name + " " + d.Lease.NameEn).Where(w => w.Length >= 4).Distinct().Count(said.Contains)))
				.Where(x => x.n > 0).ToList();
			if (scored.Count == 0) return new List<LeaseDetail>();
			int best = scored.Max(x => x.n);
			return scored.Where(x => x.n == best).Select(x => x.d).ToList();
		}

		/// <summary>The ledger against the schedule for one lease, in words. Pure: exposed for the tests.</summary>
		public static AskText Check(LeaseDetail d)
		{
			decimal diff = d.LedgerLiability - d.ScheduleLiability;
			return diff == 0m
				? AskText.Of("الدفتر يساوي الجدول", "the ledger equals the schedule")
				: AskText.Of($"الدفتر يختلف عن الجدول بمقدار {M(Math.Abs(diff), d.Decimals)} (الدفتر {M(d.LedgerLiability, d.Decimals)})",
					$"the ledger differs from the schedule by {M(Math.Abs(diff), d.Decimals)} (ledger {M(d.LedgerLiability, d.Decimals)})");
		}

		/// <summary>The answer from the leases alone. Pure: exposed for the tests.</summary>
		public static (AskText Spoken, List<AskText> Facts) Say(IReadOnlyList<LeaseDetail> all, string? question, DateTime today, DateTime yearStart)
		{
			var facts = new List<AskText>();
			if (all.Count == 0)
				return (AskText.Of("لا عقود إيجار مسجّلة بعد.", "No lease is recorded yet."), facts);
			var named = Named(question, all);
			var scope = named.Count > 0 ? named : all.ToList();
			var booked = scope.Where(Booked).ToList();
			int dp = scope[0].Decimals;
			var monthStart = new DateTime(today.Year, today.Month, 1);
			string of = named.Count == 1 ? " " + Name(named[0].Lease).Ar : "";
			string ofEn = named.Count == 1 ? " " + Name(named[0].Lease).En : "";

			if (AsksSplit(question))
			{
				(decimal I, decimal Dep, decimal Ip, decimal Dp) Sum(DateTime from, DateTime to) =>
					(booked.SelectMany(d => d.Lines).Where(l => l.PeriodDate >= from && l.PeriodDate <= to && l.Status != LeaseLineStatuses.Cancelled).Sum(l => l.Interest),
					 booked.SelectMany(d => d.Lines).Where(l => l.PeriodDate >= from && l.PeriodDate <= to && l.Status != LeaseLineStatuses.Cancelled).Sum(l => l.Depreciation),
					 booked.SelectMany(d => d.Lines).Where(l => l.PeriodDate >= from && l.PeriodDate <= to && InLedger(l)).Sum(l => l.Interest),
					 booked.SelectMany(d => d.Lines).Where(l => l.PeriodDate >= from && l.PeriodDate <= to && InLedger(l)).Sum(l => l.Depreciation));
				// The year runs to today; the month is the WHOLE month: its lease month is dated the month's last day, so
				// cutting at today said «this month: interest 0.000» on the 16th (live, LS-0001).
				var monthEnd = monthStart.AddMonths(1).AddDays(-1);
				var y = Sum(yearStart, today); var m = Sum(monthStart, monthEnd);
				foreach (var d in booked.Take(25))
				{
					var ly = d.Lines.Where(l => l.PeriodDate >= yearStart && l.PeriodDate <= today && l.Status != LeaseLineStatuses.Cancelled).ToList();
					facts.Add(AskText.Of($"• {Name(d.Lease).Ar}: فائدة {M(ly.Sum(l => l.Interest), dp)}، استهلاك {M(ly.Sum(l => l.Depreciation), dp)}",
						$"• {Name(d.Lease).En}: interest {M(ly.Sum(l => l.Interest), dp)}, depreciation {M(ly.Sum(l => l.Depreciation), dp)}"));
				}
				return (AskText.Of(
					$"من بداية السنة ({D(yearStart)}) حتى اليوم{of}: فائدة {M(y.I, dp)} واستهلاك {M(y.Dep, dp)} بحسب الجدول، رُحّل منها فائدة {M(y.Ip, dp)} واستهلاك {M(y.Dp, dp)}. هذا الشهر (حتى {D(monthEnd)}): فائدة {M(m.I, dp)} واستهلاك {M(m.Dep, dp)}" + (m.Ip == m.I && m.I > 0 ? "، مرحّلة" : m.I > 0 ? "، لم تُرحَّل بعد" : "") + ". "
						+ "الفائدة تنقص كل شهر مع نقص الالتزام، والاستهلاك ثابت بالقسط على مدة العقد.",
					$"From the year's start ({yearStart:yyyy-MM-dd}) to today{ofEn}: interest {M(y.I, dp)} and depreciation {M(y.Dep, dp)} by the schedule, of which interest {M(y.Ip, dp)} and depreciation {M(y.Dp, dp)} are posted. This month (to {monthEnd:yyyy-MM-dd}): interest {M(m.I, dp)} and depreciation {M(m.Dep, dp)}" + (m.Ip == m.I && m.I > 0 ? ", posted" : m.I > 0 ? ", not posted yet" : "") + ". "
						+ "Interest falls every month as the liability falls; depreciation is straight-line over the term."), facts);
			}

			if (AsksDue(question))
			{
				var month = booked.SelectMany(d => d.Lines.Where(l => l.PeriodDate >= monthStart && l.PeriodDate <= new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)))
					.Select(l => (d, l))).ToList();
				var earlier = booked.SelectMany(d => d.Lines.Where(l => l.IsDue && l.PeriodDate < monthStart).Select(l => (d, l))).ToList();
				foreach (var (d, l) in month.Concat(earlier).OrderBy(x => x.l.PeriodDate).Take(30))
				{
					AskText st = l.EntryReversed ? AskText.Of($"رُحّل ثم عُكس قيده ⁦{l.EntryNo}⁩ فلا يُحسب", $"posted, then its entry {l.EntryNo} was reversed, so it does not count")
						: InLedger(l) ? AskText.Of($"رُحّل بالقيد ⁦{l.EntryNo}⁩", $"posted as {l.EntryNo}")
						: l.Status == LeaseLineStatuses.Draft ? AskText.Of($"مسودة ⁦{l.EntryNo}⁩ تنتظر اعتماد رئيس الحسابات", $"draft {l.EntryNo} waiting for the chief accountant")
						: l.Status == LeaseLineStatuses.Failed ? AskText.Of($"فشل: {l.Error}", $"failed: {l.Error}")
						: l.IsDue ? AskText.Of("مستحق لم يُرحَّل", "due, not posted") : AskText.Of("لم يحن بعد", "not due yet");
					facts.Add(AskText.Of($"• {Name(d.Lease).Ar} — {D(l.PeriodDate)} — دفعة {M(l.Payment, dp)}: {st.Ar}", $"• {Name(d.Lease).En} — {l.PeriodDate:yyyy-MM-dd} — payment {M(l.Payment, dp)}: {st.En}"));
				}
				int posted = month.Count(x => InLedger(x.l)), drafts = month.Count(x => x.l.Status == LeaseLineStatuses.Draft);
				int waiting = month.Concat(earlier).Count(x => x.l.IsDue);
				if (month.Count == 0 && earlier.Count == 0)
					return (AskText.Of($"لا شهر إيجار يقع في هذا الشهر{of}.", $"No lease month falls in this month{ofEn}."), facts);
				// Live: «رُحّل منها لا أشهر» — a zero is said as a sentence, and one month by its date.
				string count = month.Count == 1 ? $"شهر إيجار واحد يحين في {D(month[0].l.PeriodDate)}" : $"{PageSay.Ar(month.Count, Months)} على العقود";
				string done = posted == 0 ? (month.Count == 1 ? "لم يُرحَّل بعد" : "لم يُرحَّل منها شيء بعد") : $"رُحّل منها {PageSay.Ar(posted, Months)}";
				return (AskText.Of(
					$"هذا الشهر{of}: {count}، {done}" + (drafts > 0 ? $"، ومسودات تنتظر الاعتماد: {PageSay.Ar(drafts, Months)}" : "") + ". "
						+ (waiting > 0 ? $"مستحق لم يُرحَّل حتى اليوم: {PageSay.Ar(waiting, Months)} — اضغط «تشغيل المستحق الآن»." : "لا شيء مستحق ينتظر الترحيل حتى اليوم."),
					$"This month{ofEn}: {month.Count} lease {(month.Count == 1 ? "month" : "months")}, {posted} posted" + (drafts > 0 ? $", {drafts} draft(s) waiting for approval" : "") + ". "
						+ (waiting > 0 ? $"{waiting} due and not posted up to today — press «Run due now»." : "Nothing due is waiting to be posted.")), facts);
			}

			// THE LIABILITY, AND THE LEDGER AGAINST THE SCHEDULE.
			foreach (var d in booked.OrderByDescending(d => d.ScheduleLiability).Take(25))
				facts.Add(AskText.Of($"• {Name(d.Lease).Ar}: {M(d.ScheduleLiability, dp)} — {Check(d).Ar}", $"• {Name(d.Lease).En}: {M(d.ScheduleLiability, dp)} — {Check(d).En}"));
			int drafted = scope.Count(d => d.Lease.Status == LeaseStatuses.Draft);
			if (booked.Count == 0)
				return (AskText.Of(drafted > 0 ? $"لا عقد مفعّل بعد{of}، فلا التزام في الدفتر. مسودات لم تُفعَّل: {PageSay.Ar(drafted, Leases)}." : $"لا عقد مفعّل{of}، فلا التزام إيجار.",
					drafted > 0 ? $"No lease is active yet{ofEn}, so nothing is in the ledger; {drafted} draft(s) not activated." : $"No lease is active{ofEn}, so there is no lease liability."), facts);
			var off = booked.Where(d => d.LedgerLiability != d.ScheduleLiability).ToList();
			decimal total = booked.Sum(d => d.ScheduleLiability);
			string tail = off.Count == 0 ? "الدفتر يساوي الجدول في " + (booked.Count == 1 ? "العقد." : "كل العقود.")
				: $"الدفتر يختلف عن الجدول في {PageSay.Ar(off.Count, Leases)}: " + string.Join("، ", off.Select(d => Name(d.Lease).Ar)) + " — راجع قيود العقد (قيد عُكس يدويًا أو قيد على حساب الالتزام من خارج العقد).";
			string tailEn = off.Count == 0 ? "The ledger equals the schedule " + (booked.Count == 1 ? "for the lease." : "for every lease.")
				: $"The ledger differs from the schedule on {off.Count} lease(s): " + string.Join(", ", off.Select(d => Name(d.Lease).En)) + " — check the lease's entries (one reversed by hand, or an entry on the liability account from outside the lease).";
			return (AskText.Of(
				(named.Count == 1 ? $"التزام الإيجار الآن{of}: {M(total, dp)}. " : $"التزام الإيجار الآن: {M(total, dp)} على {PageSay.Ar(booked.Count, Leases)}. ") + tail,
				(named.Count == 1 ? $"Lease liability now{ofEn}: {M(total, dp)}. " : $"Lease liability now: {M(total, dp)} across {booked.Count} lease(s). ") + tailEn), facts);
		}

		private async Task<(List<LeaseDetail> All, DateTime YearStart)?> LoadAsync(CancellationToken ct)
		{
			var ctx = await _context.TryGetCurrentAsync(ct);
			if (ctx == null) return null;
			var svc = _sp.GetRequiredService<ILeaseService>();
			var today = DateTime.Today;
			var rows = new List<LeaseRow>();
			for (int page = 1; page <= 3; page++)
			{
				var (r, total) = await svc.ListAsync(ctx.CompanyId, null, page, 100, today);
				rows.AddRange(r);
				if (rows.Count >= total || r.Count == 0) break;
			}
			var all = new List<LeaseDetail>();
			foreach (var r in rows.Where(r => r.Status != LeaseStatuses.Cancelled).Take(80))
				if (await svc.GetAsync(ctx.CompanyId, r.Id, today) is LeaseDetail d) all.Add(d);
			var yearStart = await FiscalCalendar.YearStartAsync(_sp.GetRequiredService<CrossDbContext>(), ctx.CompanyId, today);
			return (all, yearStart);
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var loaded = await LoadAsync(ct);
			if (loaded == null) return PageReport.Refuse(AskRefusal.NoCompany, AskText.Of("لا يوجد سياق شركة لهذا الطلب.", "No company context for this request."));
			var (all, yearStart) = loaded.Value;
			var (spoken, _) = Say(all, null, DateTime.Today, yearStart);
			var booked = all.Where(Booked).ToList();
			int dp = all.Count > 0 ? all[0].Decimals : 2;
			int due = booked.Sum(d => d.DueCount), off = booked.Count(d => d.LedgerLiability != d.ScheduleLiability);
			var findings = new List<PageFinding>();
			if (due > 0) findings.Add(new PageFinding(AskText.Of($"أشهر إيجار مستحقة لم تُرحَّل: {PageSay.Ar(due, Months)} — «تشغيل المستحق الآن».", $"{due} lease month(s) due and not posted — «Run due now».")));
			foreach (var d in booked.Where(d => d.LedgerLiability != d.ScheduleLiability).Take(5))
				findings.Add(new PageFinding(AskText.Of($"{Name(d.Lease).Ar}: {Check(d).Ar}", $"{Name(d.Lease).En}: {Check(d).En}")));
			return new PageReport
			{
				Answered = true,
				Spoken = spoken,
				Figures = new List<PageFigure>
				{
					new("liability", AskText.Of("التزام الإيجار الآن", "Lease liability now"), M(booked.Sum(d => d.ScheduleLiability), dp)),
					new("active", AskText.Of("عقود مفعّلة", "Active leases"), booked.Count(d => d.Lease.Status == LeaseStatuses.Active).ToString(CultureInfo.InvariantCulture)),
					new("due", AskText.Of("أشهر مستحقة", "Months due"), due.ToString(CultureInfo.InvariantCulture), due > 0),
					new("ledgerOff", AskText.Of("الدفتر يختلف عن الجدول", "Ledger differs"), off.ToString(CultureInfo.InvariantCulture), off > 0),
				},
				Findings = findings,
				AtUtc = DateTime.UtcNow,
				Provenance = new AskProvenance
				{
					CompanyId = scope.CompanyId,
					Sources = new[] { "Leases", "LeaseScheduleLines", "JournalEntries", "JournalEntryLines" },
					Authority = EntityRegistry.ScopeAccounting + ":read",
				},
			};
		}

		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			var loaded = await LoadAsync(ct);
			if (loaded == null) return null;
			var (all, yearStart) = loaded.Value;
			var (spoken, facts) = Say(all, question, DateTime.Today, yearStart);
			bool ar = AccSay.IsAr;
			return new PageAnswer { Answered = true, Spoken = spoken, Facts = facts.Select(f => ar ? f.Ar : f.En).ToList() };
		}
	}
}
