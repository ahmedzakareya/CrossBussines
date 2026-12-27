using System.IO;
using System.Xml.Linq;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg111b, from the portal check of a corrected result: (1) a doctor whose photo file is gone showed the browser's
	/// broken-image icon - the portal's initials fallback only listened for errors raised AFTER its script ran, so a photo
	/// that failed while the page loaded was never swapped; (2) the English portal showed the laboratory's Arabic reason
	/// under a plain "Reason" label, which read as a missing translation.
	/// </summary>
	public class HospitalPortalSg111bTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		[Theory]
		[InlineData("PatientPortal")]
		[InlineData("ConsultPortal")]
		public void A_photo_that_failed_before_the_fallback_ran_is_swept_into_initials(string portal)
		{
			var v = Src("Views", portal, "_Layout.cshtml");
			Assert.Contains("document.addEventListener('error', function (e) {", v);
			Assert.Contains("function sweep() { document.querySelectorAll('img[data-initials]').forEach(function (img) { if (img.complete && img.naturalWidth === 0) swap(img); }); }", v);
			Assert.Contains("sweep(); window.addEventListener('load', sweep);", v);
		}

		[Theory]
		[InlineData("Results.cshtml")]
		[InlineData("Appointments.cshtml")]
		[InlineData("Index.cshtml")]
		[InlineData("Medicines.cshtml")]
		public void Every_portal_doctor_photo_carries_its_initials(string view)
		{
			var v = Src("Views", "PatientPortal", view);
			foreach (var img in System.Text.RegularExpressions.Regex.Matches(v, "<img src=\"@Url.Action\\(\"DoctorPhoto\"[^>]*>").Select(m => m.Value))
				Assert.Contains("data-initials=", img);
		}

		[Fact]
		public void The_laboratorys_reason_is_labelled_as_its_own_words_in_every_language()
		{
			const string key = "Reason for the correction, as the laboratory wrote it";
			var v = Src("Views", "PatientPortal", "Results.cshtml");
			Assert.Contains("<span class=\"fw-semibold\">@T[\"" + key + "\"]:</span> <span dir=\"auto\">@r.Corrections[^1].Reason</span>", v);
			Assert.DoesNotContain("@T[\"Reason for the correction\"]:</span> <span dir=\"auto\">@r.Corrections", v);
			foreach (var (lang, want) in new[] { ("ar", "سبب التصحيح كما كتبه المختبر"), ("en", key), ("fr", "Motif de la correction, tel que rédigé par le laboratoire") })
			{
				var x = XDocument.Parse(Src("Resources", $"HospitalResources.{lang}.resx"));
				var vals = x.Root!.Elements("data").Where(d => (string?)d.Attribute("name") == key).Select(d => (string?)d.Element("value")).ToList();
				Assert.Equal(new[] { want }, vals);
			}
		}
	}
}
