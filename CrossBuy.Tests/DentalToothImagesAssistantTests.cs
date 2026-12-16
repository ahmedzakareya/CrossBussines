using CrossBuy.BL;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // A tooth's images on the dental chart (the hospital tab's b73d5cbf), DB-free: the list is ForToothAsync's, the tiles are
    // HospitalRadImageRules.Groups'; the page only says them.
    public class DentalToothImagesAssistantTests
    {
        private static HospitalRadImageRow Pic(int id, int order) => new(id, order, "p.jpg", null, new DateTime(2026, 12, 1));
        private static HospitalRadImageRow Dcm(int id, int order, string series) => new(id, order, "i.dcm", null, new DateTime(2026, 12, 1), HospitalRadImageRules.Dicom, series);

        private static HospitalToothImageOrder O(int id, string acc, int day, string status, params HospitalRadImageRow[] files)
            => new(id, acc, "أشعة ذروية", "Periapical X-ray", "XRay", status, new DateTime(2026, 12, day), new[] { 36 }, files);

        [Fact]
        public void Orders_are_counted_with_their_files_and_the_newest_named()
        {
            var orders = HospitalToothImageRules.Order(new[]
            {
                O(1, "RAD-000010", 2, HospitalRadStatus.Signed, Pic(1, 1), Pic(2, 1)),
                O(2, "RAD-000014", 9, HospitalRadStatus.Reporting, Dcm(3, 2, "1.2.3"), Dcm(4, 2, "1.2.3"), Pic(5, 2)),
            });
            var (spoken, facts) = DentalToothImages.Say(orders, "⁦36⁩", "سامي", "Sami");
            Assert.Contains("طلبا أشعة مربوطان بهذه السن، فيهما", spoken.Ar);
            Assert.Contains("أحدثهما", spoken.Ar);
            Assert.Contains("فيهما 4 ملفات", spoken.Ar);   // two pictures + one series of two DICOM files + one picture
            Assert.Contains("⁦RAD-000014⁩ بتاريخ ⁦2026-12-09⁩", spoken.Ar);
            Assert.Contains("للسن ⁦36⁩ عند المريض سامي", spoken.Ar);
            Assert.Equal(2, facts.Count);
            Assert.StartsWith("⁦RAD-000014⁩", facts[0].Ar);   // newest first
            Assert.Contains("صورة واحدة وسلسلة ⁦DICOM⁩ واحدة", facts[0].Ar);
            Assert.Contains("انتهى التصوير وينتظر التقرير", facts[0].Ar);
            Assert.Contains("صورتان", facts[1].Ar);
            Assert.Contains("1 picture and 1 DICOM series", facts[0].En);
        }

        [Fact]
        public void One_order_agrees_in_the_singular_and_no_waw_glues_onto_an_isolate()
        {
            // RAD-000010 as it is live: one JPEG and three DICOM series (CT axial, PA, a scanned film).
            var o = O(10, "RAD-000010", 13, HospitalRadStatus.Reporting, Pic(1, 10), Dcm(2, 10, "ct"), Dcm(3, 10, "ct"), Dcm(4, 10, "pa"), Dcm(5, 10, "film"));
            var (spoken, facts) = DentalToothImages.Say(new[] { o }, "⁦36⁩", "سامي", "Sami");
            Assert.Contains("طلب أشعة واحد مربوط بهذه السن، فيه 4 ملفات، وهو ⁦RAD-000010⁩", spoken.Ar);
            Assert.Contains("صورة واحدة و3 سلاسل ⁦DICOM⁩", facts[0].Ar);
            // ordinal: a culture-aware compare skips the invisible isolate and finds the «و» of «صور»
            Assert.False((spoken.Ar + string.Concat(facts.Select(f => f.Ar))).Contains("و\u2066", StringComparison.Ordinal));
        }

        [Fact]
        public void An_order_with_no_file_still_counts()
            => Assert.Contains("لا ملف مرفق بعد", DentalToothImages.Line(O(1, "RAD-000020", 3, HospitalRadStatus.Scheduled)).Ar);

        [Fact]
        public void None_tagged_says_where_teeth_are_tagged()
        {
            var (spoken, facts) = DentalToothImages.Say(Array.Empty<HospitalToothImageOrder>(), "⁦36⁩", "سامي", "Sami");
            Assert.Contains("لم تُربط أي صورة أشعة", spoken.Ar);
            Assert.Contains("«الأشعة والصور»", spoken.Ar);
            Assert.Empty(facts);
        }

        [Theory]
        [InlineData("أي صور الأشعة تُظهر السن 36 للمريض سامي؟", true)]
        [InlineData("which x-rays show tooth 36 for MRN-100025?", true)]
        [InlineData("صور السن ١١ لمنى", true)]
        [InlineData("ما رقم السن 16 في الترقيم الأمريكي؟", false)]
        [InlineData("أي صور الأشعة لسامي؟", false)]   // no tooth
        public void Asks_images(string q, bool yes) => Assert.Equal(yes, DentalToothImages.AsksImages(q));

        [Theory]
        [InlineData("أي صور الأشعة تُظهر السن 36 للمريض سامي؟")]
        [InlineData("which x-rays show tooth 36 for MRN-100025?")]
        public void The_dental_chart_outbids_every_other_page_on_a_tooths_images(string q)
        {
            var pages = PageAiInstances.All<IPageAi>();
            var said = ArabicLexicon.Said(q);
            static int Claim(HashSet<string> s, IPageAi p) => p.Subjects.SelectMany(AskVocabulary.Of).Select(ph => ArabicLexicon.Weigh(s, ph)).DefaultIfEmpty(0).Max();
            var me = pages.OfType<HospitalToothNotationPage>().Single();
            int mine = Claim(said, me);
            Assert.True(mine > 0);
            var rivals = pages.Where(p => p != me && Claim(said, p) >= mine).Select(p => p.Page + "=" + Claim(said, p)).ToList();
            Assert.True(rivals.Count == 0, $"«{q}» at {mine} is also claimed by {string.Join(", ", rivals)}");
        }
    }
}
