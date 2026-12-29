using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // The tooth-numbering assistant (dental phase 1a). DB-free: the sentence readers and the rule for which
    // notation a typed tooth is read in. Every label itself is HospitalToothNotation's, tested on its own.
    public class HospitalToothNotationPageTests
    {
        private const string Fdi = HospitalToothNotation.Fdi, Uni = HospitalToothNotation.Universal, Pal = HospitalToothNotation.Palmer;

        [Theory]
        [InlineData("ما رقم السن 16 في الترقيم الأمريكي؟", new[] { Uni })]
        [InlineData("What is tooth 16 in Universal?", new[] { Uni })]
        [InlineData("FDI 16 in Palmer", new[] { Fdi, Pal })]
        [InlineData("حوّل من بالمر إلى الدولي", new[] { Pal, Fdi })]
        [InlineData("ما نظام ترقيم الأسنان عندنا؟", new string[0])]
        public void Notations_are_read_in_the_order_they_are_said(string q, string[] expected)
            => Assert.Equal(expected, HospitalToothNotationPage.NotationsSaid(q));

        // Owner 2026-12-29: «ما رصيد الصندوق؟» on the task and accounting screens, «كم موظف عندنا؟» on the stock
        // screen and «ما الصفقات المفتوحة؟» on CRM were all answered with how this facility numbers teeth, because the
        // page's last branch answered unconditionally. It answers only a sentence about teeth now.
        [Theory]
        [InlineData("ما رقم السن 16 في الترقيم الأمريكي؟", true)]
        [InlineData("ما نظام ترقيم الأسنان عندنا؟", true)]
        [InlineData("FDI 16 in Palmer", true)]
        [InlineData("which tooth numbering do we use?", true)]
        [InlineData("الضرس ده رقمه كام؟", true)]
        [InlineData("ما رصيد الصندوق؟", false)]
        [InlineData("كم موظف عندنا؟", false)]
        [InlineData("ما الصفقات المفتوحة؟", false)]
        [InlineData("كم فاتورة مبيعات اليوم؟", false)]
        [InlineData("how many late tasks do I have?", false)]
        public void Only_a_sentence_about_teeth_is_this_pages_to_answer(string q, bool expected)
            => Assert.Equal(expected, HospitalToothNotationPage.AboutTeeth(q));

        [Theory]
        [InlineData("ما رقم السن 16 في الترقيم الأمريكي؟", "16")]
        [InlineData("السن ١٦ بالأمريكي", "16")]                  // Arabic-Indic digits
        [InlineData("what is 6┘ in FDI", "6┘")]
        [InlineData("tooth A in FDI", "A")]
        [InlineData("ما نظام الترقيم؟", null)]
        public void The_tooth_a_sentence_writes_is_read_as_typed(string q, string? expected)
            => Assert.Equal(expected, HospitalToothNotationPage.ToothSaid(q));

        [Theory]
        [InlineData(new[] { Uni }, Fdi, Fdi, Uni)]          // FDI facility asks for Universal: typed in FDI
        [InlineData(new[] { Fdi }, Uni, Uni, Fdi)]          // Universal facility asks for FDI: typed in Universal
        [InlineData(new[] { Uni }, Uni, Fdi, Uni)]          // asks for its own notation: the number is FDI
        [InlineData(new[] { Fdi }, Fdi, Uni, Fdi)]          // FDI asked of an FDI facility: read as Universal
        [InlineData(new[] { Pal, Fdi }, Uni, Pal, Fdi)]     // two named: first typed, second wanted
        public void Which_notation_a_typed_tooth_is_read_in(string[] said, string facility, string from, string to)
        {
            var r = HospitalToothNotationPage.Reading(said, facility);
            Assert.Equal(from, r.From);
            Assert.Equal(to, r.To);
        }

        [Fact]
        public void The_tooth_tabs_example_reads_back_through_the_service()
        {
            // "What is tooth 16 in Universal?" in an FDI facility: FDI 16 is Universal 3 and Palmer 6┘.
            var (from, to) = HospitalToothNotationPage.Reading(HospitalToothNotationPage.NotationsSaid("What is tooth 16 in Universal?"), Fdi);
            var fdi = HospitalToothNotation.Parse(HospitalToothNotationPage.ToothSaid("What is tooth 16 in Universal?"), from);
            Assert.Equal(16, fdi);
            Assert.Equal("3", HospitalToothNotation.Label(fdi!.Value, to));
            Assert.Equal("6┘", HospitalToothNotation.Label(16, Pal));
        }

        [Theory]
        [InlineData("كيف أحوّل المخطط إلى الترقيم الأمريكي؟", true, false)]
        [InlineData("How do I switch the chart to the American numbering?", true, false)]
        [InlineData("لماذا تُظهر المطالبة 16 والمخطط يقول 3؟", false, true)]
        [InlineData("Why does the claim show 16 when the chart says 3?", false, true)]
        [InlineData("ما نظام ترقيم الأسنان عندنا؟", false, false)]
        public void Switching_and_claims_are_told_apart(string q, bool switching, bool claims)
        {
            Assert.Equal(switching, HospitalToothNotationPage.AsksToSwitch(q));
            Assert.Equal(claims, HospitalToothNotationPage.AsksAboutClaims(q));
        }

        [Fact]
        public void The_page_is_registered_and_the_chart_carries_its_panel()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy", "Program.cs"))) root = root.Parent;
            Assert.NotNull(root);
            var program = string.Join("\n", File.ReadAllLines(Path.Combine(root!.FullName, "CrossBuy", "Program.cs"))
                .Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
            Assert.Contains("AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HospitalToothNotationPage>()", program);
            Assert.Contains("ViewData[\"PageAiKey\"] = CrossBuy.BL.Platform.Ai.Pages.HospitalToothNotationPage.PageKey",
                File.ReadAllText(Path.Combine(root.FullName, "CrossBuy", "Views", "Hospital", "DentalChart.cshtml")));
        }
    }
}
