using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg89 — the emergency department's ESI chips read in the dark theme. They had fixed light pastel colours, so ESI 3/4/5
	// and «Later» glared on the dark page (the theme's blue tints and --bs-info do not switch in dark). Each chip now carries
	// --er-bg/--er-fg: the light values are the original ones, and the dark theme re-sets them from theme variables. One rule
	// paints the chips and one rule paints the checked/hovered picker chip. ESI 2 moved from #E8496B (3.75:1 with white) to
	// #E3254E (4.53:1), the lightest rose of the same hue that passes; ESI 1 #B91C3B is 6.38:1. No green or amber enters (house rule).
	// ==========================================================================================
	public class HospitalSg89EsiDarkTests
	{
		static string Root => TestSourceRoot.Find();
		static string View => File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Hospital", "Emergency.cshtml"));

		static string Rule(string v, string selector)
		{
			var m = Regex.Match(v, @"(?m)^\s*" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
			Assert.True(m.Success, "missing rule: " + selector);
			return m.Groups[1].Value;
		}

		[Theory]
		[InlineData(".er-badge-1", "--er-bg: #B91C3B; --er-fg: #fff;")]
		[InlineData(".er-badge-2", "--er-bg: #E3254E; --er-fg: #fff;")]   // the one change: contrast fix, #E8496B gave white text 3.75:1
		[InlineData(".er-badge-3", "--er-bg: var(--cb-blue-50, #E7F0FF); --er-fg: #145DBF;")]
		[InlineData(".er-badge-4", "--er-bg: #EDF1F9; --er-fg: #3A5795;")]
		[InlineData(".er-badge-5", "--er-bg: #EEF0F4; --er-fg: #4B5468;")]
		[InlineData(".er-badge-0", "--er-bg: #EEF0F4; --er-fg: #4B5468;")]
		public void Light_equals_today_except_ESI_2_contrast_fix(string chip, string light)
		{
			var m = Regex.Match(View, Regex.Escape(chip) + @" \{([^}]*)\}");
			Assert.True(m.Success, "missing " + chip);
			Assert.Equal(light, m.Groups[1].Value.Trim());
		}

		[Fact]
		public void ESI_2_reads_at_4_5_to_1_and_its_card_edge_shares_the_hex()
		{
			var v = View;
			Assert.DoesNotContain("#E8496B", v, StringComparison.OrdinalIgnoreCase);
			Assert.Contains(".er-esi-2 { border-inline-start-color: #E3254E; }", v, StringComparison.Ordinal);
			Assert.True(Contrast(0xE3254E, 0xFFFFFF) >= 4.5, "ESI 2 white text below 4.5:1");
		}

		static double Lum(int c)
		{
			double F(int x) { var s = x / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
			return 0.2126 * F(c >> 16) + 0.7152 * F((c >> 8) & 255) + 0.0722 * F(c & 255);
		}
		static double Contrast(int a, int b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

		[Fact]
		public void The_dark_theme_resets_the_pale_chips_from_theme_variables()
		{
			var v = View;
			Assert.Contains("color-mix(in srgb, var(--cb-brand, #3A5795) 55%, var(--bs-body-bg)); --er-fg: var(--bs-body-color);", Rule(v, "[data-bs-theme=dark] .er-badge-3"), StringComparison.Ordinal);
			Assert.Contains("color-mix(in srgb, var(--cb-brand, #3A5795) 28%, var(--bs-body-bg)); --er-fg: var(--bs-gray-800);", Rule(v, "[data-bs-theme=dark] .er-badge-4"), StringComparison.Ordinal);
			Assert.Contains("--er-bg: var(--bs-gray-200); --er-fg: var(--bs-gray-700);", Rule(v, "[data-bs-theme=dark] .er-badge-5, [data-bs-theme=dark] .er-badge-0"), StringComparison.Ordinal);
			Assert.DoesNotContain("[data-bs-theme=dark] .er-badge-2", v, StringComparison.Ordinal);   // #E3254E holds 4.5:1 white text in both themes
		}

		[Fact]
		public void One_rule_paints_the_chips_and_one_the_picked_chip()
		{
			var v = View;
			Assert.Equal("background: var(--er-bg); color: var(--er-fg);", Rule(v, ".er-badge-0, .er-badge-1, .er-badge-2, .er-badge-3, .er-badge-4, .er-badge-5").Trim());
			Assert.Equal("background: var(--er-bg); color: var(--er-fg);", Rule(v, ".er-esi-pick .btn-check:checked + .btn[class*=\"er-badge-\"], .er-esi-pick .btn-check + .btn[class*=\"er-badge-\"]:hover").Trim());
			Assert.DoesNotMatch(@"\.btn\.er-badge-\d", v);                                     // the six per-chip copies are gone
			Assert.DoesNotMatch(@"\.er-badge-\d[^{]*\{[^}]*background:\s*#", v);              // no chip paints a fixed hex directly
		}

		[Fact]
		public void No_green_or_amber_enters_the_chips()
		{
			var style = Regex.Match(View, @"<style>(.*?)</style>", RegexOptions.Singleline).Groups[1].Value;
			var chips = string.Join("\n", style.Split('\n').Where(l => l.Contains("er-badge") || l.Contains("er-esi")));
			Assert.NotEmpty(chips);
			foreach (Match h in Regex.Matches(chips, @"#([0-9A-Fa-f]{6})\b"))
			{
				var c = Convert.ToInt32(h.Groups[1].Value, 16);
				int r = c >> 16, g = (c >> 8) & 255, b = c & 255;
				Assert.False(g > r + 20 && g > b + 20, "green hue " + h.Value);
				Assert.False(r > b + 60 && g > b + 40 && r >= g, "amber hue " + h.Value);
			}
			foreach (var w in new[] { "--bs-success", "--bs-warning", "--cb-green", "--cb-amber" }) Assert.DoesNotContain(w, chips, StringComparison.Ordinal);
		}
	}
}
