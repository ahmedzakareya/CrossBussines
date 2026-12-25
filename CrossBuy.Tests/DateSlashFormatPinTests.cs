using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg55: under the app's "ar" culture the date separator is U+200F U+002F, so a custom date format with '/'
	/// (yyyy/MM/dd, dd/MM/yyyy, yyyy/MM, MM/dd) formatted with the current culture puts a right-to-left mark before
	/// each slash: Accounting › Periods showed 2026/01/31 as «31/01/2026», a copied date carried hidden marks, a
	/// typed «2026/01» never matched a row's search text, and two journal descriptions stored the marks. '-' formats
	/// are safe ('-' is a literal, not the separator). This pin reads the product's C# and views (source only, no
	/// database) and refuses a '/' date format that is not given the invariant culture: ToString("…/…") with no
	/// provider or another provider, and an interpolation or composite hole {x:…/…} that is not formatted invariant.
	/// </summary>
	public class DateSlashFormatPinTests
	{
		// Empty by design: a new hit is fixed, not listed.
		private static readonly string[] Allowed = System.Array.Empty<string>();

		private static readonly HashSet<string> InvariantProviders = new(StringComparer.Ordinal)
			{ "inv", "CultureInfo.InvariantCulture", "System.Globalization.CultureInfo.InvariantCulture" };

		[Fact]
		public void Every_slash_date_format_is_given_the_invariant_culture()
		{
			var app = Path.Combine(Root(), "CrossBuy");
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
				.Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".cshtml", StringComparison.Ordinal)) && !Skipped(f)))
			{
				var rel = Path.GetRelativePath(app, f).Replace('\\', '/');
				foreach (var line in Hits(File.ReadAllText(f)))
					if (!Allowed.Contains(rel + ":" + line)) hits.Add(rel + ":" + line);
			}
			Assert.True(hits.Count == 0, "A '/' date format reads with right-to-left marks in Arabic; give it CultureInfo.InvariantCulture at: " + string.Join(", ", hits));
		}

		[Fact]
		public void The_scanner_sees_the_trap_and_spares_the_safe_forms()
		{
			const string src = "a = d.ToString(\"yyyy/MM/dd\");\n"                                                   // 1: flagged, no provider
				+ "b = d.ToString(\"yyyy/MM\", CultureInfo.CurrentUICulture);\n"                                     // 2: flagged, another provider
				+ "c = $\"from {d:dd/MM/yyyy}\";\n"                                                                  // 3: flagged, interpolation
				+ "e = d.ToString(\"yyyy-MM-dd\");\n"                                                                // '-' is a literal: safe
				+ "f = d.ToString(\"yyyy/MM/dd\", inv) + d.ToString(\"dd/MM\", System.Globalization.CultureInfo.InvariantCulture);\n"
				+ "g = $\"from {d.ToString(\"yyyy/MM\", CultureInfo.InvariantCulture)}\";\n"
				+ "h = n.ToString(\"#,0.##\");\n"                                                                   // not a date
				+ "i = string.Format(\"{0:yyyy/MM}\", d);\n"                                                         // 8: flagged, composite
				+ "j = string.Create(CultureInfo.InvariantCulture, $\"{d:yyyy/MM}\");\n";                            // invariant interpolation
			Assert.Equal(new[] { 1, 2, 3, 8 }, Hits(src));
		}

		private static bool Skipped(string f)
		{
			var sep = Path.DirectorySeparatorChar;
			return new[] { "bin", "obj", "Migrations", "wwwroot", "node_modules" }.Any(d => f.Contains(sep + d + sep));
		}

		private static readonly Regex DateToken = new(@"yyyy|yy|MM|dd", RegexOptions.Compiled);
		private static bool SlashDate(string fmt) => fmt.Contains('/') && DateToken.IsMatch(fmt);

		/// <summary>The lines with a '/' date format that is not formatted invariant.</summary>
		private static List<int> Hits(string src)
		{
			var lines = new SortedSet<int>();
			int LineOf(int i) => src.Take(i).Count(c => c == '\n') + 1;

			// ToString("fmt"[, provider])
			foreach (Match m in Regex.Matches(src, @"ToString\(\s*""([^""\r\n]*)""\s*([,)])"))
			{
				if (!SlashDate(m.Groups[1].Value)) continue;
				if (m.Groups[2].Value == ")") { lines.Add(LineOf(m.Index)); continue; }
				int i = m.Index + m.Length, depth = 0, start = i;
				for (; i < src.Length; i++)
				{
					var ch = src[i];
					if (ch == '(') depth++;
					else if (ch == ')') { if (depth == 0) break; depth--; }
					else if (ch == '\n') break;
				}
				if (!InvariantProviders.Contains(src[start..Math.Min(i, src.Length)].Trim())) lines.Add(LineOf(m.Index));
			}

			// {expr:fmt} holes in an interpolated string or a composite format, unless the line formats invariant
			foreach (Match m in Regex.Matches(src, @"\{[^{}""\r\n]*?:((?:yyyy|yy|MM|dd)[^{}""\r\n]*)\}"))
			{
				if (!SlashDate(m.Groups[1].Value)) continue;
				int a = src.LastIndexOf('\n', m.Index) + 1, b = src.IndexOf('\n', m.Index);
				var line = src[a..(b < 0 ? src.Length : b)];
				var formatted = line.Contains("$\"") || line.Contains("$@\"") || line.Contains("@$\"") || line.Contains("Format(") || line.Contains("asp-format");
				var invariant = Regex.IsMatch(line, @"string\.Create\(\s*(System\.Globalization\.)?CultureInfo\.InvariantCulture|FormattableString\.Invariant\(|Format\(\s*(System\.Globalization\.)?CultureInfo\.InvariantCulture|Format\(\s*inv\s*,");
				if (formatted && !invariant) lines.Add(LineOf(m.Index));
			}
			return lines.ToList();
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
		}
	}
}
