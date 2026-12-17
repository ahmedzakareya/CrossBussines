using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL batch 2b — one digit system on screen, and counted nouns that agree in Arabic (no database).
	// ==========================================================================================
	public class HospitalUiTextTests
	{
		[Theory]
		[InlineData("باراسيتامول ٥٠٠ ملغ — ٢٤ قرص", "باراسيتامول 500 ملغ — 24 قرص")]
		[InlineData("سيفترياكسون ۱ جم", "سيفترياكسون 1 جم")]
		[InlineData("٠١٢٣٤٥٦٧٨٩", "0123456789")]                                   // every Arabic-Indic digit
		[InlineData("۰۱۲۳۴۵۶۷۸۹", "0123456789")]                                   // every Persian digit
		[InlineData("Paracetamol 500 mg", "Paracetamol 500 mg")]
		[InlineData("", "")]
		[InlineData(null, "")]
		public void Names_are_shown_with_latin_digits(string? typed, string shown) =>
			Assert.Equal(shown, HospitalUi.LatinDigits(typed));

		[Theory]
		[InlineData(1, "one")]
		[InlineData(2, "two")]
		[InlineData(3, "few")]
		[InlineData(10, "few")]
		[InlineData(11, "many")]
		[InlineData(100, "many")]
		[InlineData(103, "few")]
		[InlineData(0, "few")]
		public void A_counted_noun_takes_the_arabic_form_its_number_needs(int n, string form) =>
			Assert.Equal(form, HospitalUi.CountForm(n));
	}
}
