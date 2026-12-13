using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// A two-line journal entry by sentence (AccountingJournalAct). The writer is IJournalEntryService,
	// called, never changed. What is pinned here is what is new: which sentences reach the act, which
	// words become the credited and the debited account, and which accounts those words find.
	public class AccountingJournalActTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		[Theory]
		[InlineData("اعمل قيد يومية بـ 500 من الصندوق للبنك")]
		[InlineData("create a journal entry moving 500 from cash to bank")]
		[InlineData("سجل قيد محاسبي بمبلغ 1200 من البنك إلى الخزينة")]
		[InlineData("post a journal entry of 300 from 110101 to 110102")]
		public void The_sentence_reaches_the_act(string text) => Assert.Equal("acc.journal", Reached(text));

		[Theory]
		// Asking is not ordering; «قيد الانتظار» is not an entry; moving stock is not an entry.
		[InlineData("كم قيد يومية سجلنا هذا الشهر؟")]
		[InlineData("حول 10 كراتين من المخزن الرئيسي للفرع")]
		[InlineData("الطلب ما زال قيد الانتظار")]
		[InlineData("استلمنا 500 كاش من شركة النور")]
		public void Nothing_is_planned(string text) => Assert.NotEqual("acc.journal", Reached(text));

		[Theory]
		[InlineData("اعمل قيد يومية بـ 500 من الصندوق للبنك", "الصندوق", "البنك")]
		[InlineData("سجل قيد بمبلغ 1200 من البنك إلى الخزينة الرئيسية", "البنك", "الخزينة الرئيسية")]
		[InlineData("create a journal entry moving 500 from cash to bank", "cash", "bank")]
		[InlineData("قيد من حساب الخزينة لحساب البنك بـ 50", "الخزينة", "البنك")]
		public void From_is_credited_and_to_is_debited(string text, string from, string to)
		{
			var (f, t) = AccJournalAction.Sides(text);
			Assert.Contains(ArabicText.Fold(from).ToLowerInvariant().Split(' ').Last(), f);
			Assert.Contains(ArabicText.Fold(to).ToLowerInvariant().Split(' ').Last(), t);
		}

		private static readonly List<AccountNode> Chart = new()
		{
			new() { Id = 4, Code = "110101", Name = "الخزينة الرئيسية", NameEn = "Main Cash", IsPostable = true, IsActive = true, TypeCode = "ASSET" },
			new() { Id = 1051, Code = "11010101", Name = "صندوق T1 - Cairo Branch", NameEn = "Till T1", IsPostable = true, IsActive = true, TypeCode = "ASSET" },
			new() { Id = 1052, Code = "11010102", Name = "صندوق T2 - Cairo Branch", NameEn = "Till T2", IsPostable = true, IsActive = true, TypeCode = "ASSET" },
			new() { Id = 5, Code = "110102", Name = "بنك - حساب جاري", NameEn = "Bank - Current", IsPostable = true, IsActive = true, TypeCode = "ASSET" },
			new() { Id = 4105, Code = "510105", Name = "مصروف إيجار", NameEn = "Rent Expense", IsPostable = true, IsActive = true, TypeCode = "EXP" },
			// Live chart: these two carry «نقدي/نقدية» and must never be offered for «الصندوق».
			new() { Id = 2052, Code = "520111", Name = "عجز/زيادة نقدية الدرج", NameEn = "Cash over/short", IsPostable = true, IsActive = true, TypeCode = "EXP" },
			new() { Id = 39, Code = "520104", Name = "بدل إجازات (صرف نقدي)", NameEn = "Leave Encashment Expense", IsPostable = true, IsActive = true, TypeCode = "EXP" },
		};

		[Theory]
		[InlineData("البنك", new[] { 5 })]
		[InlineData("bank", new[] { 5 })]
		[InlineData("الخزينة", new[] { 4 })]
		// «الصندوق» is the drawers' own word, and there are two: every cash account is offered, none guessed.
		[InlineData("الصندوق", new[] { 4, 1051, 1052 })]
		// "cash" is in two accounts' own names (Main Cash, Cash over/short): the kind widens to every
		// cash ASSET, and the person picks. The expense says cash in its own name, so it stays offered.
		[InlineData("cash", new[] { 4, 1051, 1052, 2052 })]
		[InlineData("110102", new[] { 5 })]
		[InlineData("الايجار", new[] { 4105 })]
		[InlineData("الرواتب", new int[0])]
		public void The_words_find_the_accounts(string words, int[] ids)
		{
			var got = AccJournalAction.Matching(ArabicText.Fold(words).ToLowerInvariant().Split(' '), Chart).Select(a => a.Id).OrderBy(x => x);
			Assert.Equal(ids.OrderBy(x => x), got);
		}

		[Fact]
		public void It_takes_the_screen_authority_and_its_page_exists()
		{
			var a = PageAiInstances.All<IPageAction>().First(x => x.Key == "acc.journal");
			Assert.Equal("post", a.Action);
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.ScopeAccounting, a.Module);
			Assert.Contains(PageAiInstances.All<IPageAi>(), p => p.Page == a.Page);
		}
	}
}
