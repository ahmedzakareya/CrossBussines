using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
    // "How do I…" matching, DB-free (HowToMatch is what PageAssistant.HowToAsync scores with).
    //
    // On the dental chart «كيف أحوّل المخطط إلى الترقيم الأمريكي؟» was answered with the stock transfer act's
    // steps: «حول» and «تحويل» are two words of its vocabulary, which is the threshold, and both are its verb.
    // An act from another module than the page it is asked on must now name its object.
    public class HowToMatchTests
    {
        private const string DentalSwitch = "كيف أحوّل المخطط إلى الترقيم الأمريكي؟";

        private static IPageAction Transfer() =>
            PageAiInstances.All<IPageAction>().Single(a => a.Key == "inventory.transfer");

        private static (int Accounted, bool Object) Weigh(string question, IEnumerable<string> keywords, AskText title)
        {
            var said = HowToMatch.Said(question);
            var how = HowToMatch.HowWords();
            var (_, accounted) = HowToMatch.Measure(said, how, keywords.Concat(new[] { title.Ar, title.En }));
            return (accounted.Count, HowToMatch.ObjectNamed(said, how, title, accounted.Count));
        }

        [Fact]
        public void The_dental_switch_question_does_not_return_the_stock_transfer_act()
        {
            var t = Transfer();
            var (accounted, named) = Weigh(DentalSwitch, t.Keywords, t.Title);
            Assert.True(accounted >= 2, "the regression this guards: the verb alone already met the two-word threshold");
            Assert.False(named, "asked on the dental chart, the transfer act names no warehouse or stock, so it is not offered");
        }

        [Theory]
        [InlineData("ازاي احول بضاعة بين المخازن؟")]
        [InlineData("كيف أحوّل صنفًا إلى مخزن الفرع؟")]
        [InlineData("how do I transfer stock between warehouses?")]
        public void A_transfer_asked_with_its_object_is_still_found_from_any_page(string q)
        {
            var t = Transfer();
            Assert.True(Weigh(q, t.Keywords, t.Title).Object);
        }

        [Fact]
        public void The_dental_page_declares_the_switch_and_it_is_named_by_the_same_sentence()
        {
            var page = PageAiInstances.All<IPageAi>().OfType<HospitalToothNotationPage>().Single();
            var task = page.Tasks.Single(t => t.Key == "hospital.tooth-numbering.switch");
            var said = HowToMatch.Said(DentalSwitch);
            var (_, accounted) = HowToMatch.Measure(said, HowToMatch.HowWords(), task.Keywords.Concat(new[] { task.Title.Ar, task.Title.En }));
            Assert.True(accounted.Count >= 2, "the page's own task must meet the threshold: " + string.Join(", ", accounted));
            Assert.Equal(page.Module, task.Module);   // same module as the page: its verb is enough
            Assert.Equal(CrossBuy.BL.HospitalActions.Manage, task.Action);   // a manager's setting
            Assert.Contains("Settings/Billing", task.Url, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(3, task.Steps.Count);
        }

        // The hospital tab's root canal record (p1d) and perio compare (p1): each question meets its own task,
        // and not the other one or the notation switch.
        [Theory]
        [InlineData("كيف أسجّل علاج قناة الجذر لسن؟", "hospital.dental.root-canal")]
        [InlineData("how do I record a root canal and its working length?", "hospital.dental.root-canal")]
        [InlineData("كيف أقارن فحوص اللثة لمريض؟", "hospital.dental.perio-compare")]
        [InlineData("how do I compare perio exams?", "hospital.dental.perio-compare")]
        [InlineData("كيف أعرف ما تغيّر في المخطط منذ تاريخ سابق؟", "hospital.dental.chart-compare")]
        [InlineData("how do I see the chart as of a past day?", "hospital.dental.chart-compare")]
        public void Each_dental_screen_question_meets_its_own_task_best(string q, string key)
        {
            var page = PageAiInstances.All<IPageAi>().OfType<HospitalToothNotationPage>().Single();
            var said = HowToMatch.Said(q);
            var how = HowToMatch.HowWords();
            int Count(PageTask t) => HowToMatch.Measure(said, how, t.Keywords.Concat(new[] { t.Title.Ar, t.Title.En })).Item2.Count;
            var best = page.Tasks.OrderByDescending(Count).ToList();
            Assert.Equal(key, best[0].Key);
            Assert.True(Count(best[0]) >= 2, string.Join(" | ", page.Tasks.Select(t => t.Key + "=" + Count(t))));
            Assert.True(Count(best[0]) > Count(best[1]));
        }
    }
}
