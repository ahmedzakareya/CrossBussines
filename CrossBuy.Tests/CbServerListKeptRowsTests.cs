using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
    // cbServerList (crossbuy-tagify.js) writes a list's rows into tbody#rows. 31 hospital lists keep their #loadingRow and
    // #emptyRow INSIDE that tbody, and the write wiped them out of the page: no spinner, no "nothing matches", and a failed
    // load showed a bare table instead of its red error. fill() now puts back, first and in their order, only the rows that
    // were inside; for the 57 screens that keep them outside it is the old write. DB-free: reads the script and the views.
    public class CbServerListKeptRowsTests
    {
        static string Root() => new DirectoryInfo(TestSourceRoot.Find()).FullName;
        static string Js() => File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "Backend-assets", "js", "crossbuy-tagify.js"));

        [Fact]
        public void The_rows_inside_the_list_body_are_kept_first_and_in_their_order()
        {
            var js = Js();
            // only the rows that sit inside #rows are kept: for the outside screens the list is empty and fill is the old write
            Assert.Contains("var kept = [loading, empty].filter(function (x) { return x && body && x.parentNode === body; });", js);
            Assert.Contains("body.innerHTML = html;\n            for (var i = kept.length - 1; i >= 0; i--) body.insertBefore(kept[i], body.firstChild);", js.Replace("\r\n", "\n"));
            // the one write into #rows is fill's own: the start of a load, its rows, and its failure all go through it
            Assert.Equal(1, Regex.Matches(js, @"\bbody\.innerHTML\s*=").Count);
            Assert.Equal(2, Regex.Matches(js, @"\bfill\(''\);").Count);
            Assert.Equal(1, Regex.Matches(js, @"\bfill\(html\);").Count);
        }

        [Fact]
        public void A_failed_load_shows_its_error_in_the_empty_rows_own_cell()
        {
            var js = Js();
            // a <tr> takes the red error in its cell, its markup first given back; a block element takes it directly, as before
            Assert.Contains("if (empty.tagName === 'TR') { empty.innerHTML = emptyHtml; cell = empty.querySelector('td, th'); }", js);
            Assert.Contains("(cell || empty).innerHTML = errHtml;", js);
            Assert.Contains("'<div class=\"text-danger fw-semibold\">' + msg + '</div>'", js);
        }

        [Fact]
        public void Every_list_screen_keeps_its_two_rows_wholly_inside_or_wholly_outside_the_list_body()
        {
            // the two layouts fill() serves; a screen with one row in and one out would get its spinner and its message apart
            var inside = 0; var outside = 0;
            foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views"), "*.cshtml", SearchOption.AllDirectories))
            {
                var t = File.ReadAllText(f);
                if (!t.Contains("cbServerList(")) continue;
                var m = Regex.Match(t, "<tbody[^>]*id=\"rows\"[^>]*>(.*?)</tbody>", RegexOptions.Singleline);
                if (!m.Success) continue;
                bool l = m.Groups[1].Value.Contains("id=\"loadingRow\""), e = m.Groups[1].Value.Contains("id=\"emptyRow\"");
                if (l != e && t.Contains("id=\"loadingRow\"") && t.Contains("id=\"emptyRow\"")) Assert.Fail(Path.GetFileName(f) + ": one row inside #rows, one outside");
                if (l && e) inside++; else outside++;
            }
            Assert.True(inside > 0 && outside > 0, $"inside {inside}, outside {outside}");
        }
    }
}
