using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// The Receipts and Payments lists show a method's NAME («نقدًا», "Gift card") but stored only its CODE, so typing the
	// name you see in the search box found nothing. PaymentMethodNames turns a typed name back into codes.
	public class PaymentMethodNamesTests
	{
		[Theory]
		[InlineData("نقدا", "Cash")]          // without the tanween the screen shows
		[InlineData("نقدًا", "Cash")]
		[InlineData("هدية", "GiftCard")]
		[InlineData("gift", "GiftCard")]
		[InlineData("GIFT CARD", "GiftCard")]
		[InlineData("شيك", "Cheque")]
		[InlineData("تحويل", "BankTransfer")]
		[InlineData("الولاء", "Points")]
		[InlineData("محتجزات", "Retention")]
		public void A_typed_name_finds_its_code(string typed, string code) => Assert.Contains(code, PaymentMethodNames.CodesMatching(typed));

		[Fact]
		public void A_word_shared_by_names_finds_every_code_that_has_it()
		{
			var bank = PaymentMethodNames.CodesMatching("bank");
			Assert.Contains("Bank", bank); Assert.Contains("BankTransfer", bank);
			var card = PaymentMethodNames.CodesMatching("بطاقة");
			Assert.Contains("Card", card); Assert.Contains("GiftCard", card);
		}

		[Theory]
		[InlineData("")]
		[InlineData("   ")]
		[InlineData(null)]
		[InlineData("RC-2026")]
		public void Nothing_that_is_not_a_name_finds_a_code(string? typed) => Assert.Empty(PaymentMethodNames.CodesMatching(typed));

		[Fact]
		public void The_list_shows_the_same_name_the_search_finds()
		{
			foreach (var code in new[] { "Cash", "Bank", "BankTransfer", "Card", "Cheque", "GiftCard", "Points", "AdvanceRecovery", "Retention" })
			{
				Assert.Contains(code, PaymentMethodNames.CodesMatching(PaymentMethodNames.Name(code, arabic: true)));
				Assert.Contains(code, PaymentMethodNames.CodesMatching(PaymentMethodNames.Name(code, arabic: false)));
			}
			Assert.Equal("Unknown", PaymentMethodNames.Name("Unknown", arabic: true));
		}

		[Fact]
		public void Both_lists_and_both_exports_search_through_the_names()
		{
			var src = File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "Controllers", "AccountingController.cs"));
			Assert.Equal(2, Regex.Matches(src, Regex.Escape("AnyTerm<Models.Context.Accounting.Receipt>(terms, PaymentMethodNames.ReceiptTerm)")).Count);
			Assert.Equal(2, Regex.Matches(src, Regex.Escape("AnyTerm<Models.Context.Accounting.Payment>(terms, PaymentMethodNames.PaymentTerm)")).Count);
			Assert.DoesNotContain("r.Method != null && r.Method.Contains(s)))", src);
			Assert.DoesNotContain("p.Method != null && p.Method.Contains(s)))", src);
		}
	}
}
