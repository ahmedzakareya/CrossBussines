using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// The owner's two standing visual bans, pinned over the whole product after the cross sweeps (1-8d) and the
	// amber sweeps (1-3) of 2026-12-18..20:
	//   * the cross shape is forbidden absolutely («شكل الصليب ممنوع على الإطلاق»): no ki-cross*, no
	//     ki-arrow-two-diagonals (it draws an X), no &times;/&#215;, no ✕ ✖ ✗ ✘ ❌, no *-cross-circle/square icon;
	//   * amber and yellow are not in the palette: no colour with a hue of 18-65° (saturated, not near-black or
	//     near-white) written into our own views, scripts or styles.
	// It reads OUR files only (views, C#, resx, our js/css). The theme's vendor bundles keep their own glyphs; the
	// brand layer neutralises those at run time. Comment lines are skipped: a comment that names a banned value
	// to explain why it is gone is not a drawing.
	public class NoCrossNoAmberPinTests
	{
		private static readonly Regex Cross = new(
			@"ki-cross\b|ki-arrow-two-diagonals|&times;|&#215;|[\u2715\u2716\u2717\u2718\u274C]|\bcross-(circle|square)\b",
			RegexOptions.Compiled);

		private static readonly Regex Hex = new(@"#([0-9a-fA-F]{6})\b", RegexOptions.Compiled);
		private static readonly Regex Rgb = new(@"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)", RegexOptions.Compiled);

		// The brand gold is the owner's own accent (mobile reference design, 2026-11-10) and its ink/tint forms.
		private static readonly HashSet<string> Gold = new(StringComparer.OrdinalIgnoreCase)
			{ "d4af37", "755c18", "f4e8c0", "806619", "b28b3c" };

		// Files whose warm colours are deliberate, each with its reason. Add here only with a reason.
		private static readonly (string PathPart, string Why)[] AmberExempt =
		{
			("Views/Pos/Reservations.cshtml", "wood of the restaurant tables and chairs"),
			("Views/Pos/FloorPlan.cshtml", "wood of the restaurant floor plan"),
			("wwwroot/Backend-assets/css/pos-cashier.css", "wood of the table board"),
			("wwwroot/Backend-assets/css/restaurant-proto.css", "wood of the restaurant prototype"),
			("wwwroot/Backend-assets/js/pos-terminal.js", "wood grain of the floor plan"),
			("Views/Hospital/Canvas", "skin and anatomy on the body chart"),
			("BL/Hospital/HospitalCanvasService.cs", "clinical finding colours (exudate, pigment)"),
			("ViewComponents/ExternalSignInViewComponent.cs", "Microsoft and Google logos, their own colours"),
			("Controllers/Api/DevSeedController.cs", "demo seed data, not drawn by our code"),
			("Models/Menu/SystemCatalog.cs", "per-system colours no screen draws (the switcher is navy)"),
			("BL/Reporting/ReportRenderer.cs", "unread warning-colour defaults of the report theme"),
			("wwwroot/Backend-assets/css/crossbuy-brand.css", "the palette authority: maps amber AWAY, so it names it"),
			("wwwroot/Backend-assets/brand/crossbusiness-tokens.css", "the token sheet: defines gold and the warning token"),
		};

		[Fact]
		public void No_cross_shape_is_drawn_anywhere_in_our_files()
		{
			var hits = Scan((rel, line) => Cross.IsMatch(line));
			Assert.True(hits.Count == 0, "Cross shapes found (owner's standing ban):\n" + string.Join("\n", hits.Take(40)));
		}

		[Fact]
		public void No_amber_or_yellow_is_written_into_our_files()
		{
			var hits = Scan((rel, line) =>
				!AmberExempt.Any(e => rel.Contains(e.PathPart, StringComparison.OrdinalIgnoreCase))
				&& (Hex.Matches(line).Any(m => !Gold.Contains(m.Groups[1].Value) && IsAmber(Convert.ToInt32(m.Groups[1].Value[..2], 16), Convert.ToInt32(m.Groups[1].Value.Substring(2, 2), 16), Convert.ToInt32(m.Groups[1].Value[4..], 16)))
					|| Rgb.Matches(line).Any(m => int.Parse(m.Groups[1].Value) <= 255 && int.Parse(m.Groups[2].Value) <= 255 && int.Parse(m.Groups[3].Value) <= 255
						&& IsAmber(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)))));
			Assert.True(hits.Count == 0, "Amber/yellow found (owner's standing ban; use the brand warning family #EDF0F6/#3E4C6B/#4B5B7E):\n" + string.Join("\n", hits.Take(40)));
		}

		[Fact]
		public void The_scan_reads_the_product_not_an_empty_folder()
		{
			// A wrong root would pass both bans by reading nothing.
			Assert.True(Files().Count() > 1000, "the pin scanned too few files: " + Files().Count());
		}

		// Hue 18-65°, saturation >= .35, lightness .12-.92: amber, orange and yellow; browns too dark to read as
		// amber and near-white creams fall outside.
		internal static bool IsAmber(int r, int g, int b)
		{
			double R = r / 255.0, G = g / 255.0, B = b / 255.0;
			double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B)), l = (max + min) / 2, d = max - min;
			if (d == 0) return false;
			double s = l > .5 ? d / (2 - max - min) : d / (max + min);
			double h = max == R ? ((G - B) / d + (G < B ? 6 : 0)) : max == G ? ((B - R) / d + 2) : ((R - G) / d + 4);
			h *= 60;
			return h >= 18 && h <= 65 && s >= .35 && l >= .12 && l <= .92;
		}

		private static List<string> Scan(Func<string, string, bool> bad)
		{
			var hits = new List<string>();
			foreach (var (full, rel) in Files())
			{
				var lines = File.ReadAllLines(full);
				for (int i = 0; i < lines.Length; i++)
				{
					var t = lines[i].TrimStart();
					if (t.StartsWith("//") || t.StartsWith("/*") || t.StartsWith("*") || t.StartsWith("@*") || t.StartsWith("<!--")) continue;
					if (bad(rel, lines[i])) hits.Add($"{rel}:{i + 1}: {lines[i].Trim()[..Math.Min(140, lines[i].Trim().Length)]}");
				}
			}
			return hits;
		}

		private static IEnumerable<(string Full, string Rel)> Files()
		{
			string app = Path.Combine(Root(), "CrossBuy");
			var code = new[] { "Views", "Controllers", "BL", "Models", "ViewComponents", "Resources" }
				.Select(d => Path.Combine(app, d)).Where(Directory.Exists)
				.SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
				.Where(f => f.EndsWith(".cshtml") || f.EndsWith(".cs") || f.EndsWith(".resx"));
			var web = new[] { Path.Combine(app, "wwwroot", "js"), Path.Combine(app, "wwwroot", "css") }.Where(Directory.Exists)
				.SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
				.Where(f => (f.EndsWith(".js") || f.EndsWith(".css")) && !f.Contains(".min."));
			var ownTheme = new[] { Path.Combine(app, "wwwroot", "Backend-assets", "css"), Path.Combine(app, "wwwroot", "Backend-assets", "js") }.Where(Directory.Exists)
				.SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.TopDirectoryOnly))
				.Where(f => Regex.IsMatch(Path.GetFileName(f), @"^(crossbuy|crossbusiness|pos-|restaurant)[^/\\]*\.(css|js)$"));
			return code.Concat(web).Concat(ownTheme)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
				.Select(f => (f, Path.GetRelativePath(app, f).Replace('\\', '/')));
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
