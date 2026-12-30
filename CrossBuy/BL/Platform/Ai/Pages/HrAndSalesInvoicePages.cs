using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THREE SUBJECTS THAT HAD NO SCREEN TO ANSWER THEM (owner 2026-12-29, «كمل»).
	//
	// Measured on fresh questions, «كم موظف عندنا؟», «كم إجمالي الرواتب هذا الشهر؟», «مين الموظفين الغايبين
	// النهاردة؟» and «كم فاتورة مبيعات اليوم؟» were sent by the screen chooser to the nearest screen it had
	// (my leaves, the executive dashboard, the ward, receipts), because nothing declared these subjects.
	// Each page below reads only what its own screen lists, under that screen's own permission:
	//   employees + today's attendance — Admin › Employees / Attendance, HR "read";
	//   payslip totals                 — Accounting › Payslips, HR "payroll-view" (totals only, no person's pay);
	//   sales invoices                 — Accounting › Sales invoices, Accounting "read".
	// =================================================================================================

	internal static class PageText
	{
		public static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		public static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);
		public static bool Has(string? q, params string[] stems)
		{
			var folded = ArabicText.Fold(q ?? "").ToLowerInvariant();
			return stems.Any(s => folded.Contains(ArabicText.Fold(s).ToLowerInvariant(), StringComparison.Ordinal));
		}
	}

	public sealed class HrEmployeesPage : IPageAi
	{
		public const string PageKey = "hr.employees";
		private readonly IServiceProvider _sp;
		public HrEmployeesPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHr;
		public string Action => HrActions.Read;
		public AskText Title => AskText.Of("الموظفون والحضور", "Employees and attendance");
		private static Screen Me => Screen.At("Admin", "EmployeesList");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.HrEmployees };

		private sealed record Today(int Active, int Inactive, int Recorded, int Present, int Late, int Absent, int OnLeave,
			List<(int Id, string Name, string? NameEn, string? Photo, string Status, int LateMinutes)> Marked);

		private async Task<Today> ReadAsync(int companyId, CancellationToken ct)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var staff = await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId)
				.GroupBy(e => e.IsActive).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
			var day = DateTime.Today;
			var marks = await (from a in db.AttendanceRecords.AsNoTracking()
							   where a.CompanyID == companyId && a.WorkDate == day
							   join e in db.Employee.AsNoTracking() on a.EmployeeID equals e.ID
							   where e.EmpCompanyID == companyId
							   select new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage, a.Status, a.LateMinutes })
							  .ToListAsync(ct);
			int Count(params string[] s) => marks.Count(m => s.Contains(m.Status, StringComparer.OrdinalIgnoreCase));
			return new Today(
				staff.Where(s => s.Key).Sum(s => s.Count), staff.Where(s => !s.Key).Sum(s => s.Count),
				marks.Select(m => m.ID).Distinct().Count(), Count("Present", "Late"), Count("Late"), Count("Absent"), Count("Leave"),
				marks.Select(m => (m.ID, m.FullName ?? "", m.FullNameEn, EmployeePhotos.Web(m.ProfileImage), m.Status ?? "", m.LateMinutes)).ToList());
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var t = await ReadAsync(scope.CompanyId, ct);
			string N(int v) => PageText.N(v);
			var attendanceAr = t.Recorded == 0
				? "لا سجلات حضور لليوم بعد."
				: $"حضور اليوم: سُجِّل {N(t.Recorded)}، الحاضرون {N(t.Present)} (المتأخرون منهم {N(t.Late)})، الغائبون {N(t.Absent)}، في إجازة {N(t.OnLeave)}.";
			var attendanceEn = t.Recorded == 0
				? "No attendance is recorded for today yet."
				: $"Today: {N(t.Recorded)} recorded — {N(t.Present)} present ({N(t.Late)} late), {N(t.Absent)} absent, {N(t.OnLeave)} on leave.";
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of($"عدد الموظفين النشطين: {N(t.Active)}، وغير النشطين: {N(t.Inactive)}. {attendanceAr}",
					$"{N(t.Active)} active employee(s), {N(t.Inactive)} inactive. {attendanceEn}"),
				Figures = new List<PageFigure>
				{
					new("active", AskText.Of("الموظفون النشطون", "Active employees"), N(t.Active)),
					new("absent", AskText.Of("الغائبون اليوم", "Absent today"), N(t.Absent), t.Absent > 0),
					new("late", AskText.Of("المتأخرون اليوم", "Late today"), N(t.Late)),
					new("unrecorded", AskText.Of("بلا تسجيل حضور اليوم", "No attendance mark today"), N(Math.Max(0, t.Active - t.Recorded))),
				},
			};
		}

		/// Who is absent or late today, by name. Anything else about employees is the report (said by the caller).
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			if (!PageText.Has(question, "غياب", "غايب", "غائب", "متاخر", "حضور", "مجاش", "absent", "late", "attendance")) return null;
			var t = await ReadAsync(scope.CompanyId, ct);
			bool ar = PageText.IsAr;
			bool late = PageText.Has(question, "متاخر", "late");
			var who = t.Marked.Where(m => late ? m.LateMinutes > 0 || m.Status == "Late" : m.Status == "Absent").ToList();
			string N(int v) => PageText.N(v);
			var spoken = t.Recorded == 0
				? AskText.Of("لا سجلات حضور لليوم بعد، فلا أستطيع أن أقول من غاب.", "No attendance is recorded for today yet, so I cannot say who is absent.")
				: late
					? AskText.Of($"المتأخرون اليوم: {N(who.Count)} من {N(t.Recorded)} مسجَّلين.", $"{N(who.Count)} late today, of {N(t.Recorded)} recorded.")
					: AskText.Of($"الغائبون اليوم: {N(who.Count)} من {N(t.Recorded)} مسجَّلين. لم يُسجَّل حضور {N(Math.Max(0, t.Active - t.Recorded))} موظفًا نشطًا.",
						$"{N(who.Count)} absent today, of {N(t.Recorded)} recorded. {N(Math.Max(0, t.Active - t.Recorded))} active employee(s) have no mark.");
			return new PageAnswer
			{
				Answered = true,
				Page = Page,
				Spoken = spoken,
				People = who.Take(40).Select(m => new PagePerson(ar || string.IsNullOrWhiteSpace(m.NameEn) ? m.Name : m.NameEn!,
					late ? (ar ? $"متأخر {N(m.LateMinutes)} دقيقة" : $"{N(m.LateMinutes)} min late") : (ar ? "غائب" : "Absent"),
					m.Photo, null)).ToList(),
			};
		}
	}

	public sealed class HrPayrollPage : IPageAi
	{
		public const string PageKey = "hr.payroll";
		private readonly IServiceProvider _sp;
		public HrPayrollPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHr;
		/// The payslips screen's own gate (AccountingController.Payslips asks HR payroll-view).
		public string Action => HrActions.PayrollView;
		public AskText Title => AskText.Of("الرواتب وكشوفها", "Payroll and payslips");
		private static Screen Me => Screen.At("Accounting", "Payslips");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.HrPayroll };

		public Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default) =>
			HrPayrollPeriod.AnswerAsync(_sp.GetRequiredService<CrossDbContext>(), question, scope.CompanyId, ct);

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var months = await db.Payslips.AsNoTracking()
				.Where(p => p.CompanyID == scope.CompanyId && p.ReversedAt == null)
				.GroupBy(p => new { p.Year, p.Month })
				.Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count(), Gross = g.Sum(x => x.GrossEarnings), Net = g.Sum(x => x.Net) })
				.OrderByDescending(g => g.Year).ThenByDescending(g => g.Month).Take(2).ToListAsync(ct);
			string N(int v) => PageText.N(v);
			if (months.Count == 0)
				return new PageReport { Answered = true, Spoken = AskText.Of("لا كشوف رواتب مرحَّلة بعد.", "No payroll has been posted yet.") };

			var last = months[0];
			var period = $"{N(last.Year)}/{last.Month:00}";
			bool thisMonth = last.Year == DateTime.Today.Year && last.Month == DateTime.Today.Month;
			var lead = thisMonth
				? AskText.Of($"رواتب هذا الشهر ({period}): {N(last.Count)} قسيمة، الإجمالي {PageText.Money(last.Gross)} والصافي {PageText.Money(last.Net)}.",
					$"This month's payroll ({period}): {N(last.Count)} payslip(s), gross {PageText.Money(last.Gross)}, net {PageText.Money(last.Net)}.")
				: AskText.Of($"لم تُرحَّل رواتب هذا الشهر بعد. آخر شهر مرحَّل {period}: {N(last.Count)} قسيمة، الإجمالي {PageText.Money(last.Gross)} والصافي {PageText.Money(last.Net)}.",
					$"This month's payroll is not posted yet. Last posted month {period}: {N(last.Count)} payslip(s), gross {PageText.Money(last.Gross)}, net {PageText.Money(last.Net)}.");
			return new PageReport
			{
				Answered = true,
				Spoken = lead,
				Figures = new List<PageFigure>
				{
					new("period", AskText.Of("آخر شهر مرحَّل", "Last posted month"), period),
					new("gross", AskText.Of("إجمالي الاستحقاق", "Gross"), PageText.Money(last.Gross)),
					new("net", AskText.Of("صافي الرواتب", "Net pay"), PageText.Money(last.Net)),
					new("deductions", AskText.Of("الاستقطاعات", "Deductions"), PageText.Money(last.Gross - last.Net)),
				},
			};
		}
	}

	internal static class HrPayrollPeriod
	{
		/// <summary>Payroll for the months the question names (AskPeriod); null when it names none.</summary>
		/// <remarks>
		/// «كم صافي رواتب شهر نوفمبر؟» was answered with whichever month was posted last (live 2026-12-30). Payslips are
		/// kept by year and month, so a period is read as the months it touches — «الشهر الماضي» is one month, «هذه السنة»
		/// each posted month this year, «اليوم» the current month.
		/// </remarks>
		public static async Task<PageAnswer?> AnswerAsync(CrossDbContext db, string question, int companyId, CancellationToken ct)
		{
			// ONLY ABOUT THIS SCREEN'S OWN SUBJECT (live 2026-12-30: «كم صافي المرتبات الشهر اللي فات؟» was answered by the
			// payments screen, because the sentence named a period). A period alone claims nothing; the sentence must also
			// name what this screen holds, or the page stays silent and the next reading / report has it.
			if (!PageText.Has(question, "رواتب", "راتب", "مرتب", "قسيم", "قسائم", "payroll", "salar", "payslip", "wage")) return null;
			var period = AskPeriod.Read(question, DateTime.Today);
			if (period == null) return null;
			int from = period.From.Year * 100 + period.From.Month, to = period.To.Year * 100 + period.To.Month;
			var months = await db.Payslips.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.ReversedAt == null && p.Year * 100 + p.Month >= from && p.Year * 100 + p.Month <= to)
				.GroupBy(p => new { p.Year, p.Month })
				.Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count(), Gross = g.Sum(x => x.GrossEarnings), Net = g.Sum(x => x.Net) })
				.OrderBy(g => g.Year).ThenBy(g => g.Month).ToListAsync(ct);
			string N(int v) => PageText.N(v);
			string M(decimal v) => PageText.Money(v);
			if (months.Count == 0)
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of($"لا توجد كشوف رواتب مرحَّلة عن {period.Label.Ar}.", $"No payroll is posted for {period.Label.En}."),
				};
			int count = months.Sum(m => m.Count);
			decimal gross = months.Sum(m => m.Gross), net = months.Sum(m => m.Net);
			return new PageAnswer
			{
				Answered = true,
				Spoken = AskText.Of(
					$"رواتب {period.Label.Ar}: {N(count)} قسيمة، الإجمالي ⁦{M(gross)}⁩ والصافي ⁦{M(net)}⁩.",
					$"Payroll for {period.Label.En}: {N(count)} payslip(s), gross {M(gross)}, net {M(net)}."),
				Facts = months.Count < 2 ? Array.Empty<string>()
					: months.Select(m => $"- ⁦{N(m.Year)}/{m.Month:00}⁩: {N(m.Count)} — {M(m.Gross)} / {M(m.Net)}").ToList(),
			};
		}
	}

	public sealed class AccSalesInvoicesPage : IPageAi
	{
		public const string PageKey = "acc.salesinvoices";
		private readonly IServiceProvider _sp;
		public AccSalesInvoicesPage(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read`, as the sales-invoice list itself.
		public string Action => "read";
		public AskText Title => AskText.Of("فواتير المبيعات", "Sales invoices");
		private static Screen Me => Screen.At("Accounting", "SalesInvoices");
		public AskText Where => Me.Where;
		public string Url => Me.Url;
		public IReadOnlyCollection<string> Subjects => new[] { AskVocabulary.SalesInvoices };

		/// <summary>Posted sales invoices in the period the question names (AskPeriod); null when it names none.</summary>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			// ONLY ABOUT THIS SCREEN'S OWN SUBJECT (live 2026-12-30: «كم صافي المرتبات الشهر اللي فات؟» was answered by the
			// payments screen, because the sentence named a period). A period alone claims nothing; the sentence must also
			// name what this screen holds, or the page stays silent and the next reading / report has it.
			if (!PageText.Has(question, "فاتور", "فواتير", "مبيعات", "مبيع", "بعنا", "invoice", "sales", "sold", "billed")) return null;
			var period = AskPeriod.Read(question, DateTime.Today);
			if (period == null) return null;
			var db = _sp.GetRequiredService<CrossDbContext>();
			DateTime start = period.From, until = period.Until;
			var rows = await (from i in db.SalesInvoices.AsNoTracking()
							  where i.CompanyID == scope.CompanyId && i.Status == "Posted" && i.InvoiceDate >= start && i.InvoiceDate < until
							  join c in db.Customers.AsNoTracking() on i.CustomerId equals c.ID into cj
							  from c in cj.DefaultIfEmpty()
							  orderby i.InvoiceDate descending, i.ID descending
							  select new { i.InvoiceNo, i.InvoiceDate, Amount = i.GrandTotalBase ?? i.GrandTotal,
								  Name = i.CustomerNameOverride ?? (c == null ? "" : c.Name), NameEn = c == null ? null : c.NameEn })
							 .ToListAsync(ct);
			string M(decimal v) => PageText.Money(v);
			bool ar = PageText.IsAr;
			return new PageAnswer
			{
				Answered = true,
				Spoken = rows.Count == 0
					? AskText.Of($"لا توجد فواتير مبيعات مرحَّلة خلال {period.Label.Ar}.", $"No posted sales invoices for {period.Label.En}.")
					: AskText.Of($"فواتير المبيعات المرحَّلة خلال {period.Label.Ar}: {PageText.N(rows.Count)}، بإجمالي ⁦{M(rows.Sum(i => i.Amount))}⁩.",
						$"{PageText.N(rows.Count)} posted sales invoice(s) for {period.Label.En}, totalling {M(rows.Sum(i => i.Amount))}."),
				Facts = rows.Take(8).Select(i => ar
					? $"- ⁦{i.InvoiceNo}⁩ — {i.Name} — ⁦{M(i.Amount)}⁩ (⁦{i.InvoiceDate:yyyy-MM-dd}⁩)"
					: $"- {i.InvoiceNo} — {(string.IsNullOrWhiteSpace(i.NameEn) ? i.Name : i.NameEn)} — {M(i.Amount)} ({i.InvoiceDate:yyyy-MM-dd})").ToList(),
			};
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var db = _sp.GetRequiredService<CrossDbContext>();
			var today = DateTime.Today;
			var since = new DateTime(today.Year, today.Month, 1);
			// Posted only, in the base currency — a sum across currencies in document amounts is not a number.
			var month = await (from i in db.SalesInvoices.AsNoTracking()
							   where i.CompanyID == scope.CompanyId && i.Status == "Posted" && i.InvoiceDate >= since
							   join c in db.Customers.AsNoTracking() on i.CustomerId equals c.ID into cj
							   from c in cj.DefaultIfEmpty()
							   orderby i.InvoiceDate descending, i.ID descending
							   select new { i.InvoiceNo, i.InvoiceDate, Amount = i.GrandTotalBase ?? i.GrandTotal,
								   Name = i.CustomerNameOverride ?? (c == null ? "" : c.Name), NameEn = c == null ? null : c.NameEn })
							  .ToListAsync(ct);
			var drafts = await db.SalesInvoices.AsNoTracking().CountAsync(i => i.CompanyID == scope.CompanyId && i.Status == "Draft", ct);
			var todays = month.Where(i => i.InvoiceDate.Date == today).ToList();
			var last = await db.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == scope.CompanyId && i.Status == "Posted")
				.MaxAsync(i => (DateTime?)i.InvoiceDate, ct);
			string N(int v) => PageText.N(v);
			string M(decimal v) => PageText.Money(v);

			var todayAr = todays.Count == 0 ? "لا فواتير مبيعات مرحَّلة اليوم" : $"اليوم: {N(todays.Count)} فاتورة بإجمالي {M(todays.Sum(i => i.Amount))}";
			var todayEn = todays.Count == 0 ? "No posted sales invoices today" : $"Today: {N(todays.Count)} invoice(s) totalling {M(todays.Sum(i => i.Amount))}";
			var lastAr = todays.Count == 0 && last != null ? $" (آخر فاتورة بتاريخ ⁦{last:yyyy-MM-dd}⁩)" : "";
			var lastEn = todays.Count == 0 && last != null ? $" (last one dated {last:yyyy-MM-dd})" : "";
			return new PageReport
			{
				Answered = true,
				Spoken = AskText.Of(
					$"{todayAr}{lastAr}. هذا الشهر: {N(month.Count)} فاتورة بإجمالي {M(month.Sum(i => i.Amount))}. المسودات غير المرحَّلة: {N(drafts)}.",
					$"{todayEn}{lastEn}. This month: {N(month.Count)} invoice(s) totalling {M(month.Sum(i => i.Amount))}. Unposted drafts: {N(drafts)}."),
				Figures = new List<PageFigure>
				{
					new("today", AskText.Of("فواتير اليوم", "Invoices today"), N(todays.Count)),
					new("month", AskText.Of("فواتير هذا الشهر", "Invoices this month"), N(month.Count)),
					new("monthTotal", AskText.Of("إجماليها", "Their total"), M(month.Sum(i => i.Amount))),
					new("drafts", AskText.Of("مسودات", "Drafts"), N(drafts), drafts > 0),
				},
				Findings = month.Take(5).Select(i => new PageFinding(AskText.Of(
					$"⁦{i.InvoiceNo}⁩ — {i.Name} — ⁦{M(i.Amount)}⁩ (⁦{i.InvoiceDate:yyyy-MM-dd}⁩)",
					$"{i.InvoiceNo} — {(string.IsNullOrWhiteSpace(i.NameEn) ? i.Name : i.NameEn)} — {M(i.Amount)} ({i.InvoiceDate:yyyy-MM-dd})"), false)).ToList(),
			};
		}
	}
}
