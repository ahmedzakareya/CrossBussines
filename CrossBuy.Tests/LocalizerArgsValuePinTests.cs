using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	/// <summary>
	/// sg54: in a view, an IHtmlLocalizer / IViewLocalizer indexer with arguments followed by .Value hands back the
	/// UNFORMATTED text — LocalizedHtmlString.Value is the resource string before its arguments are applied — so the
	/// screen shows «{0}» raw (the store order's tab title read «Order {0}», the dental lab tooltip «Disinfected
	/// with {0}»). The formatted text is GetString(key, args).Value. This pin reads every view and refuses the
	/// pattern; it flags only names the same view injects as an HTML or view localizer (an IStringLocalizer's
	/// indexer formats its arguments, so SL["…{0}…", x].Value is correct). Reads source files only, no database.
	/// </summary>
	public class LocalizerArgsValuePinTests
	{
		// Empty by design: a new hit is fixed, not listed.
		private static readonly string[] Allowed = System.Array.Empty<string>();

		[Fact]
		public void No_view_reads_Value_off_an_html_localizer_indexer_with_arguments()
		{
			var views = Path.Combine(Root(), "CrossBuy", "Views");
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(views, "*.cshtml", SearchOption.AllDirectories))
			{
				var src = File.ReadAllText(f);
				var rel = Path.GetRelativePath(Path.Combine(Root(), "CrossBuy"), f).Replace('\\', '/');
				foreach (var name in HtmlLocalizerNames(src))
					foreach (var line in Hits(src, name))
					{
						var key = rel + ":" + line;
						if (!Allowed.Contains(key)) hits.Add(key);
					}
			}
			Assert.True(hits.Count == 0, "Use GetString(key, args).Value instead of [key, args].Value at: " + string.Join(", ", hits));
		}

		[Fact]
		public void The_scanner_sees_the_pattern_and_spares_the_correct_forms()
		{
			const string view = "@inject Microsoft.AspNetCore.Mvc.Localization.IHtmlLocalizer<X> T\n"
				+ "@inject Microsoft.Extensions.Localization.IStringLocalizer<X> SL\n"
				+ "<a title=\"@T[\"Disinfected with {0}\", c.Name].Value\"></a>\n"          // line 3: flagged
				+ "<a title=\"@T[\"Plain\"].Value\"></a>\n"                                   // no arguments
				+ "<a title=\"@T.GetString(\"Disinfected with {0}\", c.Name).Value\"></a>\n"  // the fix
				+ "<a title=\"@SL[\"Order {0}\", n].Value\"></a>\n"                           // string localizer formats
				+ "<a title=\"@T[\"k\" + Pick(a, b)].Value\"></a>\n"                          // comma inside a call only
				+ "<a>@T[\"{0} of {1}\", a, F(b, c)]</a>\n"                                  // rendered, not .Value
				+ "<a>@T[\"Angle {0}\", T[\"angs:\" + c].Value]</a>\n"                         // an inner .Value given as an argument
				+ "<a title=\"@T[\"{0} of {1}\", y, z].Value\"></a>\n";                        // line 10: two arguments, flagged
			Assert.Equal(new[] { "T" }, HtmlLocalizerNames(view));   // SL (line 6, same shape) is spared here: a string localizer formats
			Assert.Equal(new[] { 3, 10 }, Hits(view, "T"));
		}

		private static string[] HtmlLocalizerNames(string src) =>
			Regex.Matches(src, @"@inject\s+[\w.]*(?:IHtmlLocalizer|IViewLocalizer)\b(?:<[^>\r\n]*>)?\s+(\w+)")
				.Select(m => m.Groups[1].Value).Distinct().ToArray();

		/// <summary>The lines where NAME[ … , … ].Value appears with a comma at the indexer's own level.</summary>
		private static List<int> Hits(string src, string name)
		{
			var lines = new List<int>();
			foreach (Match m in Regex.Matches(src, @"(?<![\w.])" + Regex.Escape(name) + @"\["))
			{
				int i = m.Index + m.Length, depth = 0;
				var topComma = false;
				for (; i < src.Length; i++)
				{
					var ch = src[i];
					if (ch == '"')
					{
						for (i++; i < src.Length && src[i] != '"'; i++) if (src[i] == '\\') i++;
						continue;
					}
					if (ch == '(' || ch == '[' || ch == '{') depth++;
					else if (ch == ')' || ch == '}') depth--;
					else if (ch == ']') { if (depth == 0) break; depth--; }
					else if (ch == ',' && depth == 0) topComma = true;
					else if (ch == '\n') break;
				}
				if (i < src.Length && src[i] == ']' && topComma && string.CompareOrdinal(src, i + 1, ".Value", 0, 6) == 0)
					lines.Add(src.Take(m.Index).Count(c => c == '\n') + 1);
			}
			return lines;
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
		}
	}
}
