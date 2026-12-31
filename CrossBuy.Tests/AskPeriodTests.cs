using System;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
	// THE QUESTION'S OWN PERIOD (2026-12-30): «ما سندات القبض هذا الأسبوع؟» was answered with the month. Each phrase,
	// in Fusha, Egyptian, Gulf and English, reads as the stretch of days it says — and a sentence with none reads null.
	public class AskPeriodTests
	{
		private static readonly DateTime Today = new(2026, 12, 30);

		[Theory]
		[InlineData("كم فاتورة مبيعات اليوم؟", "2026-12-30", "2026-12-30")]
		[InlineData("فيه سند قبض اتعمل النهارده؟", "2026-12-30", "2026-12-30")]
		[InlineData("كم دفعة استلمناها امبارح؟", "2026-12-29", "2026-12-29")]
		[InlineData("ما مبيعات أول امبارح؟", "2026-12-28", "2026-12-28")]
		[InlineData("ما سندات القبض هذا الأسبوع؟", "2026-12-24", "2026-12-30")]
		[InlineData("كم صرفنا للموردين الأسبوع الماضي؟", "2026-12-17", "2026-12-23")]
		[InlineData("كم دفعنا للموردين هذا الشهر؟", "2026-12-01", "2026-12-30")]
		[InlineData("كم صافي المرتبات الشهر اللي فات؟", "2026-11-01", "2026-11-30")]
		[InlineData("كم صافي رواتب شهر نوفمبر؟", "2026-11-01", "2026-11-30")]
		[InlineData("what was the total payroll last month?", "2026-11-01", "2026-11-30")]
		[InlineData("كم صافي الربح هذه السنة؟", "2026-01-01", "2026-12-30")]
		[InlineData("مبيعات السنة اللي فاتت", "2025-01-01", "2025-12-31")]
		[InlineData("invoices in March", "2026-03-01", "2026-03-31")]
		[InlineData("وش المبيعات بالشهر الماضي؟", "2026-11-01", "2026-11-30")]
		public void A_named_period_reads_as_its_days(string said, string from, string to)
		{
			var p = AskPeriod.Read(said, Today);
			Assert.NotNull(p);
			Assert.Equal((DateTime.Parse(from), DateTime.Parse(to)), (p!.From, p.To));
		}

		[Theory]
		[InlineData("ما القيود اليومية غير المرحلة؟")]          // «اليومية» is the journal, not "today"
		[InlineData("كم موظف عندنا؟")]
		[InlineData("may I see the receipts?")]                 // permission, not the month
		[InlineData("")]
		public void A_sentence_with_no_period_reads_null(string said) => Assert.Null(AskPeriod.Read(said, Today));

		// A PERIOD ALONE CLAIMS NOTHING (live 2026-12-30): «كم صافي المرتبات الشهر اللي فات؟» was answered by the payments
		// screen. A screen whose subject the sentence does not name stays silent — before it reads a single row.
		[Theory]
		[InlineData("كم صافي المرتبات الشهر اللي فات؟")]
		[InlineData("كم صفقة متوقع تتقفل الشهر ده؟")]
		public async Task A_screen_whose_subject_is_not_named_says_nothing_for_a_period(string said)
		{
			var none = new ServiceCollection().BuildServiceProvider();
			var scope = new AskScope { CompanyId = 1 };
			Assert.Null(await new AccPaymentsPage(none).AnswerAsync(said, scope));
			Assert.Null(await new AccReceiptsPage(none).AnswerAsync(said, scope));
			Assert.Null(await new AccSalesInvoicesPage(none).AnswerAsync(said, scope));
		}

		// THE JOURNAL SCREEN ANSWERS ITS OWN ANGLES: a question that names no entries claims nothing and never reads;
		// a question about drafts / the latest entry / entries in a period does read (the empty provider has no
		// database, so reaching it throws — which is the proof the branch was taken).
		[Theory]
		[InlineData("كم صافي المرتبات الشهر اللي فات؟", false)]
		[InlineData("كم قيد سجل؟", false)]
		[InlineData("ما القيود اليومية غير المرحلة؟", true)]
		[InlineData("فيه قيود لسه مسودة؟", true)]
		[InlineData("ما آخر قيد يومية رُحِّل؟", true)]
		[InlineData("كم قيد سجل الأسبوع الماضي؟", true)]
		[InlineData("show unposted journal entries", true)]
		public async Task The_journal_screen_reads_only_for_its_own_angles(string said, bool reads)
		{
			var page = new AccJournalsPage(new ServiceCollection().BuildServiceProvider());
			var scope = new AskScope { CompanyId = 1 };
			if (reads) await Assert.ThrowsAsync<InvalidOperationException>(() => page.AnswerAsync(said, scope));
			else Assert.Null(await page.AnswerAsync(said, scope));
		}

		[Fact]
		public void A_month_not_yet_come_is_last_years()
		{
			var p = AskPeriod.Read("رواتب ديسمبر", new DateTime(2026, 3, 10));
			Assert.Equal(new DateTime(2025, 12, 1), p!.From);
			Assert.Equal(new DateTime(2025, 12, 31), p.To);
		}
	}
}
