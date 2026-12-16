using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
    // The suggested periodontitis stage read aloud on the dental chart (the hospital tab's e2a3a379), DB-free:
    // the stage is always HospitalPerioStaging.Suggest's.
    public class DentalPerioStageAssistantTests
    {
        // Sites stored DB·B·MB·DL·L·ML; interdental = 0, 2, 3, 5.
        private static HospitalPerioTooth T(int tooth, string depths, string rec = "0,0,0,0,0,0", int? mob = null, int? furc = null) =>
            new() { Tooth = tooth, Depths = depths, Recession = rec, Mobility = mob, Furcation = furc };

        private static readonly DateTime Day = new(2026, 12, 14);

        [Fact]
        public void Stage_III_from_loss_is_said_with_its_reason_and_that_the_dentist_decides()
        {
            var s = HospitalPerioStaging.Suggest(new[] { T(16, "5,3,3,3,3,3", "1,0,0,0,0,0"), T(26, "3,3,3,3,3,3"), T(36, "2,2,2,2,2,2") });
            var (spoken, facts) = DentalPerioStage.Say(s, "محمود", "Mahmoud", Day);
            Assert.Contains("المرحلة ⁦III⁩", spoken.Ar);
            Assert.Contains("⁦2026-12-14⁩", spoken.Ar);
            Assert.Contains("يؤكده الطبيب", spoken.Ar);
            Assert.Contains(facts, f => f.Ar.Contains("أسوأ فقد ارتباط بين الأسنان ⁦6⁩ ملم"));
        }

        [Fact]
        public void Mobility_raising_III_to_IV_is_said()
        {
            var s = HospitalPerioStaging.Suggest(new[] { T(16, "6,3,3,3,3,3", mob: 2) });
            Assert.Equal(4, s.Stage);
            var (spoken, facts) = DentalPerioStage.Say(s, "محمود", "Mahmoud", Day);
            Assert.Contains("⁦IV⁩", spoken.Ar);
            Assert.Contains(facts, f => f.Ar.Contains("ترفع المرحلة الثالثة إلى الرابعة"));
        }

        [Fact]
        public void No_loss_says_no_stage()
        {
            var s = HospitalPerioStaging.Suggest(new[] { T(16, "0,0,0,0,0,0") });
            Assert.Null(s.Stage);
            Assert.Contains("فلا مرحلة التهاب دواعم مقترحة", DentalPerioStage.Say(s, "محمود", "Mahmoud", Day).Spoken.Ar);
        }

        [Theory]
        [InlineData("L", "موضعي")]
        [InlineData("G", "معمَّم")]
        [InlineData("MI", "الأرحاء الأولى والقواطع")]
        public void Extent_in_words(string e, string ar) => Assert.Contains(ar, DentalPerioStage.Extent(e).Ar);

        [Theory]
        [InlineData("ما مرحلة التهاب دواعم السن المقترحة لمحمود سعيد؟", true)]
        [InlineData("what is the suggested perio stage for MRN-100023?", true)]
        [InlineData("ما رقم السن 16 في الترقيم الأمريكي؟", false)]
        [InlineData("كيف أقارن فحوص اللثة؟", false)]
        public void Asks_stage(string q, bool yes) => Assert.Equal(yes, DentalPerioStage.AsksStage(q));

        private sealed record P(string Name, string NameEn, string Mrn);
        private static readonly P[] People = { new("محمود سعيد عثمان", "Mahmoud Saeed", "MRN-100023"), new("منى علي", "Mona Ali", "MRN-100004"), new("محمود حسن", "Mahmoud Hassan", "MRN-100030") };

        [Theory]
        [InlineData("ما مرحلة التهاب اللثة المقترحة لمحمود سعيد؟", "MRN-100023")]
        [InlineData("perio stage for MRN-100004", "MRN-100004")]
        public void The_patient_is_named(string q, string mrn)
        {
            var n = DentalPerioStage.Named(q, People, p => p.Name, p => p.NameEn, p => p.Mrn);
            Assert.Equal(mrn, Assert.Single(n).Mrn);
        }

        [Fact]
        public void A_shared_first_name_asks_which()
            => Assert.Equal(2, DentalPerioStage.Named("ما مرحلة التهاب اللثة لمحمود؟", People, p => p.Name, p => p.NameEn, p => p.Mrn).Count);

        [Fact]
        public void The_chart_page_carries_the_subject()
            => Assert.Contains(AskVocabulary.PerioStage, PageAiInstances.All<IPageAi>().OfType<HospitalToothNotationPage>().Single().Subjects);
    }
}
