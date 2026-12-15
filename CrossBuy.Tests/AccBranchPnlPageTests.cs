using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // The income-statement-by-branch assistant, DB-free: every answer is built from a BranchIncomeStatement,
    // the same object the screen renders. «بدون فرع» is always said when anything carries no branch.
    public class AccBranchPnlPageTests
    {
        // Salmiya earns most, Hawally loses money, and most of the history has no branch (key 0).
        private static BranchIncomeStatement Statement(bool withUnbranched = true)
        {
            var st = new BranchIncomeStatement { From = new DateTime(2026, 1, 1), To = new DateTime(2026, 12, 16), Decimals = 3 };
            st.Columns.Add(new BranchPnlColumn(1, "فرع السالمية", "Salmiya branch"));
            st.Columns.Add(new BranchPnlColumn(2, "فرع حولي", "Hawally branch"));
            var rev = new BranchPnlRow { AccountId = 41, Code = "41", NameAr = "المبيعات", NameEn = "Sales" };
            rev.ByBranch[1] = 5000m; rev.ByBranch[2] = 1000m;
            var exp = new BranchPnlRow { AccountId = 51, Code = "51", NameAr = "الرواتب", NameEn = "Salaries" };
            exp.ByBranch[1] = 2000m; exp.ByBranch[2] = 1500m;
            if (withUnbranched)
            {
                st.Columns.Add(new BranchPnlColumn(null, "بدون فرع", "No branch"));
                rev.ByBranch[0] = 14000m; exp.ByBranch[0] = 9000m;
            }
            st.Revenue.Add(rev); st.Expenses.Add(exp);
            return st;
        }

        private static string Ar(BranchIncomeStatement st, string q) => AccBranchPnlPage.Say(st, q).Spoken.Ar;

        [Fact]
        public void The_best_branch_is_named_and_the_unbranched_share_is_said()
        {
            var a = Ar(Statement(), "أي فرع حقق أعلى ربح هذا العام؟");
            Assert.Contains("فرع السالمية", a);
            Assert.Contains("3,000.000", a);          // 5,000 − 2,000
            Assert.Contains("بدون فرع", a);           // never hidden
            Assert.Contains("70%", a);                // 14,000 of 20,000 revenue
        }

        [Fact]
        public void The_weakest_branch_is_said_as_a_loss_not_a_negative_profit()
        {
            var a = Ar(Statement(), "أي فرع يخسر؟");
            Assert.Contains("فرع حولي", a);
            Assert.Contains("خسارته", a);
            Assert.Contains("500.000", a);
            Assert.DoesNotContain("-500", a);
        }

        [Fact]
        public void One_branch_named_gets_its_revenue_expenses_net_and_share()
        {
            var a = Ar(Statement(), "ما صافي ربح فرع السالمية؟");
            Assert.Contains("5,000.000", a);
            Assert.Contains("2,000.000", a);
            Assert.Contains("ربح ⁦3,000.000⁩", a);
            Assert.Contains("25%", a);                // 5,000 of 20,000
        }

        [Fact]
        public void The_unbranched_question_explains_why_history_has_no_branch()
        {
            var a = Ar(Statement(), "كم من الإيراد بلا فرع؟");
            Assert.Contains("14,000.000", a);
            Assert.Contains("قبل أن تحمل سطور القيد فرعًا", a);
        }

        [Fact]
        public void With_every_line_branched_nothing_is_said_about_no_branch()
        {
            var st = Statement(withUnbranched: false);
            Assert.Null(AccBranchPnlPage.Unbranched(st));
            Assert.DoesNotContain("بدون فرع", Ar(st, "أي فرع حقق أعلى ربح؟"));
            Assert.Contains("يحمل فرعًا", Ar(st, "كم من الإيراد بلا فرع؟"));
        }

        [Fact]
        public void With_only_unbranched_activity_branches_are_not_ranked()
        {
            var st = new BranchIncomeStatement { From = new DateTime(2026, 1, 1), To = new DateTime(2026, 12, 16), Decimals = 3 };
            st.Columns.Add(new BranchPnlColumn(null, "بدون فرع", "No branch"));
            var rev = new BranchPnlRow { AccountId = 41 }; rev.ByBranch[0] = 100m; st.Revenue.Add(rev);
            var a = Ar(st, "أي فرع حقق أعلى ربح؟");
            Assert.Contains("لا يمكن ترتيب الفروع", a);
        }

        // Live 2026-12-16: «ما ربح كل فرع؟» with no branched line said «موزّعًا على 0 فرعًا», and a credit-balance
        // expense total (depreciation reversed) was said «مصروف -1,014.073».
        [Fact]
        public void With_no_branch_the_plain_question_says_so_and_a_credit_expense_is_not_negative()
        {
            var st = new BranchIncomeStatement { From = new DateTime(2026, 1, 1), To = new DateTime(2026, 12, 16), Decimals = 3 };
            st.Columns.Add(new BranchPnlColumn(null, "بدون فرع", "No branch"));
            var rev = new BranchPnlRow { AccountId = 41 }; rev.ByBranch[0] = 100m; st.Revenue.Add(rev);
            var exp = new BranchPnlRow { AccountId = 51 }; exp.ByBranch[0] = -20m; st.Expenses.Add(exp);
            var a = Ar(st, "ما ربح كل فرع؟");
            Assert.Contains("لا فرع يحمل حركة", a);
            Assert.DoesNotContain("0 فرع", a);
            Assert.DoesNotContain("ترتيب", a);        // nobody asked to rank
            Assert.Contains("صافيه دائن ⁦20.000⁩", a);
            Assert.DoesNotContain("-20", a);
        }

        [Theory]
        [InlineData(130071.107, 130107.032, "99.9%")]   // live 2026-12-16: it said «100%» beside two branches
        [InlineData(100, 100, "100%")]
        [InlineData(0.01, 100000, "0.1%")]
        [InlineData(0, 100, "0%")]
        [InlineData(14000, 20000, "70%")]
        public void A_share_that_is_not_the_whole_never_reads_100_percent(double part, double whole, string said)
        {
            Assert.Equal("⁦" + said + "⁩", AccBranchPnlPage.Pct((decimal)part, (decimal)whole));
        }

        [Fact]
        public void A_company_loss_is_said_as_a_loss()
        {
            var st = Statement(withUnbranched: false);
            st.Expenses[0].ByBranch[1] = 9000m;       // Salmiya now loses 4,000; company 6,000 − 10,500
            var a = Ar(st, "ما ربح كل فرع؟");
            Assert.Contains("صافي خسارة ⁦4,500.000⁩", a);
            Assert.DoesNotContain("-4,500", a);
            Assert.Contains("صافي خسارة", string.Join(" ", AccBranchPnlPage.Say(st, "ما ربح كل فرع؟").Facts.Select(f => f.Ar)));
        }

        [Theory]
        [InlineData("ما صافي ربح هذا الشهر حسب الفرع؟", AccBranchPnlPage.Window.Month)]
        [InlineData("أي فرع ربح أكثر العام الماضي؟", AccBranchPnlPage.Window.LastYear)]
        [InlineData("أي فرع حقق أعلى ربح؟", AccBranchPnlPage.Window.Year)]
        public void The_window_follows_the_sentence_and_defaults_to_the_screens(string q, AccBranchPnlPage.Window w)
            => Assert.Equal(w, AccBranchPnlPage.WindowSaid(q));

        [Fact]
        public void A_branch_is_found_by_its_own_name_not_by_the_word_branch()
        {
            var cols = Statement().Columns;
            Assert.Equal(2, AccBranchPnlPage.BranchNamed("كم ربح حولي؟", cols)?.BranchId);
            Assert.Null(AccBranchPnlPage.BranchNamed("كم ربح الفرع؟", cols));        // «فرع» alone names none
        }

        [Fact]
        public void The_page_is_registered_and_the_screen_carries_its_panel()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy", "Program.cs"))) root = root.Parent;
            Assert.NotNull(root);
            var program = string.Join("\n", File.ReadAllLines(Path.Combine(root!.FullName, "CrossBuy", "Program.cs"))
                .Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
            Assert.Contains("AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.AccBranchPnlPage>()", program);
            Assert.Contains("CrossBuy.BL.Platform.Ai.Pages.AccBranchPnlPage.PageKey",
                File.ReadAllText(Path.Combine(root.FullName, "CrossBuy", "Views", "Accounting", "IncomeStatementByBranch.cshtml")));
        }
    }
}
