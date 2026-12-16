using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
    // Treatment-plan alternatives read aloud (the hospital tab's dental p1, 9efd7d5c / 24961079), DB-free:
    // every answer is built from phase rows through HospitalDentalOptionRules.
    public class DentalOptionsAssistantTests
    {
        private static HospitalDentalPlanPhase P(int id, int plan, int seq, string title, string decision = HospitalDentalDecision.Pending,
            int? optionOf = null, string? signatory = null, int? portal = null) =>
            new() { ID = id, PlanId = plan, Seq = seq, Title = title, TitleEn = title + " (en)", Decision = decision, OptionOf = optionOf,
                Signatory = signatory, SignedPortalAccountId = portal, DecidedAt = decision == HospitalDentalDecision.Pending ? null : new DateTime(2026, 12, 10) };

        // Plan 1 (Salem): tooth 26, root canal (A) vs extraction (B), still open; an ordinary phase beside it.
        // Plan 2 (Mona): tooth 36, crown (A) vs filling (B); the patient chose B in the portal.
        private static List<DentalOptions.Choice> Choices(bool secondDecided = true)
        {
            var phases = new List<HospitalDentalPlanPhase>
            {
                P(10, 1, 1, "علاج قناة السن 26"),
                P(11, 1, 2, "خلع السن 26 بدلًا منه", optionOf: 10),
                P(12, 1, 3, "تنظيف"),
                secondDecided ? P(20, 2, 1, "تاج السن 36", HospitalDentalDecision.Declined) : P(20, 2, 1, "تاج السن 36"),
                secondDecided ? P(21, 2, 2, "حشوة السن 36", HospitalDentalDecision.Accepted, optionOf: 20, signatory: "منى", portal: 7) : P(21, 2, 2, "حشوة السن 36", optionOf: 20),
            };
            var plans = new Dictionary<int, (string, string, string)> { [1] = ("TP-2026-0001", "سالم أحمد", "Salem Ahmed"), [2] = ("TP-2026-0002", "منى علي", "Mona Ali") };
            var teeth = new Dictionary<int, IReadOnlyList<int>> { [10] = new[] { 26 }, [11] = new[] { 26 }, [12] = new[] { 11 }, [20] = new[] { 36 }, [21] = new[] { 36 } };
            return DentalOptions.Build(phases, plans, teeth);
        }

        private static string Ar((AskText Spoken, List<AskText> Facts) r) => r.Spoken.Ar + " " + string.Join(" ", r.Facts.Select(f => f.Ar));

        [Fact]
        public void An_ordinary_phase_is_not_a_choice()
        {
            var c = Choices();
            Assert.Equal(2, c.Count);
            Assert.DoesNotContain(c, x => x.Options.Any(o => o.ID == 12));
        }

        [Fact]
        public void The_waiting_list_names_only_the_open_choice()
        {
            var a = Ar(DentalOptions.Say(Choices(), null, null, null, HospitalToothNotation.Fdi));
            Assert.Contains("TP-2026-0001", a);
            Assert.DoesNotContain("TP-2026-0002", a);   // already chosen
            Assert.Contains("الخيار ⁦A⁩ «علاج قناة السن 26»", a);   // never a bare leading «A»: it flips the line in Arabic
            Assert.Contains("الخيار ⁦B⁩ «خلع السن 26 بدلًا منه»", a);
            Assert.Contains("اختيار واحد", a);          // one DECISION waiting, not «خيار واحد»
            Assert.Contains("حُسم من قبل", a);          // the decided one is counted, not listed
        }

        [Fact]
        public void What_was_chosen_for_a_tooth_says_the_option_where_and_who_and_the_set_aside()
        {
            var a = Ar(DentalOptions.Say(Choices(), null, 36, null, HospitalToothNotation.Fdi));
            Assert.Contains("اختار المريض", a);
            Assert.Contains("الخيار ⁦B⁩ «حشوة السن 36»", a);
            Assert.Contains("من بوابة المريض", a);
            Assert.Contains("وقّع منى", a);
            Assert.Contains("استُبعد: اختير خيار آخر", a);   // A was set aside, not refused
            Assert.DoesNotContain("رفضه المريض", a);
        }

        [Fact]
        public void An_open_choice_says_the_recommended_option_counts_until_the_patient_chooses()
        {
            var a = Ar(DentalOptions.Say(Choices(), "TP-2026-0001", null, null, HospitalToothNotation.Fdi));
            Assert.Contains("لم يختر المريض بعد", a);
            Assert.Contains("(المقترح)", a);
            Assert.Contains("بانتظار الاختيار", a);
        }

        [Fact]
        public void A_tooth_with_no_alternatives_says_the_treatment_has_one_option()
        {
            var a = Ar(DentalOptions.Say(Choices(), null, 11, null, HospitalToothNotation.Fdi));
            Assert.Contains("لا خيارات بديلة", a);
        }

        [Fact]
        public void The_tooth_is_said_in_the_facility_notation()
        {
            // FDI 36 is Universal 19.
            var a = Ar(DentalOptions.Say(Choices(), null, 36, null, HospitalToothNotation.Universal));
            Assert.Contains("⁦19⁩", a);
        }

        [Fact]
        public void A_patient_name_narrows_to_that_patient()
        {
            var a = Ar(DentalOptions.Say(Choices(secondDecided: false), null, null, "منى", HospitalToothNotation.Fdi));
            Assert.Contains("TP-2026-0002", a);
            Assert.DoesNotContain("TP-2026-0001", a);
        }

        [Fact]
        public void With_none_waiting_it_says_so()
        {
            var phases = new[] { P(20, 2, 1, "تاج", HospitalDentalDecision.Declined), P(21, 2, 2, "حشوة", HospitalDentalDecision.Accepted, optionOf: 20) };
            var c = DentalOptions.Build(phases, new Dictionary<int, (string, string, string)> { [2] = ("TP-2", "منى", "Mona") }, new Dictionary<int, IReadOnlyList<int>>());
            Assert.Contains("لا خطة تنتظر اختيار المريض", DentalOptions.Say(c, null, null, null, HospitalToothNotation.Fdi).Spoken.Ar);
        }

        [Theory]
        [InlineData("أي الخطط تنتظر اختيار المريض بين الخيارات؟", true)]
        [InlineData("ماذا اختار المريض للسن 26؟", true)]
        [InlineData("which plans have alternatives?", true)]
        [InlineData("أي الإجراءات المنجزة لم يُصرف طقمها؟", false)]
        [InlineData("كم باقي على خطة TP-2026-0005؟", false)]
        public void Asks_options(string q, bool yes) => Assert.Equal(yes, DentalOptions.AsksOptions(q));

        [Fact]
        public void The_plans_page_declares_the_alternative_task_for_consult()
        {
            var page = PageAiInstances.All<CrossBuy.BL.Platform.Ai.IPageAi>().OfType<DentalPlansPage>().Single();
            var t = page.Tasks.Single(x => x.Key == "hospital.dental.plan-alternative");
            Assert.Equal(CrossBuy.BL.HospitalActions.Consult, t.Action);
            Assert.Contains(CrossBuy.BL.Platform.Ai.AskVocabulary.DentalOptions, page.Subjects);
        }
    }
}
