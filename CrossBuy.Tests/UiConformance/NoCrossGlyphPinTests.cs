using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests.UiConformance
{
    // House rule (owner): no cross symbol anywhere in the UI. Cross sweeps 1-8 replaced every one:
    //   close  -> ki-exit-right cb-close, titled «إغلاق»/"Close";
    //   remove / stop / no / failed -> ki-minus-circle (ki-minus-square for the square form);
    //   ki-arrow-two-diagonals (it draws an X) -> ki-arrow-right-left.
    // This pin keeps them out. The multiplication sign stays legal in TEXT (2×3 mm, qty×4); it is banned
    // only as the whole content of an element, which is how it acts as a close/remove button.
    // DB-free: reads source files only.
    public class NoCrossGlyphPinTests
    {
        static readonly string[] UiRoots =
        {
            "Views", Path.Combine("wwwroot", "js"), Path.Combine("wwwroot", "Backend-assets", "js"),
            Path.Combine("wwwroot", "css"), Path.Combine("wwwroot", "Backend-assets", "css"),
        };

        // C# that hands an icon class to a view (timeline, menu, report catalogue, presenters).
        static readonly string[] CodeRoots = { "BL", "Models", "Controllers" };

        static readonly Regex Banned = new(
            @"ki-cross|ki-arrow-two-diagonals|&times;|&#215;|\\u00[dD]7|[\u2715\u2716\u2717\u2718\u274C]" +
            @"|[""'](cross|cross-circle|cross-square)[""']",
            RegexOptions.Compiled);

        static readonly Regex TimesAsContent = new(@">\s*\u00D7\s*<", RegexOptions.Compiled);

        // A C# string literal opened by HtmlString( that reaches a Razor @( before it closes; \" is an
        // escaped quote, not the end of the string.
        static readonly Regex RazorInHtmlString = new(@"HtmlString\(\s*\$?""(?:[^""\\]|\\.)*@\(", RegexOptions.Compiled);

        static readonly Regex IconInCode = new(@"ki-cross|ki-arrow-two-diagonals", RegexOptions.Compiled);

        static string AppRoot() => Path.Combine(TestSourceRoot.Find(), "CrossBuy");

        static IEnumerable<string> Files(string root, params string[] extensions)
        {
            var dir = Path.Combine(AppRoot(), root);
            if (!Directory.Exists(dir)) { return Enumerable.Empty<string>(); }
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Where(f => extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "plugins" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .Where(f => !f.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetFileName(f).StartsWith("style.bundle", StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetFileName(f).StartsWith("plugins.bundle", StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetFileName(f).StartsWith("widgets.bundle", StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetFileName(f).StartsWith("scripts.bundle", StringComparison.OrdinalIgnoreCase));
        }

        static string Rel(string f) => Path.GetRelativePath(AppRoot(), f).Replace('\\', '/');

        // CSS comments may NAME the thing they switch off (the brand file explains how it hides the
        // theme's "&times;"); only rules count there.
        static string Code(string file) => file.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
            ? Regex.Replace(File.ReadAllText(file), @"/\*.*?\*/", m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline)
            : File.ReadAllText(file);

        static List<string> Scan(IEnumerable<string> files, Regex rx)
        {
            var hits = new List<string>();
            foreach (var f in files)
            {
                var lines = Code(f).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var m = rx.Match(lines[i]);
                    if (m.Success) { hits.Add($"{Rel(f)}:{i + 1} — {m.Value}"); }
                }
            }
            return hits;
        }

        [Fact]
        public void No_view_script_or_stylesheet_draws_a_cross()
        {
            var hits = Scan(UiRoots.SelectMany(r => Files(r, ".cshtml", ".js", ".css")), Banned);
            Assert.True(hits.Count == 0, "Cross symbol in the UI:\n" + string.Join("\n", hits));
        }

        [Fact]
        public void The_multiplication_sign_is_never_a_button_by_itself()
        {
            var hits = Scan(UiRoots.SelectMany(r => Files(r, ".cshtml", ".js")), TimesAsContent);
            Assert.True(hits.Count == 0, "× used as an element's whole content (a close/remove control):\n" + string.Join("\n", hits));
        }

        [Fact]
        public void No_code_hands_a_view_a_cross_icon()
        {
            var hits = Scan(CodeRoots.SelectMany(r => Files(r, ".cs")), IconInCode);
            Assert.True(hits.Count == 0, "Cross icon class in C#:\n" + string.Join("\n", hits));
        }

        // 91a4727a broke the build by putting a Razor close label, @(…), inside HtmlString("…"): Razor
        // does not run inside a C# string. The fix (Cssd) joins a C# variable instead; that stays legal.
        [Fact]
        public void No_Razor_expression_inside_an_HtmlString_literal()
        {
            var hits = Scan(Files("Views", ".cshtml"), RazorInHtmlString);
            Assert.True(hits.Count == 0, "Razor @( inside HtmlString(\"…\"):\n" + string.Join("\n", hits));
        }

        [Fact]
        public void The_HtmlString_pattern_catches_the_91a4727a_form_and_passes_the_fix()
        {
            Assert.Matches(RazorInHtmlString, "new HtmlString(\"<div title=\\\"@(isAr ? \\\"x\\\" : \\\"y\\\")\\\">\")");
            Assert.DoesNotMatch(RazorInHtmlString, "new HtmlString(\"<div title=\\\"\" + l + \"\\\"><i class=\\\"cb-close\\\"></i>\")");
        }

        // The pin must bite: every pattern catches the form it exists for.
        [Theory]
        [InlineData("<i class=\"ki-outline ki-cross fs-2\"></i>")]
        [InlineData("<i class=\"ki-duotone ki-cross-circle\"></i>")]
        [InlineData("<i class=\"ki-outline ki-arrow-two-diagonals\"></i>")]
        [InlineData("<span>&times;</span>")]
        [InlineData("x.innerHTML = '\\u00d7';")]
        [InlineData("<button>\u2715</button>")]
        [InlineData("'\u274C'")]
        [InlineData("ki-@(on ? \"cross\" : \"check\")")]
        public void The_banned_pattern_catches(string sample) => Assert.Matches(Banned, sample);

        [Theory]
        [InlineData("<b>12.0×4.5 mm</b>")]
        [InlineData("'<td>' + qty + '×</td>'")]
        [InlineData("w.toFixed(1) + \"×\" + h.toFixed(1)")]
        [InlineData("<i class=\"ki-outline ki-minus-circle\"></i>")]
        public void Text_multiplication_and_the_minus_pass(string sample)
        {
            Assert.DoesNotMatch(Banned, sample);
            Assert.DoesNotMatch(TimesAsContent, sample);
        }
    }
}
