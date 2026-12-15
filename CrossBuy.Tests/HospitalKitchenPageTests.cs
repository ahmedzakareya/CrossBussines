using System.Text.RegularExpressions;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // ==========================================================================================
    // THE KITCHEN ASSISTANT — the parts that need no database.
    //
    // · The month a sentence names: «لشهر نوفمبر» said in January is LAST November, never a future month;
    //   "last month" / «الشهر الماضي» is the month before; nothing named is this month.
    // · The page is registered and the Kitchen screen names it as its assistant.
    // The figures themselves are HospitalKitchenService.MonthAsync's (the screen's call) and are not
    // re-derived here, so there is nothing of them to test without a database.
    // ==========================================================================================
    public class HospitalKitchenPageTests
    {
        private static readonly DateTime Jan15 = new(2027, 1, 15);
        private static readonly DateTime Dec15 = new(2026, 12, 15);

        [Theory]
        [InlineData("هل وُزّعت تكلفة المطبخ لشهر نوفمبر؟", 2026, 11)]
        [InlineData("was the kitchen cost allocated for november", 2026, 11)]
        [InlineData("كم تكلفة المطبخ الشهر الماضي", 2026, 12)]
        [InlineData("كم تكلفة المطبخ هذا الشهر ومن أين جاءت؟", 2027, 1)]
        [InlineData("تكلفة المطبخ في تشرين الثاني", 2026, 11)]
        public void A_sentence_names_its_month_never_a_future_one(string q, int year, int month)
            => Assert.Equal(new DateTime(year, month, 1), HospitalKitchenPage.MonthSaid(q, Jan15));

        [Fact]
        public void The_current_month_named_is_this_month()
            => Assert.Equal(new DateTime(2026, 12, 1), HospitalKitchenPage.MonthSaid("تكلفة المطبخ لشهر ديسمبر", Dec15));

        [Fact]
        public void The_page_is_registered_and_the_kitchen_screen_names_it()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy", "Program.cs"))) root = root.Parent;
            Assert.NotNull(root);
            var program = string.Join("\n", File.ReadAllLines(Path.Combine(root!.FullName, "CrossBuy", "Program.cs"))
                .Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
            Assert.Contains("AddScoped<CrossBuy.BL.Platform.Ai.IPageAi, CrossBuy.BL.Platform.Ai.Pages.HospitalKitchenPage>()", program);
            Assert.Contains("ViewData[\"PageAiKey\"] = CrossBuy.BL.Platform.Ai.Pages.HospitalKitchenPage.PageKey",
                File.ReadAllText(Path.Combine(root.FullName, "CrossBuy", "Views", "Hospital", "Kitchen.cshtml")));
        }
    }
}
