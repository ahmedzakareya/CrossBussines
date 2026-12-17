using System;
using System.IO;
using Xunit;

namespace CrossBuy.Tests
{
    // The shared multi-search field (cbTagify / cbServerList, 80+ list screens) drew Tagify's remove button as a cross:
    // the theme masks it with an × SVG and Tagify adds "×" in ::after. House rule: no cross in the UI. The chip now carries
    // a theme icon with a spoken «إزالة»/"Remove", and the theme's cross is switched off for it. DB-free: reads the two files.
    public class SearchChipRemoveIconTests
    {
        static string Read(params string[] parts)
        {
            var d = new DirectoryInfo(TestSourceRoot.Find());   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
            var p = new string[parts.Length + 2];
            p[0] = d.FullName; p[1] = "CrossBuy"; Array.Copy(parts, 0, p, 2, parts.Length);
            return File.ReadAllText(Path.Combine(p));
        }

        static string Js() => Read("wwwroot", "Backend-assets", "js", "crossbuy-tagify.js");

        [Fact]
        public void The_shared_search_component_has_no_cross_glyph()
        {
            var js = Js();
            foreach (var bad in new[] { "×", "&times;", "\\u00d7", "\\u00D7", "&#215;", "ki-cross" })
                Assert.DoesNotContain(bad, js);
        }

        [Fact]
        public void The_chip_template_keeps_tagifys_remove_class_and_carries_a_theme_icon_with_a_label()
        {
            var js = Js();
            var tpl = js.IndexOf("tag: function (tagData, ctx)", StringComparison.Ordinal);
            Assert.True(tpl > 0, "the chip must use our own tag template");
            var x = js.IndexOf("'<x class=\"' + s.classNames.tagX + ' cb-tag-x\" role=\"button\" title=\"' + removeLabel + '\" aria-label=\"' + removeLabel + '\">'", tpl, StringComparison.Ordinal);
            Assert.True(x > tpl, "Tagify removes a tag only when the click lands on classNames.tagX");
            Assert.Contains("'<i class=\"ki-outline ki-minus-circle\" aria-hidden=\"true\"></i></x>'", js);
            Assert.Contains("var removeLabel = isAr ? 'إزالة' : 'Remove';", js);
            Assert.Contains("cbTagify(qel, { suggestUrl: opts.suggestUrl, isAr: opts.isAr, onChange", js);
        }

        [Fact]
        public void The_theme_cross_is_switched_off_for_the_chip_and_its_icon_lets_the_click_through()
        {
            var css = Read("wwwroot", "Backend-assets", "css", "crossbuy-brand.css");
            Assert.Contains(".tagify .tagify__tag .tagify__tag__removeBtn.cb-tag-x{ -webkit-mask-image:none; mask-image:none; background:transparent;", css);
            Assert.Contains(".tagify .tagify__tag .tagify__tag__removeBtn.cb-tag-x:hover{ -webkit-mask-image:none; mask-image:none; background:transparent; color:#DC2626; }", css);
            Assert.Contains(".tagify .tagify__tag .tagify__tag__removeBtn.cb-tag-x::after{ display:none; content:none; }", css);
            Assert.Contains(".tagify__tag__removeBtn.cb-tag-x i{ pointer-events:none;", css);
        }
    }
}
