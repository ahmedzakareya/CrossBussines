using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg110b — the consultation page and a cephalosporin for a penicillin allergy. sg110 made the order form stop it or ask
	// for the tick, but the prescription line on the consultation still said nothing, and a direct allergy there came as a
	// pop-up that vanished. The allergy check now returns the caution's own sentence, and both notes sit under the drug.
	// ==========================================================================================
	public class HospitalSg110bTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Check => Src("Controllers", "HospitalController.AllergyCheck.cs");
		static string Consult => Src("Views", "Hospital", "Consult.cshtml");

		[Fact]
		public void The_allergy_check_returns_the_cross_caution_apart()
		{
			var c = Check;
			Assert.Contains("private async Task<(List<string> Hits, List<string> Cross)> DrugHitsAsync(", c);
			Assert.Contains("HospitalAllergyMatch.CrossHits(text, allergies).Select(a => _t.GetString(HospitalAllergyMatch.CrossCaution, shown ?? \"\", a).Value)", c);
			// only when the drug meets no allergy itself: a direct hit already says more
			Assert.Contains("var cross = hits.Count > 0 ? new List<string>()", c);
			Assert.Contains("return Json(new { ok = true, hits, cross });", c);
			Assert.Equal(2, c.Split("return Json(new { ok = true, hits, cross });").Length - 1);   // the drug and the whole visit
		}

		[Fact]
		public void The_consultation_shows_both_notes_under_the_drug_and_no_pop_up()
		{
			var v = Consult;
			Assert.Contains("data-rx-cross", v);
			Assert.Contains("function hitNote(r) { return crossNote(r) + ", v);
			Assert.Contains("r.cross = res && res.ok ? res.cross || [] : [];", v);
			Assert.DoesNotContain("toast('error', W.allergyHit", v);
			Assert.DoesNotContain("checkRx(r, true)", v);
			// the caution is the primary colour, the direct allergy stays red
			Assert.Contains("text-primary fs-8 fw-bold mt-2\" data-rx-cross", v);
			Assert.Contains("text-danger fs-8 fw-bold mt-2\" data-rx-allergy", v);
		}
	}
}
