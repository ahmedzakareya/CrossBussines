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
	// THE RECEIPT AND PAYMENT VOUCHER SCREENS, read aloud.
	//
	// Each reads only its own table (Receipts / Payments), for this company and this month, exactly as
	// the screen's own list is filtered — so the assistant cannot say a figure the screen does not hold.
	// The money is the BASE amount the voucher posted (AmountBase, falling back to Amount for a voucher
	// in the functional currency), because a sum across currencies in document amounts is not a number.
	// =================================================================================================
	public abstract class AccountingMoneyPageBase : IPageAi
	{
		protected readonly IServiceProvider Sp;
		protected AccountingMoneyPageBase(IServiceProvider sp) => Sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public abstract string Page { get; }
		public string Module => EntityRegistry.ScopeAccounting;
		/// Accounting `read` — open to every employee of a configured company, as the screen is.
		public string Action => "read";
		public abstract AskText Title { get; }
		protected abstract Screen Me { get; }
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		protected static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		protected static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
		protected static string Money(decimal v) => v.ToString("#,0.###", CultureInfo.InvariantCulture);

		/// (number, date, party, base amount) for this month's vouchers, newest first.
		protected abstract Task<List<(string No, DateTime Date, string Party, decimal Amount)>> MonthAsync(
			CrossDbContext db, int companyId, DateTime since, CancellationToken ct);
		protected abstract AskText Lead(int count, string total);
		protected abstract AskText None { get; }
		/// «سندات القبض» / "receipts": the noun a period answer is said with.
		protected abstract AskText Noun { get; }
		/// «سندات قبض»: the same noun without the article, for "there are none".
		protected abstract string Indefinite { get; }
		/// Words that name this screen's subject; a period answer needs one of them in the sentence.
		protected abstract string[] SubjectWords { get; }

		/// <summary>THE PERIOD THE QUESTION NAMES, when it names one (AskPeriod); otherwise the report's month.</summary>
		/// <remarks>
		/// Measured live 2026-12-30: «ما سندات القبض هذا الأسبوع؟» and «ما المدفوعات التي صرفناها اليوم؟» were answered
		/// with the whole month. The same rows, the same base amounts, cut to the days the person said, and the period
		/// named in the reply so a reader sees which stretch the figure covers.
		/// </remarks>
		public async Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
		{
			// ONLY ABOUT THIS SCREEN'S OWN SUBJECT (live 2026-12-30: «كم صافي المرتبات الشهر اللي فات؟» was answered by the
			// payments screen, because the sentence named a period). A period alone claims nothing; the sentence must also
			// name what this screen holds, or the page stays silent and the next reading / report has it.
			if (!PageText.Has(question, SubjectWords)) return null;
			var period = AskPeriod.Read(question, DateTime.Today);
			if (period == null) return null;
			var rows = (await MonthAsync(Sp.GetRequiredService<CrossDbContext>(), scope.CompanyId, period.From, ct))
				.Where(r => period.Holds(r.Date)).ToList();
			var total = Money(rows.Sum(r => r.Amount));
			var spoken = rows.Count == 0
				? AskText.Of($"لا توجد {Indefinite} خلال {period.Label.Ar}.", $"No {Noun.En} for {period.Label.En}.")
				: AskText.Of($"عدد {Noun.Ar} خلال {period.Label.Ar}: {N(rows.Count)}، وإجماليها ⁦{total}⁩.",
					$"{N(rows.Count)} {Noun.En} for {period.Label.En}, totalling {total}.");
			bool ar = IsAr;
			return new PageAnswer
			{
				Answered = true,
				Spoken = spoken,
				Facts = rows.Take(8).Select(r => ar
					? $"- ⁦{r.No}⁩ — {r.Party} — ⁦{Money(r.Amount)}⁩ (⁦{r.Date:yyyy-MM-dd}⁩)"
					: $"- {r.No} — {r.Party} — {Money(r.Amount)} ({r.Date:yyyy-MM-dd})").ToList(),
			};
		}

		public async Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
		{
			var since = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
			var rows = await MonthAsync(Sp.GetRequiredService<CrossDbContext>(), scope.CompanyId, since, ct);
			var total = rows.Sum(r => r.Amount);

			return new PageReport
			{
				Answered = true,
				Spoken = rows.Count == 0 ? None : Lead(rows.Count, Money(total)),
				Figures = new List<PageFigure>
				{
					new("count", AskText.Of("سندات هذا الشهر", "Vouchers this month"), N(rows.Count)),
					new("total", AskText.Of("إجماليها", "Their total"), Money(total)),
				},
				Findings = rows.Take(5).Select(r => new PageFinding(AskText.Of(
					// number and date isolated left-to-right: bare in an Arabic line the date was drawn «09-12-2026»
					$"⁦{r.No}⁩ — {r.Party} — ⁦{Money(r.Amount)}⁩ (⁦{r.Date:yyyy-MM-dd}⁩)",
					$"{r.No} — {r.Party} — {Money(r.Amount)} ({r.Date:yyyy-MM-dd})"))).ToList(),
			};
		}
	}

	public sealed class AccReceiptsPage : AccountingMoneyPageBase
	{
		public const string PageKey = "acc.receipts";
		public AccReceiptsPage(IServiceProvider sp) : base(sp) { }
		public override string Page => PageKey;
		public override AskText Title => AskText.Of("سندات القبض", "Receipts");
		protected override Screen Me => Screen.At("Accounting", "Receipts");

		protected override async Task<List<(string No, DateTime Date, string Party, decimal Amount)>> MonthAsync(
			CrossDbContext db, int companyId, DateTime since, CancellationToken ct)
		{
			bool ar = IsAr;
			var rows = await (from r in db.Receipts.AsNoTracking()
							  where r.CompanyID == companyId && r.ReceiptDate >= since
							  join c in db.Customers.AsNoTracking() on r.CustomerId equals (int?)c.ID into cj
							  from c in cj.DefaultIfEmpty()
							  orderby r.ReceiptDate descending, r.ID descending
							  select new { r.ReceiptNo, r.ReceiptDate, Name = c == null ? "" : c.Name, NameEn = c == null ? null : c.NameEn, Amt = r.AmountBase ?? r.Amount })
							 .ToListAsync(ct);
			return rows.Select(x => (x.ReceiptNo ?? "", x.ReceiptDate, ar || string.IsNullOrWhiteSpace(x.NameEn) ? x.Name : x.NameEn!, x.Amt)).ToList();
		}

		protected override AskText Lead(int count, string total) => AskText.Of(
			$"سندات القبض هذا الشهر: {N(count)}، إجماليها {total}.", $"{N(count)} receipt(s) this month, totalling {total}.");
		protected override AskText None => AskText.Of("لا سندات قبض هذا الشهر بعد.", "No receipts this month yet.");
		protected override AskText Noun => AskText.Of("سندات القبض", "receipt(s)");
		protected override string Indefinite => "سندات قبض";
		protected override string[] SubjectWords => new[] { "قبض", "مقبوض", "استلم", "تحصيل", "حصلنا", "حصّلنا", "receipt", "received", "collected" };
	}

	public sealed class AccPaymentsPage : AccountingMoneyPageBase
	{
		public const string PageKey = "acc.payments";
		public AccPaymentsPage(IServiceProvider sp) : base(sp) { }
		public override string Page => PageKey;
		public override AskText Title => AskText.Of("سندات الدفع", "Payments");
		protected override Screen Me => Screen.At("Accounting", "Payments");

		protected override async Task<List<(string No, DateTime Date, string Party, decimal Amount)>> MonthAsync(
			CrossDbContext db, int companyId, DateTime since, CancellationToken ct)
		{
			bool ar = IsAr;
			var rows = await (from p in db.Payments.AsNoTracking()
							  where p.CompanyID == companyId && p.PaymentDate >= since
							  join v in db.Vendors.AsNoTracking() on p.VendorId equals (int?)v.ID into vj
							  from v in vj.DefaultIfEmpty()
							  orderby p.PaymentDate descending, p.ID descending
							  select new { p.PaymentNo, p.PaymentDate, Name = v == null ? "" : v.Name, NameEn = v == null ? null : v.NameEn, Amt = p.AmountBase ?? p.Amount })
							 .ToListAsync(ct);
			return rows.Select(x => (x.PaymentNo ?? "", x.PaymentDate, ar || string.IsNullOrWhiteSpace(x.NameEn) ? x.Name : x.NameEn!, x.Amt)).ToList();
		}

		protected override AskText Lead(int count, string total) => AskText.Of(
			$"سندات الدفع هذا الشهر: {N(count)}، إجماليها {total}.", $"{N(count)} payment(s) this month, totalling {total}.");
		protected override AskText None => AskText.Of("لا سندات دفع هذا الشهر بعد.", "No payments this month yet.");
		protected override AskText Noun => AskText.Of("سندات الدفع", "payment(s)");
		protected override string Indefinite => "سندات دفع";
		protected override string[] SubjectWords => new[] { "دفع", "مدفوع", "صرف", "سداد", "سددنا", "payment", "paid", "pay out", "disburse" };
	}
}
