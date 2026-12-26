using System;
using System.IO;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg98 — the Accommodate a patient window showed the allergies as typed at the desk, in Arabic, on the English screen
	// («Allergy: بنسلين، فول سوداني»), while the emergency board showed «Penicillin, Peanuts». Admissions/Suitable sent
	// p.Allergies raw; it now sends HospitalAllergyText.Display(p.Allergies), the helper the other screens use: the reader's
	// language where every word is known, the Arabic as written (with its line breaks, which the window joins with «،»).
	// ==========================================================================================
	public class HospitalSg98AdmitAllergyTests
	{
		static string Admissions => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "Controllers", "HospitalController.Admissions.cs"));

		[Fact]
		public void Suitable_sends_the_allergies_in_the_readers_language()
		{
			Assert.True(Admissions.Contains("allergies = HospitalAllergyText.Display(p.Allergies)", StringComparison.Ordinal));
			Assert.False(Admissions.Contains("allergies = p.Allergies", StringComparison.Ordinal));
		}

		[Fact]
		public void English_reads_the_case_patients_allergies_in_English()
		{
			Assert.Equal("Penicillin, Peanuts", HospitalAllergyText.Display("بنسلين\nفول سوداني", "en"));
		}

		[Fact]
		public void Arabic_stays_as_written_with_its_line_breaks()
		{
			Assert.Equal("بنسلين\nفول سوداني", HospitalAllergyText.Display("بنسلين\nفول سوداني", "ar"));
		}
	}
}
