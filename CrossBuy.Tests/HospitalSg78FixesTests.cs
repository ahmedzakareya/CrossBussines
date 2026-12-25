using System.Globalization;
using System.Resources;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg78 — what case six (antenatal care, patient 40) found. Pure: no database, no source text; the pins read the
	// compiled assembly (its IL and its resources).
	// ==========================================================================================
	public class HospitalSg78FixesTests
	{
		private static readonly DateTime Day = new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void The_antenatal_visit_is_a_third_weight_and_a_later_same_day_weight_still_wins()
		{
			// F12: weighed 64.0 kg at her antenatal visit, the pharmacist's card still said «not recorded»
			var anc = new HospitalWeightReading(64m, Day, HospitalWeightSource.Antenatal);
			var oldVitals = new HospitalWeightReading(61m, Day.AddDays(-60), HospitalWeightSource.Vitals);
			Assert.Same(anc, HospitalFluidService.Newer(oldVitals, anc));
			Assert.False(anc.IsOld(Day.AddHours(19)));
			// the visit's time is its date, so a weight taken at the consultation later that day is the newer one
			var sameDayVitals = new HospitalWeightReading(64.5m, Day.AddHours(16), HospitalWeightSource.Vitals);
			Assert.Same(sameDayVitals, HospitalFluidService.Newer(anc, sameDayVitals));
			Assert.Equal("antenatal", HospitalWeightSource.Antenatal);
		}

		[Fact]
		public void The_pharmacist_is_told_the_patient_is_pregnant_from_the_antenatal_rules()
		{
			// F13: display only, and from the antenatal service's own rules, not a second copy of them
			foreach (var m in new[] { nameof(HospitalAntenatalRules.Edd), nameof(HospitalAntenatalRules.GaDays), nameof(HospitalAntenatalRules.Ga), nameof(HospitalAntenatalRules.Trimester) })
				Assert.True(HospitalSg77FixesTests.Calls(typeof(HospitalPharmacyReviewService), typeof(HospitalAntenatalRules), m), "the review does not use HospitalAntenatalRules." + m);
			// patient 40: LMP 2026-08-07, seen 2026-12-25 - what the pregnancy page shows, 20+0 in the second trimester
			int days = HospitalAntenatalRules.GaDays(HospitalAntenatalRules.Edd(new DateTime(2026, 8, 7), null), Day);
			Assert.Equal("20+0", HospitalAntenatalRules.Ga(days));
			Assert.Equal(2, HospitalAntenatalRules.Trimester(days));
			// a patient who is not pregnant shows no line: the fields stay empty
			var c = new HospitalRxClinical(30, "F", null, null, null, null, false);
			Assert.Null(c.PregnancyGa);
			Assert.Null(c.Trimester);
		}

		[Theory]
		[InlineData("uprot:Neg", "سلبي", "Negative")]
		[InlineData("uprot:Trace", "أثر", "Trace")]
		[InlineData("from the antenatal visit", "من زيارة متابعة الحمل", "from the antenatal visit")]
		public void The_new_words_read_in_both_languages(string key, string ar, string en)
		{
			// F11: the antenatal table showed the stored code «Neg» to an Arabic reader
			var rm = new ResourceManager("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
			Assert.Equal(ar, rm.GetString(key, new CultureInfo("ar")));
			Assert.Equal(en, rm.GetString(key, new CultureInfo("en")));
		}

		[Fact]
		public void An_item_name_shows_Western_digits()
			// F10: the pharmacy's scan line read «باراسيتامول ٥٠٠ ملغ — ٢٤ قرص»; the stored name is unchanged
			=> Assert.Equal("باراسيتامول 500 ملغ — 24 قرص", HospitalUi.LatinDigits("باراسيتامول ٥٠٠ ملغ — ٢٤ قرص"));
	}
}
