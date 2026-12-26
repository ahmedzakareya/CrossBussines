using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg92 — in the dark theme the theme's light chips and light buttons (.badge-light, .btn-light) took their text from
	// --bs-light-inverse = gray-600: 4.46:1 on their dark fill (measured live on Nursing, Lab, Radiology and the visit). The obs
	// chart's NEWS2 Low badge is one of them. One rule in hospital.css re-points that variable to gray-700 (6.26:1), the token
	// sg89 gave ESI 5. It sets no colour of its own: hover and the light theme keep the theme's colours, and no hue enters.
	// ==========================================================================================
	public class HospitalSg92DarkChipTests
	{
		static string Root => TestSourceRoot.Find();
		static string Css => File.ReadAllText(Path.Combine(Root, "CrossBuy", "wwwroot", "css", "hospital.css"));
		static string ObsChart => File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Hospital", "_ObsChart.cshtml"));

		const string Rule = "[data-bs-theme=dark] .badge-light, [data-bs-theme=dark] .btn.btn-light { --bs-light-inverse: var(--bs-gray-700); }";

		[Fact]
		public void The_one_rule_is_in_hospital_css_once()
		{
			Assert.Equal(1, Regex.Matches(Css, Regex.Escape(Rule)).Count);
		}

		[Fact]
		public void Every_selector_of_the_rule_is_dark_scoped()
		{
			var selectors = Rule.Substring(0, Rule.IndexOf('{')).Split(',');
			Assert.Equal(2, selectors.Length);
			foreach (var s in selectors) Assert.StartsWith("[data-bs-theme=dark] ", s.Trim());
		}

		[Fact]
		public void The_rule_moves_only_the_theme_variable()
		{
			var body = Rule.Substring(Rule.IndexOf('{') + 1).TrimEnd('}').Trim();
			Assert.Equal("--bs-light-inverse: var(--bs-gray-700);", body);
			Assert.DoesNotMatch(@"(?<![-\w])(color|background)\s*:", body);
			Assert.DoesNotContain("!important", body);
		}

		[Fact]
		public void No_other_hospital_css_rule_redefines_the_light_inverse()
		{
			Assert.Equal(1, Regex.Matches(Css, @"--bs-light-inverse\s*:").Count);
		}

		[Fact]
		public void The_obs_chart_Low_score_still_wears_badge_light_so_the_rule_reaches_it()
		{
			// the NEWS2 score cell: High → badge-danger, Medium/LowSingle → badge-light-danger, otherwise (Low) → badge-light
			Assert.Matches(@"HospitalNews2Risk\.LowSingle \? ""badge-light-danger"" : ""badge-light""", ObsChart);
		}
	}
}
