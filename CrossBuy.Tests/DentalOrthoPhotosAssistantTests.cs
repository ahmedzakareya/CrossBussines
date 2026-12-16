using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
    // The orthodontic progress photos read aloud (the hospital tab's 6cd3d48b / 1142847f), DB-free: the sessions, the
    // comparison and the shared views are always HospitalOrthoPhotoRules'.
    public class DentalOrthoPhotosAssistantTests
    {
        private static int _id;
        private static HospitalOrthoPhotoRow P(string view, string stage, int month, int day, int minute = 0)
            => new(++_id, view, stage, new DateTime(2026, month, day), view + ".jpg", null, new DateTime(2026, month, day, 10, minute, 0));

        private static readonly string[] All = HospitalOrthoPhotoView.All.ToArray();

        /// 15 live photos in two sessions, like case 4: the full set in May (Initial); in December (Progress) six views in seven
        /// photos — the upper arch taken twice — and no teeth-left or lower-arch photo.
        private static List<HospitalOrthoPhotoRow> Case4()
        {
            var l = All.Select(v => P(v, HospitalCephStage.Initial, 5, 18)).ToList();
            l.AddRange(All.Take(5).Select(v => P(v, HospitalCephStage.Progress, 12, 16)));
            l.Add(P(HospitalOrthoPhotoView.OcclusalUpper, HospitalCephStage.Progress, 12, 16));
            l.Add(P(HospitalOrthoPhotoView.OcclusalUpper, HospitalCephStage.Progress, 12, 16, 5));
            return l;
        }

        [Fact]
        public void The_count_says_photos_sessions_and_voided()
        {
            var live = Case4();
            Assert.Equal(15, live.Count);
            var (spoken, facts) = DentalOrthoPhotosPage.SayCount("OR-0004", "سامي", "Sami", live, 1);
            Assert.Contains("15 صورة في جلستين", spoken.Ar);
            Assert.Contains("وصورة واحدة ملغاة خارج الجلسات", spoken.Ar);
            Assert.Contains("للمريض سامي (الحالة ⁦OR-0004⁩)", spoken.Ar);
            Assert.Equal(2, facts.Count);
            Assert.Contains("المجموعة كاملة", facts[0].Ar);
            Assert.Contains("⁦6⁩ من ⁦8⁩", facts[1].Ar);
            Assert.Contains("أُعيد تصوير ⁦1⁩", facts[1].Ar);
        }

        [Fact]
        public void The_latest_session_names_the_views_it_lacks()
        {
            var (spoken, facts) = DentalOrthoPhotosPage.SayMissing("OR-0004", "سامي", "Sami", Case4());
            Assert.Contains("جلسة ⁦2026-12-16⁩ (أثناء العلاج)", spoken.Ar);
            Assert.Contains("تنقصها صورتان من ثماني: الأسنان من اليسار، القوس السفلي", spoken.Ar);
            Assert.Contains("أُعيد تصوير ⁦1⁩", spoken.Ar);
            Assert.Equal(new[] { "teeth, left side", "lower arch" }, facts.Select(f => f.En));
        }

        [Fact]
        public void A_full_latest_session_is_said_so()
        {
            var live = All.Select(v => P(v, HospitalCephStage.Final, 12, 1)).ToList();
            Assert.Contains("صور المجموعة الثماني كلها", DentalOrthoPhotosPage.SayMissing("OR-0004", "سامي", "Sami", live).Spoken.Ar);
        }

        [Fact]
        public void The_comparison_is_the_first_session_against_the_latest()
        {
            var (spoken, facts) = DentalOrthoPhotosPage.SayCompare("OR-0004", "سامي", "Sami", Case4());
            Assert.Contains("جلسة ⁦2026-05-18⁩ (قبل العلاج) مقابل جلسة ⁦2026-12-16⁩ (أثناء العلاج)", spoken.Ar);
            Assert.Contains("6 صور من المجموعة في الجلستين", spoken.Ar);
            Assert.Contains(facts, f => f.Ar == "في الأولى فقط: الأسنان من اليسار، القوس السفلي");
        }

        [Fact]
        public void One_session_cannot_be_compared()
        {
            var (spoken, facts) = DentalOrthoPhotosPage.SayCompare("OR-0004", "سامي", "Sami", All.Select(v => P(v, HospitalCephStage.Initial, 5, 18)).ToList());
            Assert.Contains("تحتاج جلستين", spoken.Ar);
            Assert.Contains("⁦2026-05-18⁩", spoken.Ar);
            Assert.Empty(facts);
        }

        [Fact]
        public void No_photos_says_none_yet()
            => Assert.Contains("لا صور متابعة", DentalOrthoPhotosPage.SayCount("OR-0004", "سامي", "Sami", new List<HospitalOrthoPhotoRow>(), 0).Spoken.Ar);

        [Theory]
        [InlineData("كم صورة لحالة OR-0004؟", true)]
        [InlineData("ما الصور الناقصة في آخر جلسة؟", true)]
        [InlineData("how many photos does case OR-0004 have?", true)]
        [InlineData("ما الصنف الهيكلي لـ OR-0004؟", false)]
        public void Asks_photos(string q, bool yes) => Assert.Equal(yes, DentalOrthoPhotosPage.AsksPhotos(q));

        [Theory]
        [InlineData("ما الصور الناقصة في آخر جلسة لـ OR-0004؟", "missing")]
        [InlineData("which views are missing from the last session?", "missing")]
        [InlineData("قارن أول جلسة بآخر جلسة", "compare")]
        [InlineData("compare the first and latest session", "compare")]
        [InlineData("كم صورة لحالة OR-0004؟", "count")]
        public void The_kind_of_question_is_read(string q, string kind)
            => Assert.Equal(kind, DentalOrthoPhotosPage.AsksMissing(q) ? "missing" : DentalOrthoPhotosPage.AsksCompare(q) ? "compare" : "count");

        private static readonly DentalOrthoPhotosPage.CaseRow[] Cases =
        {
            new(4, "OR-0004", "Active", "سامي إبراهيم حداد", "Sami Haddad", "MRN-100025", Case4(), 1),
            new(5, "OR-0005", "Active", "منى علي", "Mona Ali", "MRN-100004", new List<HospitalOrthoPhotoRow>(), 0),
        };

        [Theory]
        [InlineData("كم صورة لحالة OR-0005؟", 5)]
        [InlineData("ما الصور الناقصة في آخر جلسة لسامي؟", 4)]
        [InlineData("compare the first and latest session for MRN-100025", 4)]
        public void The_case_is_named(string q, int id) => Assert.Equal(id, Assert.Single(DentalOrthoPhotosPage.Named(q, Cases)).Id);

        [Fact]
        public void No_name_names_no_case() => Assert.Empty(DentalOrthoPhotosPage.Named("ما الصور الناقصة في آخر جلسة؟", Cases));

        [Theory]
        [InlineData("كم صورة متابعة لحالة OR-0004؟")]
        [InlineData("ما الصور الناقصة في آخر جلسة تصوير؟")]
        [InlineData("how many progress photos does OR-0004 have?")]
        public void The_photos_page_outbids_every_other_page_on_its_questions(string q)
        {
            var pages = PageAiInstances.All<IPageAi>();
            var said = ArabicLexicon.Said(q);
            static int Claim(HashSet<string> s, IPageAi p) => p.Subjects.SelectMany(AskVocabulary.Of).Select(ph => ArabicLexicon.Weigh(s, ph)).DefaultIfEmpty(0).Max();
            var me = pages.Single(p => p.Page == DentalOrthoPhotosPage.PageKey);
            int mine = Claim(said, me);
            Assert.True(mine > 0, $"«{q}» is not claimed by the photos page");
            var rivals = pages.Where(p => p != me && Claim(said, p) >= mine).Select(p => p.Page + "=" + Claim(said, p)).ToList();
            Assert.True(rivals.Count == 0, $"«{q}» at {mine} is also claimed by {string.Join(", ", rivals)}");
        }

        [Fact]
        public void The_page_reads_under_clinical_read_and_adding_needs_consult()
        {
            var page = PageAiInstances.All<IPageAi>().Single(p => p.Page == DentalOrthoPhotosPage.PageKey);
            Assert.Equal(HospitalActions.ClinicalRead, page.Action);
            Assert.Equal(HospitalActions.Consult, page.Tasks.Single(t => t.Key == "hospital.dental.ortho-photo-add").Action);
            Assert.Equal(EntityRegistry.ScopeHospital, page.Module);
        }

        [Fact]
        public void The_photos_view_carries_the_assistant()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "Program.cs"))) d = d.Parent;
            Assert.Contains("Pages.DentalOrthoPhotosPage>", File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Program.cs")));
            Assert.Contains("DentalOrthoPhotosPage.PageKey", File.ReadAllText(Path.Combine(d.FullName, "CrossBuy", "Views", "Hospital", "DentalOrthoPhotos.cshtml")));
        }
    }
}
