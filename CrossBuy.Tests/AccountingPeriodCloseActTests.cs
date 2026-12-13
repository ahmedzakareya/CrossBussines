using System;
using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
	/// The month-close act reads WHICH month; whether it may close is the period-control service's
	/// question, and its own tests answer it.
	public class AccountingPeriodCloseActTests
	{
		[Theory]
		[InlineData("اقفل شهر نوفمبر", 11)]
		[InlineData("اقفل الشهر لنوفمبر", 11)]
		[InlineData("close the period for march", 3)]
		[InlineData("اقفل شهر ١١", 11)]
		[InlineData("close period 4", 4)]
		[InlineData("اقفل الشهر الماضي", -1)]
		[InlineData("سكر الشهر اللي فات", -1)]
		[InlineData("close last month", -1)]
		[InlineData("اقفل الشهر المحاسبي", null)]
		public void The_month_is_read_from_the_sentence(string text, int? month) => Assert.Equal(month, AccPeriodCloseAction.MonthIn(text));

		private static List<FiscalPeriodRow> Year(int year, params (int month, string status)[] statuses) =>
			Enumerable.Range(1, 12).Select(m => new FiscalPeriodRow
			{
				Id = year * 100 + m, PeriodNo = m, YearName = year.ToString(),
				StartDate = new DateTime(year, m, 1), EndDate = new DateTime(year, m, 1).AddMonths(1).AddDays(-1),
				Status = statuses.FirstOrDefault(s => s.month == m).status ?? AccountingPeriodStatuses.Open,
			}).ToList();

		[Fact]
		public void Nothing_named_means_the_oldest_ended_month_that_is_not_closed()
		{
			var rows = Year(2026, Enumerable.Range(1, 8).Select(m => (m, AccountingPeriodStatuses.Closed)).ToArray());
			var (pick, _) = AccPeriodCloseAction.Choose("اقفل الشهر المحاسبي", rows, new DateTime(2026, 12, 13));
			Assert.Equal(9, pick!.PeriodNo);   // Jan–Aug closed: September is the oldest open month that has ended

			var all = Year(2026, Enumerable.Range(1, 11).Select(m => (m, AccountingPeriodStatuses.Closed)).ToArray());
			var (none, why) = AccPeriodCloseAction.Choose("اقفل الشهر المحاسبي", all, new DateTime(2026, 12, 13));
			Assert.Null(none);
			Assert.NotNull(why);
		}

		[Fact]
		public void A_named_month_is_the_most_recent_one_that_has_started()
		{
			var rows = Year(2025).Concat(Year(2026)).ToList();
			Assert.Equal(new DateTime(2026, 11, 1), AccPeriodCloseAction.Choose("اقفل شهر نوفمبر", rows, new DateTime(2026, 12, 13)).Pick!.StartDate);
			Assert.Equal(new DateTime(2026, 11, 1), AccPeriodCloseAction.Choose("close last month", rows, new DateTime(2026, 12, 13)).Pick!.StartDate);
			// A pressed choice names the period exactly; a period of another company is not found.
			Assert.Equal(202603, AccPeriodCloseAction.Choose("اقفل الشهر _p202603", rows, new DateTime(2026, 12, 13)).Pick!.Id);
			Assert.Null(AccPeriodCloseAction.Choose("اقفل الشهر _p999", rows, new DateTime(2026, 12, 13)).Pick);
		}

		[Theory]
		[InlineData("اقفل الشهر المحاسبي")]
		[InlineData("close the month")]
		[InlineData("اغلق الفترة المالية")]
		public void The_sentence_reaches_the_act(string text)
		{
			var acts = PageAiInstances.All<IPageAction>();
			var named = ActNaming.Pick(text, acts.Select(a => ActNaming.Candidate.Of(a)));
			Assert.True(ActNaming.IsAnInstruction(named, text));
			Assert.Equal("acc.period.close", named.Key);
		}

		[Theory]
		[InlineData("اقفل فاتورة سالم")]
		[InlineData("كم شهر مقفل؟")]
		public void A_bill_or_a_question_does_not(string text)
		{
			var acts = PageAiInstances.All<IPageAction>();
			var named = ActNaming.Pick(text, acts.Select(a => ActNaming.Candidate.Of(a)));
			Assert.False(ActNaming.IsAnInstruction(named, text) && named.Key == "acc.period.close");
		}
	}
}
