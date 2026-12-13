using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// One item's sale price by sentence (PosPriceAct). The writer is IPosSetupService's bulk apply in Set
	// mode, called, never changed. What is pinned here is what is new: which sentences reach the act,
	// which words name the item, and which requests stay on the screen.
	public class PosItemPriceActTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		[Theory]
		[InlineData("عدل سعر البن لـ 4 دينار")]
		[InlineData("غيّر سعر الشاي الأخضر إلى 1.250")]
		[InlineData("set the price of Arabic coffee to 4.5")]
		[InlineData("change the price of item ZZ-001 to 3")]
		public void The_sentence_reaches_the_act(string text) => Assert.Equal("pos.item.price", Reached(text));

		[Theory]
		// Asking is not ordering; a receipt or a journal entry is not a price.
		[InlineData("كم سعر البن؟")]
		[InlineData("what is the price of coffee?")]
		[InlineData("استلمنا 500 كاش من شركة النور")]
		[InlineData("اعمل قيد يومية بـ 500 من الصندوق للبنك")]
		public void Nothing_is_planned(string text) => Assert.NotEqual("pos.item.price", Reached(text));

		[Theory]
		[InlineData("عدل سعر البن لـ 4 دينار", "البن")]
		[InlineData("غيّر سعر الشاي الأخضر إلى 1.250", "الشاي الاخضر")]
		[InlineData("set the price of Arabic coffee to 4.5", "arabic coffee")]
		[InlineData("change the price of item ZZ-001 to 3", "zz-001")]
		[InlineData("عدّل سعر الصنف ZZ-CB-CFG لـ 55", "zz-cb-cfg")]
		public void The_item_is_what_is_left(string text, string words)
			=> Assert.Equal(words, string.Join(' ', PosItemPriceAction.ItemWords(text)));

		[Theory]
		// A percentage is the screen's Percent mode, read row by row there — never a single set price here.
		[InlineData("عدل سعر البن بنسبة 10%", true)]
		[InlineData("change the price of coffee by 5 percent", true)]
		[InlineData("عدل سعر البن لـ 4 دينار", false)]
		public void A_percentage_stays_on_the_screen(string text, bool percent) => Assert.Equal(percent, PosItemPriceAction.IsPercent(text));

		[Fact]
		public void It_takes_the_screen_authority_and_its_page_exists()
		{
			var a = PageAiInstances.All<IPageAction>().First(x => x.Key == "pos.item.price");
			Assert.Equal("manage", a.Action);
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.ScopePos, a.Module);
			Assert.Contains(PageAiInstances.All<IPageAi>(), p => p.Page == a.Page);
		}
	}
}
