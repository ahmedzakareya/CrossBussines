using System;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// The days a leave sentence names. Today is pinned to Wednesday 2026-12-09 so every expectation is a
	// fixed date. The rule under test is "nothing is guessed": a sentence with no day gives no start.
	public class HrLeaveRangeTests
	{
		private static readonly DateTime Today = new(2026, 12, 9);

		[Theory]
		[InlineData("أريد إجازة سنوية من 15 إلى 17 ديسمبر", "2026-12-15", "2026-12-17")]
		[InlineData("annual leave 15-17 december", "2026-12-15", "2026-12-17")]
		[InlineData("اجازة 20/12 الى 22/12", "2026-12-20", "2026-12-22")]
		[InlineData("اجازة 3 ايام من 2026-12-20", "2026-12-20", "2026-12-22")]
		[InlineData("عايز اجازة بكرة لمدة يومين", "2026-12-10", "2026-12-11")]
		[InlineData("اجازة بعد بكرة", "2026-12-11", "2026-12-11")]
		[InlineData("اجازة الخميس", "2026-12-10", "2026-12-10")]
		[InlineData("اجازة اليوم", "2026-12-09", "2026-12-09")]
		[InlineData("إجازة 15 يناير", "2027-01-15", "2027-01-15")]
		[InlineData("اجازة من 28 الى 2 يناير", "2026-12-28", "2027-01-02")]
		[InlineData("اجازة اسبوع من 20/12", "2026-12-20", "2026-12-26")]
		public void Reads_the_days_said(string sentence, string start, string end)
		{
			var (s, e) = LeaveRange.Read(sentence, Today);
			Assert.Equal(DateTime.Parse(start), s);
			Assert.Equal(DateTime.Parse(end), e);
		}

		[Theory]
		[InlineData("أريد إجازة سنوية")]
		[InlineData("request leave")]
		public void A_sentence_with_no_day_gives_none(string sentence)
		{
			var (s, e) = LeaveRange.Read(sentence, Today);
			Assert.Null(s);
			Assert.Null(e);
		}

		[Fact]
		public void A_choice_token_is_not_a_date()
		{
			// the panel appends `_15` when a leave type is pressed; the act strips tokens before reading
			// days, and the reader itself must not take a glued id as a day of the month either
			var (s, e) = LeaveRange.Read("اجازة بكرة _15", Today);
			Assert.Equal(new DateTime(2026, 12, 10), s);
			Assert.Equal(new DateTime(2026, 12, 10), e);
		}
	}
}
