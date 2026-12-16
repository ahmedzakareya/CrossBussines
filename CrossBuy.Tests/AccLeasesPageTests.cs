using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Accounting;
using Xunit;

namespace CrossBuy.Tests
{
    // The IFRS 16 leases assistant (accounting item 22), DB-free: every answer is built from LeaseDetail, the object
    // LeaseService.GetAsync gives the lease screen.
    public class AccLeasesPageTests
    {
        private static readonly DateTime Today = new(2026, 12, 16);
        private static readonly DateTime YearStart = new(2026, 1, 1);

        private static LeaseLineRow Line(int no, DateTime date, decimal interest, decimal dep, string status, string? entryStatus = null, bool due = false, string? error = null) =>
            new() { No = no, PeriodDate = date, Opening = 1000, Interest = interest, Payment = 100, Principal = 100 - interest, Closing = 1000 - (100 - interest),
                Depreciation = dep, Status = status, EntryNo = status == LeaseLineStatuses.Pending || status == LeaseLineStatuses.Failed ? null : "JV-" + no, EntryStatus = entryStatus, IsDue = due, Error = error };

        // L-001 office: Nov posted, Dec due. L-002 store: ledger off by 50 (a month reversed by hand). L-003 draft.
        private static List<LeaseDetail> Leases() => new()
        {
            new LeaseDetail
            {
                Lease = new Lease { ID = 1, LeaseNo = "L-001", Name = "مكتب الإدارة", NameEn = "Head office", Status = LeaseStatuses.Active },
                Decimals = 3, ScheduleLiability = 9000m, LedgerLiability = 9000m, DueCount = 1,
                Lines = { Line(11, new DateTime(2026, 11, 30), 40, 80, LeaseLineStatuses.Posted, "Posted"), Line(12, new DateTime(2026, 12, 31), 38, 80, LeaseLineStatuses.Pending) },
            },
            new LeaseDetail
            {
                Lease = new Lease { ID = 2, LeaseNo = "L-002", Name = "مخزن الشويخ", NameEn = "Shuwaikh store", Status = LeaseStatuses.Active },
                Decimals = 3, ScheduleLiability = 4000m, LedgerLiability = 4050m,
                Lines = { Line(1, new DateTime(2026, 12, 1), 20, 30, LeaseLineStatuses.Posted, "Reversed"), Line(0, new DateTime(2026, 11, 1), 10, 30, LeaseLineStatuses.Failed, due: true, error: "الفترة مقفلة") },
            },
            new LeaseDetail { Lease = new Lease { ID = 3, LeaseNo = "L-003", Name = "معرض جديد", Status = LeaseStatuses.Draft }, Decimals = 3 },
        };

        private static string Ar(string q) { var (s, f) = AccLeasesPage.Say(Leases(), q, Today, YearStart); return s.Ar + " " + string.Join(" ", f.Select(x => x.Ar)); }

        [Fact]
        public void The_liability_is_totalled_over_booked_leases_and_the_ledger_check_names_the_one_off()
        {
            var a = Ar("كم التزام الإيجار الآن؟");
            Assert.Contains("13,000.000", a);                 // 9,000 + 4,000; the draft carries nothing
            Assert.Contains("عقدان", a);
            Assert.Contains("الدفتر يختلف عن الجدول في عقد واحد", a);
            Assert.Contains("بمقدار ⁦50.000⁩", a);
            Assert.Contains("L-001", a);
        }

        [Fact]
        public void A_lease_named_by_number_is_answered_alone()
        {
            var a = Ar("كم التزام عقد L-001؟ وهل الدفتر يساوي الجدول؟");
            Assert.Contains("9,000.000", a);
            Assert.Contains("الدفتر يساوي الجدول", a);
            Assert.DoesNotContain("L-002", a);
        }

        [Fact]
        public void Due_this_month_says_posted_waiting_reversed_and_failed_with_its_reason()
        {
            var a = Ar("ما المستحق هذا الشهر وما الذي رُحّل؟");
            Assert.Contains("عُكس قيده", a);                  // L-002 Dec: reversed, does not count
            Assert.Contains("فشل: الفترة مقفلة", a);           // L-002 Nov: an earlier month still due
            Assert.Contains("تشغيل المستحق الآن", a);
            Assert.DoesNotContain("لا أشهر", a);
        }

        [Fact]
        public void One_month_not_yet_due_is_said_by_its_date_never_as_no_months_posted()
        {
            var one = Leases().Take(1).ToList();   // L-001: Nov posted, Dec 31 not yet due
            var s = AccLeasesPage.Say(one, "ما المستحق هذا الشهر؟", Today, YearStart).Spoken.Ar;
            Assert.Contains("شهر إيجار واحد يحين في ⁦2026-12-31⁩، لم يُرحَّل بعد", s);
            Assert.DoesNotContain("لا أشهر", s);
        }

        [Fact]
        public void Interest_and_depreciation_are_split_scheduled_and_posted()
        {
            var a = Ar("كم الفائدة مقابل الاستهلاك هذه السنة؟");
            Assert.Contains("فائدة ⁦70.000⁩", a);             // 40 + 20 + 10: up to today, so L-001's 31 Dec month is not yet in
            Assert.Contains("استهلاك ⁦140.000⁩", a);          // 80 + 30 + 30
            Assert.Contains("رُحّل منها فائدة ⁦40.000⁩", a);   // only L-001 Nov is in the ledger
            // the month is the whole month: L-001's 31 Dec month (38) and L-002's reversed 1 Dec (20) are in it
            Assert.Contains("هذا الشهر (حتى ⁦2026-12-31⁩): فائدة ⁦58.000⁩", a);
            Assert.Contains("لم تُرحَّل بعد", a);
        }

        [Fact]
        public void Only_drafts_say_nothing_is_in_the_ledger()
        {
            var only = Leases().Where(d => d.Lease.Status == LeaseStatuses.Draft).ToList();
            Assert.Contains("لا عقد مفعّل", AccLeasesPage.Say(only, "كم التزام الإيجار؟", Today, YearStart).Spoken.Ar);
        }

        [Fact]
        public void A_lease_named_by_its_words()
            => Assert.Equal("L-002", Assert.Single(AccLeasesPage.Named("كم التزام مخزن الشويخ؟", Leases())).Lease.LeaseNo);

        [Fact]
        public void The_page_is_registered_with_its_task()
        {
            var page = PageAiInstances.All<IPageAi>().OfType<AccLeasesPage>().Single();
            Assert.Equal("post", page.Tasks.Single(t => t.Key == "acc.leases.run-due").Action);
            Assert.Equal("post", page.Tasks.Single(t => t.Key == "acc.leases.new").Action);   // CreateLease is [AccPerm("post")]
            Assert.Contains(AskVocabulary.Leases, page.Subjects);
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "Program.cs"))) d = d.Parent;
            Assert.Contains("Pages.AccLeasesPage>", File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Program.cs")));
            foreach (var view in new[] { "Leases.cshtml", "Lease.cshtml" })
                Assert.Contains("AccLeasesPage.PageKey", File.ReadAllText(Path.Combine(d.FullName, "CrossBuy", "Views", "Accounting", view)));
        }

        [Theory]
        [InlineData("كيف أنشئ عقد إيجار جديد؟", "acc.leases.new")]
        [InlineData("لماذا لا يظهر حساب النقدية في أصل حق الاستخدام؟", "acc.leases.new")]
        [InlineData("how do I create a new lease?", "acc.leases.new")]
        [InlineData("كيف أرحّل المستحق؟", "acc.leases.run-due")]
        public void Each_lease_how_to_meets_its_own_task_best(string q, string key)
        {
            var page = PageAiInstances.All<IPageAi>().OfType<AccLeasesPage>().Single();
            var said = HowToMatch.Said(q);
            var how = HowToMatch.HowWords();
            int Count(PageTask t) => HowToMatch.Measure(said, how, t.Keywords.Concat(new[] { t.Title.Ar, t.Title.En })).Item2.Count;
            var best = page.Tasks.OrderByDescending(Count).ToList();
            Assert.Equal(key, best[0].Key);
            Assert.True(Count(best[0]) >= 2 && Count(best[0]) > Count(best[1]), string.Join(" | ", page.Tasks.Select(t => t.Key + "=" + Count(t))));
        }
    }
}
