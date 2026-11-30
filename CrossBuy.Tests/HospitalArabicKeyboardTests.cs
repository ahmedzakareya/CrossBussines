using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H272 — a clinical number typed on an Arabic keyboard. The owner could not write the eye visit's vision as 0.5:
	// the Arabic layout puts "ز" where "." is and "ظ" where "/" is, and may type Arabic-Indic digits.
	// ==========================================================================================
	public class HospitalArabicKeyboardTests
	{
		private static HospitalConcept Num(string unit = "", int decimals = 2) => new() { Code = "X", ValueType = HospitalConceptType.Number, Unit = unit, Decimals = decimals };

		[Theory]
		[InlineData("٠ز٥", "0.5")]
		[InlineData("0٫5", "0.5")]
		[InlineData("۱۲۰", "120")]
		[InlineData("٦ظ١٢", "6/12")]
		[InlineData("0.5", "0.5")]
		public void Arabic_digits_and_keys_read_as_the_number_meant(string typed, string meant)
			=> Assert.Equal(meant, HospitalFormRules.Latin(typed));

		[Fact]
		public void A_vision_and_a_pressure_typed_in_Arabic_are_read()
		{
			Assert.Equal(0.5m, HospitalFormRules.Parse(Num("logMAR"), "٠ز٥").V);
			Assert.Equal(0.3m, HospitalFormRules.Parse(Num("logMAR"), "٦ظ١٢").V);   // Snellen 6/12
			var bp = HospitalFormRules.Parse(new HospitalConcept { Code = "BP", ValueType = HospitalConceptType.Panel }, "١٢٠ظ٨٠");
			Assert.Equal((120m, 80m), (bp.V, bp.V2));
			Assert.Null(HospitalFormRules.Parse(Num(), "abc").V);
		}
	}
}
