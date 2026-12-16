using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
    // The orthodontic ceph tracings read aloud (the hospital tab's 985f7df7 / 1980b9fd), DB-free: every angle and band is
    // HospitalCephRules.Analyse's; the page only says it and picks the tracings the screen picks.
    public class DentalCephAssistantTests
    {
        private static HospitalCephMeasure M(string code, decimal? v, decimal norm, decimal sd)
            => new(code, v, norm, sd, v is decimal x ? (x < norm - sd ? "Low" : x > norm + sd ? "High" : "Normal") : null);

        /// The case-4 tracing as the screen shows it: class I, low angle, interincisal high.
        private static HospitalCephAnalysis A(decimal anb = 2.1m, decimal? snmp = 25.0m, decimal ii = 159.2m, string? cls = "I")
            => new(new[]
            {
                M("SNA", 83.1m, 82, 2), M("SNB", 83.1m - anb, 80, 2), M("ANB", anb, 2, 2), M("SNMP", snmp, 32, 5),
                M("FMA", 22.0m, 25, 5), M("IMPA", 92.0m, 90, 5), M("U1SN", 101.0m, 103, 6), M("II", ii, 131, 6),
            }, cls, snmp is decimal s ? (s > 37 ? "High" : s < 27 ? "Low" : "Normal") : null, Array.Empty<string>());

        private static DentalCephPage.Tracing T(int day, HospitalCephAnalysis a, string stage = HospitalCephStage.Initial)
            => new(new DateTime(2026, 12, day), stage, a);

        [Fact]
        public void The_class_is_said_with_ANB_and_the_vertical_pattern()
        {
            var (spoken, facts) = DentalCephPage.SayClass("OR-0004", "سارة", "Sara", T(14, A()));
            Assert.Contains("الصنف ⁦I⁩", spoken.Ar);
            Assert.Contains("⁦ANB 2.1°⁩", spoken.Ar);
            Assert.Contains("زاوية منخفضة", spoken.Ar);
            Assert.Contains("⁦OR-0004⁩", spoken.Ar);
            Assert.Contains("class I (ANB 2.1°), low angle", spoken.En);
            Assert.Equal(8, facts.Count);
        }

        [Fact]
        public void No_ANB_says_which_landmarks_it_needs()
        {
            var a = new HospitalCephAnalysis(A().Measures.Select(m => m.Code is "ANB" or "SNB" ? m with { Value = null, Band = null } : m).ToList(), null, "Low", new[] { "B" });
            var (spoken, _) = DentalCephPage.SayClass("OR-0004", "سارة", "Sara", T(14, a));
            Assert.Contains("غير محسوب بعد", spoken.Ar);
            Assert.Contains("⁦B⁩", spoken.Ar);
        }

        [Fact]
        public void Out_of_norm_lists_only_the_angles_outside_with_direction()
        {
            var (spoken, facts) = DentalCephPage.SayOutOfNorm("OR-0004", "سارة", "Sara", T(14, A()));
            Assert.Contains("⁦2⁩ من أصل ⁦8⁩", spoken.Ar);
            Assert.Contains("للمريض سارة", spoken.Ar);
            Assert.Equal(2, facts.Count);
            Assert.Contains(facts, f => f.Ar.Contains("الزاوية بين القواطع ⁦159.2°⁩ — أعلى من المعدل (⁦131 ± 6⁩)"));
            Assert.Contains(facts, f => f.Ar.Contains("⁦SN-MP⁩ ⁦25.0°⁩ — أدنى من المعدل"));
        }

        [Fact]
        public void All_within_the_norm_is_said_so()
        {
            var (spoken, _) = DentalCephPage.SayOutOfNorm("OR-0004", "سارة", "Sara", T(14, A(snmp: 32m, ii: 131m)));
            Assert.Contains("كل الزوايا المقيسة", spoken.Ar);
        }

        [Fact]
        public void The_change_compares_the_first_tracing_with_the_latest()
        {
            var live = new[] { T(1, A(anb: 5.0m, cls: "II")), T(8, A(anb: 4.0m, cls: "I"), HospitalCephStage.Progress), T(15, A(anb: 3.2m, cls: "I"), HospitalCephStage.Final) };
            var (spoken, facts) = DentalCephPage.SayChange("OR-0004", "سارة", "Sara", live, null);
            Assert.Contains("⁦ANB⁩", spoken.Ar);
            Assert.Contains("من ⁦5.0°⁩", spoken.Ar);
            Assert.Contains("إلى ⁦3.2°⁩", spoken.Ar);
            Assert.Contains("⁦−1.8°⁩", spoken.Ar);
            Assert.Contains("⁦2026-12-01⁩", spoken.Ar);
            Assert.Contains("⁦2026-12-15⁩", spoken.Ar);
            Assert.Contains(facts, f => f.Ar.Contains("الصنف الهيكلي من ⁦II⁩ إلى ⁦I⁩"));
        }

        [Fact]
        public void One_tracing_cannot_be_compared()
        {
            var (spoken, facts) = DentalCephPage.SayChange("OR-0004", "سارة", "Sara", new[] { T(14, A()) }, "ANB");
            Assert.Contains("تحتاج تتبعين", spoken.Ar);
            Assert.Contains("⁦2026-12-14⁩", spoken.Ar);
            Assert.Empty(facts);
        }

        [Fact]
        public void A_named_measure_is_compared_instead_of_ANB()
        {
            var live = new[] { T(1, A(snmp: 30m)), T(15, A(snmp: 33.5m)) };
            var (spoken, _) = DentalCephPage.SayChange("OR-0004", "سارة", "Sara", live, DentalCephPage.CodeSaid("how did SN-MP change since the start?"));
            Assert.Contains("SN-MP", spoken.En);
            Assert.Contains("+3.5°", spoken.En);
        }

        [Theory]
        [InlineData("ما الصنف الهيكلي لهذا المريض؟", true)]
        [InlineData("أي الزوايا خارج المعدل؟", true)]
        [InlineData("كيف تغيرت ANB منذ البداية؟", true)]
        [InlineData("what is the skeletal class of OR-0004?", true)]
        [InlineData("which angles are out of norm?", true)]
        [InlineData("كم قسطًا متأخرًا في حالات التقويم؟", false)]
        [InlineData("ما المرحلة المقترحة لالتهاب اللثة؟", false)]
        public void Asks_ceph(string q, bool yes) => Assert.Equal(yes, DentalCephPage.AsksCeph(q));

        [Theory]
        [InlineData("كيف تغيرت ANB منذ البداية؟", true)]
        [InlineData("how did ANB change since the start?", true)]
        [InlineData("ما الصنف الهيكلي لـ OR-0004؟", false)]
        public void Asks_change(string q, bool yes) => Assert.Equal(yes, DentalCephPage.AsksChange(q));

        [Theory]
        [InlineData("كيف تغيرت SNB؟", "SNB")]
        [InlineData("how did the interincisal angle change", "II")]
        [InlineData("كيف تغيرت الزاوية بين القواطع؟", "II")]
        [InlineData("U1-SN since the start", "U1SN")]
        [InlineData("كيف تغيرت منذ البداية؟", null)]
        public void The_measure_is_read(string q, string? code) => Assert.Equal(code, DentalCephPage.CodeSaid(q));

        private static readonly DentalCephPage.CaseRow[] Cases =
        {
            new(4, "OR-0004", "Active", "سارة محمد", "Sara Mohamed", "MRN-100025", new[] { T(14, A()) }),
            new(5, "OR-0005", "Active", "منى علي", "Mona Ali", "MRN-100004", Array.Empty<DentalCephPage.Tracing>()),
            new(6, "OR-0006", "Completed", "سارة محمد", "Sara Mohamed", "MRN-100025", Array.Empty<DentalCephPage.Tracing>()),
        };

        [Theory]
        [InlineData("ما الصنف الهيكلي لـ OR-0005؟", 5)]
        [InlineData("what is the skeletal class of or 4", -1)]
        [InlineData("ما الصنف الهيكلي لسارة؟", 4)]                  // two cases: the one with the tracing speaks
        [InlineData("which angles are out of norm for MRN-100004?", 5)]
        public void The_case_is_named(string q, int id)
        {
            var n = DentalCephPage.Named(q, Cases);
            if (id < 0) Assert.Empty(n); else Assert.Equal(id, Assert.Single(n).Id);
        }

        [Fact]
        public void No_name_names_no_case() => Assert.Empty(DentalCephPage.Named("ما الصنف الهيكلي لهذا المريض؟", Cases));

        [Theory]
        [InlineData("ما الصنف الهيكلي لهذا المريض؟")]
        [InlineData("أي الزوايا خارج المعدل لـ OR-0004؟")]
        [InlineData("what is the skeletal class of OR-0004?")]
        public void The_ceph_page_outbids_every_other_page_on_its_questions(string q)
        {
            var pages = PageAiInstances.All<IPageAi>();
            var said = ArabicLexicon.Said(q);
            static int Claim(HashSet<string> s, IPageAi p) => p.Subjects.SelectMany(AskVocabulary.Of).Select(ph => ArabicLexicon.Weigh(s, ph)).DefaultIfEmpty(0).Max();
            var me = pages.Single(p => p.Page == DentalCephPage.PageKey);
            int mine = Claim(said, me);
            Assert.True(mine > 0, $"«{q}» is not claimed by the ceph page");
            var rivals = pages.Where(p => p != me && Claim(said, p) >= mine).Select(p => p.Page).ToList();
            Assert.True(rivals.Count == 0, $"«{q}» at {mine} is also claimed by {string.Join(", ", rivals)}");
        }

        [Theory]
        [InlineData("كيف تغيرت ANB منذ البداية لـ OR-0004؟")]
        [InlineData("كيف تغيرت SNB منذ أول تتبع؟")]
        [InlineData("how did ANB change since the start?")]
        public void A_change_question_is_not_taken_by_a_how_to_task(string q)
        {
            // Live 2026-12-16: «كيف تغيرت ANB منذ البداية» came back as the dental chart's compare steps.
            var said = HowToMatch.Said(q);
            var how = HowToMatch.HowWords();
            int Count(IEnumerable<string> words) => HowToMatch.Measure(said, how, words).Item2.Count;
            var tasks = PageAiInstances.All<IPageAi>().Where(p => p.Module == EntityRegistry.ScopeHospital).SelectMany(p => p.Tasks)
                .Select(t => (t.Key, n: Count(t.Keywords.Concat(new[] { t.Title.Ar, t.Title.En }))));
            var acts = PageAiInstances.All<IPageAction>().Where(a => a.Module == EntityRegistry.ScopeHospital)
                .Select(a => (a.Key, n: Count(a.Keywords.Concat(new[] { a.Title.Ar, a.Title.En }))));
            var taken = tasks.Concat(acts).Where(x => x.n >= 2).Select(x => x.Key + "=" + x.n).ToList();
            Assert.True(taken.Count == 0, $"«{q}» is named by: {string.Join(", ", taken)}");
        }

        [Fact]
        public void The_summary_says_no_zero_counts()
        {
            var s = DentalCephPage.Summary(1, 0, 0, 2);
            Assert.DoesNotContain("⁦0⁩", s.Ar);
            Assert.Contains("لا صنف ⁦II⁩ ولا ⁦III⁩", s.Ar);
            Assert.Contains("بلا تتبع: ⁦2⁩", s.Ar);
            Assert.Contains("الصنف الهيكلي ⁦II⁩: ⁦3⁩", DentalCephPage.Summary(4, 3, 0, 0).Ar);
            Assert.DoesNotContain("III", DentalCephPage.Summary(4, 3, 0, 0).Ar);
        }

        [Fact]
        public void The_page_reads_under_clinical_read_like_the_screen()
            => Assert.Equal(HospitalActions.ClinicalRead, PageAiInstances.All<IPageAi>().Single(p => p.Page == DentalCephPage.PageKey).Action);

        [Fact]
        public void No_answer_joins_waw_onto_an_isolated_latin_word()
        {
            // Live 2026-12-16: «(⁦Steiner⁩ و⁦Tweed⁩ و⁦Downs⁩)» rendered «(Downsg Tweedg Steiner)»: the «و» glued onto each name. A Latin
            // list is one isolated run, «(⁦Steiner, Tweed, Downs⁩)».
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "Program.cs"))) d = d.Parent;
            var glued = Directory.GetFiles(Path.Combine(d!.FullName, "CrossBuy", "BL", "Platform", "Ai", "Pages"), "*.cs")
                .Where(f => File.ReadAllText(f).Contains("و\u2066")).Select(Path.GetFileName).ToList();
            Assert.True(glued.Count == 0, "«و» right before an isolated Latin run in: " + string.Join(", ", glued));
        }

        [Fact]
        public void The_tracing_view_carries_the_assistant()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "CrossBuy", "Views"))) root = Path.GetDirectoryName(root);
            Assert.NotNull(root);
            Assert.Contains("DentalCephPage.PageKey", File.ReadAllText(Path.Combine(root!, "CrossBuy", "Views", "Hospital", "DentalCeph.cshtml")));
        }
    }
}
