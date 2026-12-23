using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL: an order-safety alert's values read in the reader's language. The values stay as recorded; the allergy of
	// an allergy alert reads as the patient's allergy chips show it, and any other value goes through the caller's mapping.
	// DATABASE-FREE: pure mapping only.
	// ==========================================================================================
	public class HospitalDrugAlertTextTests
	{
		private static HospitalDrugAlert Allergy(string allergy) =>
			new(HospitalAlertKind.Allergy, HospitalInteractionSeverity.Major, true, "{0}: the patient is recorded as allergic to {1}", new[] { "Aspirin 81 mg", allergy }, null, null, "allergy " + allergy);

		[Theory]
		[InlineData("en", "Aspirin")]
		[InlineData("fr", "Aspirine")]
		[InlineData("ar", "الأسبرين")]
		public void The_recorded_allergy_reads_in_the_readers_language(string lang, string shown)
		{
			var a = Allergy("الأسبرين");
			Assert.Equal(new[] { "Aspirin 81 mg", shown }, HospitalDrugAlertText.Shown(a, lang).ToArray());
			Assert.Equal("الأسبرين", a.Args[1]);   // the alert keeps what the file recorded
		}

		[Fact]
		public void An_allergy_no_list_knows_stays_as_written() =>
			Assert.Equal("حساسية من صبغة غريبة", HospitalDrugAlertText.Shown(Allergy("حساسية من صبغة غريبة"), "en")[1]);

		[Fact]
		public void The_drug_of_an_allergy_alert_goes_through_the_callers_mapping_only() =>
			Assert.Equal(new[] { "ASPIRIN 81 MG", "Aspirin" }, HospitalDrugAlertText.Shown(Allergy("الأسبرين"), "en", v => v.ToUpperInvariant()).ToArray());

		[Fact]
		public void Another_kind_of_alert_is_never_read_as_an_allergy()
		{
			var dose = new HospitalDrugAlert(HospitalAlertKind.Dose, HospitalInteractionSeverity.Major, true, "{0} {1}", new[] { "الأسبرين", "PO" }, null, null, "dose");
			Assert.Equal(new[] { "الأسبرين", "by mouth" }, HospitalDrugAlertText.Shown(dose, "en", v => v == "PO" ? "by mouth" : v).ToArray());
		}
	}
}
