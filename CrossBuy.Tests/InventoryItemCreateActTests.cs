using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// A new item by sentence (InventoryItemCreateAct). The writer is IItemService.CreateItemAsync, called,
	// never changed. What is pinned here is what is new: which sentences reach the act, and how the name,
	// the price, the category words, the unit, the code and the barcode are read or made.
	public class InventoryItemCreateActTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		[Theory]
		[InlineData("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير")]
		[InlineData("سجل منتج جديد باسم شاي كرك سعره 0.250")]
		[InlineData("add a new item called Arabic Coffee priced 3")]
		[InlineData("create a product named Green Tea in Beverages")]
		public void The_sentence_reaches_the_act(string text) => Assert.Equal("inventory.item.create", Reached(text));

		[Theory]
		// Changing a price, moving stock, buying, or asking about an item is not creating one.
		[InlineData("عدل سعر البن لـ 4 دينار")]
		[InlineData("اعمل أمر شراء جديد لمورد الطاقة بعشر كراتين")]
		[InlineData("كم صنف عندنا في فئة المشروبات؟")]
		[InlineData("add a new supplier called Gulf Foods")]
		public void Nothing_is_planned(string text) => Assert.NotEqual("inventory.item.create", Reached(text));

		[Theory]
		[InlineData("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير", "قهوة عربية")]
		[InlineData("سجل منتج جديد باسم شاي كرك سعره 0.250", "شاي كرك")]
		[InlineData("add a new item called Arabic Coffee priced 3", "Arabic Coffee")]
		[InlineData("create a product named Green Tea in Beverages", "Green Tea")]
		[InlineData("أضف صنف اسمه مياه 330 مل في فئة مياه بسعر 0.100", "مياه 330 مل")]
		[InlineData("أضف صنف جديد", null)]
		public void The_name_follows_its_marker(string text, string? name) => Assert.Equal(name, InventoryItemCreateAction.NameIn(text));

		[Theory]
		[InlineData("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير", "3")]
		[InlineData("سجل منتج جديد باسم شاي كرك سعره 0.250", "0.250")]
		// The «330» of the name is not a price; the price is the number after «بسعر».
		[InlineData("أضف صنف اسمه مياه 330 مل في فئة مياه بسعر 0.100", "0.100")]
		[InlineData("أضف صنف اسمه مياه 330 مل", null)]
		public void The_price_is_only_the_number_after_a_price_word(string text, string? price)
			=> Assert.Equal(price == null ? null : decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), InventoryItemCreateAction.PriceIn(text));

		[Theory]
		[InlineData("create a product named Green Tea in Beverages", "Beverages")]
		[InlineData("أضف صنف اسمه مياه 330 مل في فئة مياه بسعر 0.100", "مياه")]
		[InlineData("أضف صنفًا اسمه عصير مانجو ضمن العصائر", "العصائر")]
		[InlineData("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير", null)]
		public void The_category_is_read_after_the_name(string text, string? words)
			=> Assert.Equal(words, InventoryItemCreateAction.CategoryWordsIn(text));

		[Theory]
		[InlineData("أضف صنف اسمه لحم غنم بالكيلو بسعر 4", "KG")]
		[InlineData("add an item called Water Pack per carton priced 2", "CTN")]
		[InlineData("أضف صنفًا جديدًا اسمه قهوة عربية بسعر 3 دنانير", null)]
		public void The_unit_is_the_one_said(string text, string? unit) => Assert.Equal(unit, InventoryItemCreateAction.UnitIn(text));

		[Fact]
		public void The_code_continues_the_series_at_its_width()
		{
			Assert.Equal("ITM-1041", InventoryItemCreateAction.NextCode(new[] { "ITM-1040", "ITM-0999", "STORE-5000", "ITM-ABC", "ZZ-1" }));
			Assert.Equal("ITM-0001", InventoryItemCreateAction.NextCode(new[] { "STORE-1" }));
		}

		[Fact]
		public void The_barcode_is_an_in_store_ean13_with_its_check_digit()
		{
			// 4006381333931 is the textbook EAN-13: its check digit is 1.
			Assert.Equal('1', InventoryItemCreateAction.Ean13Check("400638133393"));
			for (int i = 0; i < 50; i++)
			{
				var b = InventoryItemCreateAction.NewBarcode()!;
				Assert.Equal(13, b.Length);
				Assert.StartsWith("200", b);
				Assert.True(b.All(char.IsDigit));
				Assert.Equal(b[12], InventoryItemCreateAction.Ean13Check(b[..12]));
			}
		}

		[Fact]
		public void The_barcode_stays_out_of_the_scale_range()
		{
			// Seen live: a branch's scale prefix «2» makes the writer refuse every «200…» barcode.
			var b = InventoryItemCreateAction.NewBarcode(new[] { "2" })!;
			Assert.StartsWith("020", b);
			Assert.Equal(b[12], InventoryItemCreateAction.Ean13Check(b[..12]));
			Assert.StartsWith("040", InventoryItemCreateAction.NewBarcode(new[] { "2", "02" })!);
			Assert.Null(InventoryItemCreateAction.NewBarcode(new[] { "2", "0" }));
		}

		[Fact]
		public void It_takes_the_screen_authority_and_its_page_exists()
		{
			var a = PageAiInstances.All<IPageAction>().First(x => x.Key == "inventory.item.create");
			Assert.Equal("manage", a.Action);
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.ScopeInventory, a.Module);
			Assert.Contains(PageAiInstances.All<IPageAi>(), p => p.Page == a.Page);
		}
	}
}
