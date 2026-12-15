using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // ==========================================================================================
    // THE ASSISTANT ON THE ACCOUNTING SCREENS SHIPPED 2026-12-15 — the parts that need no database.
    //
    // · Which account role a sentence names (account mapping): «العملاء» is receivables, «الموردين»
    //   payables, and the English "AR"/"AP" only as whole words — "are we mapped" names no role.
    // · Why DSO/DPO shows «—» or «> 365»: the explanation follows the same three conditions as
    //   ExecutiveDashboardService.DaysOutstanding, and is checked against that function's own output.
    // · The journal screen's reversal answer points at a document's screen: every screen it names
    //   must exist (ScreenDirectory reflects the compiled controllers, no database).
    // · The three pages are registered and their panels name the registered keys.
    // ==========================================================================================
    public class AccountingSettingsPagesTests
    {
        [Theory]
        [InlineData("حساب العملاء مربوط على أنهي حساب", AccountRole.ArControl)]
        [InlineData("ليه مش قادر أغيّر ربط الموردين", AccountRole.ApControl)]
        [InlineData("which account is AR mapped to", AccountRole.ArControl)]
        [InlineData("why can't I remap AP", AccountRole.ApControl)]
        [InlineData("أين تُرحَّل ضريبة القيمة المضافة المستحقة", AccountRole.VatSettlementPayable)]
        [InlineData("حساب الأرباح المحتجزة", AccountRole.RetainedEarnings)]
        public void A_sentence_names_its_account_role(string q, AccountRole role)
            => Assert.Equal(role, AccAccountMapPage.RoleSaid(ArabicText.Words(q)));

        [Theory]
        [InlineData("are we mapped correctly")]
        [InlineData("april changes")]
        public void A_word_that_merely_starts_with_ar_or_ap_names_no_role(string q)
            => Assert.Null(AccAccountMapPage.RoleSaid(ArabicText.Words(q)));

        [Fact]
        public void Blank_DSO_with_no_revenue_says_no_revenue_is_posted()
        {
            decimal? d = ExecutiveDashboardService.DaysOutstanding(5000m, 0m, 100);
            Assert.Null(d);
            var t = AccExecutivePage.Explain(true, d, 5000m, 0m);
            Assert.Contains("—", t.Ar);
            Assert.Contains("لا إيرادات", t.Ar);
            Assert.Contains("no revenue", t.En);
        }

        [Fact]
        public void Blank_DPO_with_suppliers_in_debit_says_the_balance_is_on_the_wrong_side()
        {
            decimal? d = ExecutiveDashboardService.DaysOutstanding(-300m, 9000m, 100);
            Assert.Null(d);
            var t = AccExecutivePage.Explain(false, d, -300m, 9000m);
            Assert.Contains("—", t.Ar);
            Assert.Contains("ليس رصيدًا موجبًا", t.Ar);
            Assert.Contains("net in debit", t.En);
        }

        [Fact]
        public void Over_a_year_says_more_than_a_year_with_the_real_figure()
        {
            decimal? d = ExecutiveDashboardService.DaysOutstanding(100000m, 1000m, 100);
            Assert.Equal(10000m, d);
            Assert.Equal("> 365", AccExecutivePage.Shown(d));
            var t = AccExecutivePage.Explain(true, d, 100000m, 1000m);
            Assert.Contains("> 365", t.Ar);
            Assert.Contains("10000", t.En);
        }

        [Fact]
        public void An_ordinary_DSO_is_stated_as_the_screen_shows_it()
        {
            decimal? d = ExecutiveDashboardService.DaysOutstanding(2000m, 36500m, 365);
            Assert.Equal("20", AccExecutivePage.Shown(d));
            Assert.Contains("20", AccExecutivePage.Explain(true, d, 2000m, 36500m).Ar);
        }

        [Fact]
        public void Every_document_screen_the_reversal_answer_names_exists()
        {
            foreach (var (type, s) in AccJournalsPage.DocScreens)
            {
                Assert.True(ManualReversalGuard.IsDocumentOwned(type, 1), $"{type} is not refused by the guard, so the answer must not send people away");
                Assert.NotNull(ScreenDirectory.For(s.Controller, s.Action));
            }
        }

        [Theory]
        [InlineData("AccChangeLogPage", "ChangeLog.cshtml")]
        [InlineData("AccAccountMapPage", "AccountMap.cshtml")]
        [InlineData("AccExecutivePage", "Executive.cshtml")]
        public void The_page_is_registered_and_its_panel_names_its_key(string type, string? view)
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy", "Program.cs"))) root = root.Parent;
            Assert.NotNull(root);
            var program = string.Join("\n", File.ReadAllLines(Path.Combine(root!.FullName, "CrossBuy", "Program.cs"))
                .Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
            Assert.Contains($"AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.{type}>()", program);
            if (view != null)
                Assert.Contains($"CrossBuy.BL.Platform.Ai.Pages.{type}.PageKey",
                    File.ReadAllText(Path.Combine(root.FullName, "CrossBuy", "Views", "Accounting", view)));
        }

        // A liability's balance is said on its side, never with a minus: «رصيد دائن 638,631.486».
        [Theory]
        [InlineData(-638631.486, "رصيد دائن", "credit")]
        [InlineData(18742.179, "رصيد مدين", "debit")]
        [InlineData(0, "رصيد صفري", "zero")]
        public void A_balance_is_said_on_its_side_without_a_minus(double balance, string ar, string en)
        {
            var said = CrossBuy.BL.Platform.Ai.Pages.AccSay.Balance((decimal)balance);
            Assert.StartsWith(ar, said.Ar);
            Assert.Contains(en, said.En);
            Assert.DoesNotContain("-", said.Ar);
        }
    }
}
