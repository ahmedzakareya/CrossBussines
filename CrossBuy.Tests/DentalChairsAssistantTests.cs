using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
    // The chair schedule's assistant on dental visit notes (the hospital tab's dental p1, 2af74ed7), DB-free:
    // the template is always HospitalDentalNotePack.ForProcedure's.
    public class DentalChairsAssistantTests
    {
        [Theory]
        [InlineData(HospitalDentalCategory.Endodontic, null, "DENT-ENDO")]
        [InlineData(HospitalDentalCategory.Preventive, "D4341", "DENT-PERIO")]   // a D4xxx code wins over its category
        [InlineData(HospitalDentalCategory.Cosmetic, null, "DENT-REST")]
        [InlineData(HospitalDentalCategory.Surgery, "D7140", "DENT-SURG")]
        public void The_template_said_is_the_packs(string cat, string? cdt, string code)
        {
            var (spoken, facts) = DentalChairsPage.SayTemplate(cat, cdt, null, null);
            Assert.Contains("⁦" + code + "⁩", spoken.Ar);
            Assert.NotEmpty(facts);
        }

        [Fact]
        public void An_examination_opens_no_template()
        {
            var (spoken, facts) = DentalChairsPage.SayTemplate(HospitalDentalCategory.Diagnostic, null, null, null);
            Assert.Contains("لا يفتح قالب", spoken.Ar);
            var child = Assert.Single(facts);              // only the child's answer, which differs
            Assert.Contains("DENT-PEDO", child.Ar);
        }

        // e2a3a379: ForVisit is age-aware. A child gets the procedure note plus the paediatric one; a child's preventive
        // visit the paediatric note alone; an adult perio visit the periodontal diagnosis first.
        [Theory]
        [InlineData(HospitalDentalCategory.Restorative, null, 8, "DENT-REST", "DENT-PEDO")]
        [InlineData(HospitalDentalCategory.Preventive, null, 8, "DENT-PEDO", null)]
        [InlineData(HospitalDentalCategory.Preventive, "D4341", 40, "DENT-PDX", "DENT-PERIO")]
        public void The_age_said_picks_the_visit_notes(string cat, string? cdt, int age, string first, string? second)
        {
            var s = DentalChairsPage.SayTemplate(cat, cdt, null, null, age).Spoken.Ar;
            Assert.Contains("⁦" + first + "⁩", s);
            if (second != null) Assert.True(s.IndexOf(first, StringComparison.Ordinal) < s.IndexOf(second, StringComparison.Ordinal));
            Assert.Contains("عمره ⁦" + age + "⁩", s);
        }

        [Fact]
        public void With_no_age_the_child_answer_is_said_beside_the_adult_one()
        {
            var (spoken, facts) = DentalChairsPage.SayTemplate(HospitalDentalCategory.Restorative, null, null, null);
            Assert.DoesNotContain("DENT-PEDO", spoken.Ar);
            Assert.Contains(facts, f => f.Ar.Contains("لطفل دون ⁦".TrimEnd('⁦')) && f.Ar.Contains("DENT-PEDO"));
        }

        [Theory]
        [InlineData("أي ملاحظة يفتحها علاج العصب لطفل عمره 8؟", 8)]
        [InlineData("ملاحظة الحشوة لمريض ٩ سنوات", 9)]
        [InlineData("which note for a filling, patient aged 40?", 40)]
        [InlineData("أي ملاحظة يفتحها الإجراء D4341؟", null)]
        public void The_age_is_read(string q, int? age) => Assert.Equal(age == null ? null : (decimal?)age, DentalChairsPage.AgeSaid(q));

        [Fact]
        public void The_restoration_fields_are_named_and_required_ones_marked()
        {
            var t = HospitalDentalNotePack.Templates.Single(x => x.Code == "DENT-REST");
            var all = string.Join(" ", DentalChairsPage.Fields(t).Select(f => f.Ar));
            Assert.Contains("(إلزامي)", all);
            Assert.DoesNotContain("LOCAL-DENT-", all);   // concept codes are said by name, never raw
        }

        [Fact]
        public void No_template_field_is_said_as_a_raw_code()
        {
            foreach (var t in HospitalDentalNotePack.Templates)
                Assert.DoesNotContain("LOCAL-DENT-", string.Join(" ", DentalChairsPage.Fields(t).Select(f => f.Ar + f.En)));
        }

        [Theory]
        [InlineData("أي ملاحظة يفتحها علاج العصب؟", HospitalDentalCategory.Endodontic)]
        [InlineData("which note does a root canal open?", HospitalDentalCategory.Endodontic)]
        [InlineData("أي قالب ملاحظة للخلع؟", HospitalDentalCategory.Surgery)]
        [InlineData("ملاحظة التاج", HospitalDentalCategory.Prosthetic)]
        [InlineData("ملاحظة الزرعة", HospitalDentalCategory.Implant)]
        [InlineData("ملاحظة الحشوة", HospitalDentalCategory.Restorative)]
        public void A_category_is_read_from_plain_words(string q, string cat) => Assert.Equal(cat, DentalChairsPage.CategorySaid(q));

        [Theory]
        [InlineData("لماذا لا يظهر زر ملاحظة الزيارة؟", true)]
        [InlineData("why is there no Visit note button?", true)]
        [InlineData("أي ملاحظة يفتحها علاج العصب؟", false)]
        public void Why_no_button(string q, bool yes) => Assert.Equal(yes, DentalChairsPage.AsksWhyNoButton(q));

        [Theory]
        [InlineData("أي ملاحظة يفتحها علاج العصب؟", true)]
        [InlineData("which template does a filling open?", true)]
        [InlineData("كم زيارة اليوم؟", false)]
        public void Asks_note(string q, bool yes) => Assert.Equal(yes, DentalChairsPage.AsksNote(q));

        [Theory]
        [InlineData("أي ملاحظة يفتحها الإجراء D4341؟", "D4341")]
        [InlineData("which note for d2391?", "D2391")]
        [InlineData("ملاحظة الخطة TP-2026-0005", null)]
        public void The_cdt_code_is_read(string q, string? code) => Assert.Equal(code, DentalChairsPage.CdtSaid(q));

        [Fact]
        public void Scaling_is_read_as_perio()
        {
            Assert.True(DentalChairsPage.PerioSaid("أي ملاحظة للتقليح وتسوية الجذور؟"));
            Assert.Contains("DENT-PERIO", DentalChairsPage.SayTemplate(HospitalDentalCategory.Preventive, "D4341", null, null).Spoken.En);
        }

        [Fact]
        public void The_page_is_registered_with_its_task_and_subject()
        {
            var page = PageAiInstances.All<IPageAi>().OfType<DentalChairsPage>().Single();
            Assert.Contains(AskVocabulary.DentalNotes, page.Subjects);
            Assert.Equal(CrossBuy.BL.HospitalActions.Consult, page.Tasks.Single(t => t.Key == "hospital.dental.visit-note").Action);
            var program = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Program.cs"));
            Assert.Contains("Pages.DentalChairsPage>", program);
        }

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "Program.cs"))) d = d.Parent;
            return d!.FullName;
        }
    }
}
