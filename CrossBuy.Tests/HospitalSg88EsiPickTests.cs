using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg88 — a picker of chips shows which chip is chosen. The emergency department's ESI pickers (arrival and triage) marked
	// the checked chip with an outline, which the theme's `.btn { outline: none !important }` strips: a checked «Later» looked
	// plain grey beside a solid red ESI 1, so ESI 1 read as chosen. The mark is now one shared ring, .hp-pick in hospital.css,
	// in theme colours (it holds in the dark theme). The files are read through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg88EsiPickTests
	{
		static string Root => TestSourceRoot.Find();
		static string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));

		[Fact]
		public void The_shared_pick_ring_is_in_hospital_css_in_theme_colours()
		{
			var css = Read("CrossBuy", "wwwroot", "css", "hospital.css");
			var rule = Regex.Match(css, @"\.hp-pick \.btn-check:checked \+ \.btn[^{]*\{([^}]*)\}");
			Assert.True(rule.Success, "the .hp-pick rule is missing");
			var body = rule.Groups[1].Value;
			Assert.Contains("box-shadow: 0 0 0 2px var(--bs-body-bg), 0 0 0 4px var(--cb-brand, var(--bs-primary)) !important", body, StringComparison.Ordinal);
			Assert.DoesNotContain("#fff", body, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("outline", body, StringComparison.Ordinal);
		}

		[Fact]
		public void Both_emergency_pickers_take_the_shared_ring()
		{
			var v = Read("CrossBuy", "Views", "Hospital", "Emergency.cshtml");
			Assert.Equal(2, Regex.Matches(v, @"class=""d-flex gap-2 er-esi-pick hp-pick[ ""]").Count);
			Assert.DoesNotContain("er-esi-pick\">", v, StringComparison.Ordinal);
			Assert.Contains("hospital.css", v, StringComparison.Ordinal);   // the page loads the shared rule itself
		}

		[Fact]
		public void No_hospital_view_or_stylesheet_marks_a_checked_chip_with_an_outline()
		{
			// the ratchet: the theme strips outlines on .btn, so such a mark never shows
			var re = new Regex(@"btn-check:checked\s*\+\s*\.btn[^{]*\{[^}]*\boutline\s*:", RegexOptions.IgnoreCase);
			var files = Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Views", "Hospital"), "*.cshtml")
				.Concat(Directory.GetFiles(Path.Combine(Root, "CrossBuy", "wwwroot", "css"), "hospital*.css"));
			var hits = files.Where(f => re.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
			Assert.Empty(hits);
		}
	}
}
