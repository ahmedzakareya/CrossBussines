using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1: plan alternatives' rules. DB-free (no test database: owner's rule) — the key and the CHECK were
	/// proven on the local database by the slice's rolled-back guard run.
	public class HospitalDentalOptionTests
	{
		private const string P = HospitalDentalDecision.Pending, A = HospitalDentalDecision.Accepted, D = HospitalDentalDecision.Declined;
		private static HospitalDentalPlanPhase Ph(int id, int seq, string decision = P, int? optionOf = null, int plan = 1) =>
			new() { ID = id, PlanId = plan, Seq = seq, Decision = decision, OptionOf = optionOf };

		[Fact]
		public void An_ordinary_phase_counts_unless_declined()
		{
			Assert.Equal(new[] { 1, 2 }, HospitalDentalOptionRules.Counted(new[] { Ph(1, 1), Ph(2, 2, A), Ph(3, 3, D) }).OrderBy(x => x));
		}

		[Fact]
		public void Until_the_patient_chooses_only_the_first_option_counts()
		{
			// phase 1 hygiene; a choice for the gap at 36: implant (first option, 2), bridge (4), partial denture (5)
			var phases = new[] { Ph(1, 1), Ph(2, 2), Ph(3, 3), Ph(4, 4, optionOf: 2), Ph(5, 5, optionOf: 2) };
			Assert.Equal(new[] { 1, 2, 3 }, HospitalDentalOptionRules.Counted(phases).OrderBy(x => x));
			Assert.Equal("A", HospitalDentalOptionRules.Letter(phases[1], phases));
			Assert.Equal("C", HospitalDentalOptionRules.Letter(phases[4], phases));
			Assert.Null(HospitalDentalOptionRules.Letter(phases[0], phases));
		}

		[Fact]
		public void Once_an_option_is_accepted_it_alone_counts_and_the_others_are_set_aside()
		{
			var phases = new[] { Ph(2, 2, D), Ph(4, 4, A, 2), Ph(5, 5, D, 2) };
			Assert.Equal(new[] { 4 }, HospitalDentalOptionRules.Counted(phases));
			Assert.True(HospitalDentalOptionRules.SetAside(phases[0], phases));
			Assert.True(HospitalDentalOptionRules.SetAside(phases[2], phases));
			Assert.False(HospitalDentalOptionRules.SetAside(phases[1], phases));
			// the plan reads accepted, not "partly accepted": the options set aside were not refused
			Assert.Equal("Accepted", HospitalDentalOptionRules.PlanState(phases));
		}

		[Fact]
		public void A_first_option_the_patient_declined_passes_the_count_to_the_next()
		{
			var phases = new[] { Ph(2, 2, D), Ph(4, 4, P, 2) };
			Assert.Equal(new[] { 4 }, HospitalDentalOptionRules.Counted(phases));
			Assert.False(HospitalDentalOptionRules.SetAside(phases[0], phases));   // declined by the patient, not set aside
		}

		[Fact]
		public void Every_option_declined_counts_nothing_but_presents_the_first()
		{
			var phases = new[] { Ph(2, 2, D), Ph(4, 4, D, 2) };
			Assert.Empty(HospitalDentalOptionRules.Counted(phases));
			Assert.Equal(new[] { 2 }, HospitalDentalOptionRules.Presented(phases));
			Assert.Equal("Declined", HospitalDentalOptionRules.PlanState(phases));
		}

		[Fact]
		public void A_choice_is_presented_once()
		{
			var phases = new[] { Ph(1, 1), Ph(2, 2), Ph(4, 4, optionOf: 2), Ph(5, 5, optionOf: 2) };
			Assert.Equal(new[] { 1, 2 }, HospitalDentalOptionRules.Presented(phases).OrderBy(x => x));
		}

		[Fact]
		public void Accepting_sets_aside_the_pending_options_only()
		{
			var phases = new[] { Ph(2, 2), Ph(4, 4, P, 2), Ph(5, 5, D, 2), Ph(6, 6) };
			Assert.Equal(new[] { 2 }, HospitalDentalOptionRules.ToSetAside(phases[1], phases).Select(p => p.ID));
			Assert.Empty(HospitalDentalOptionRules.ToSetAside(phases[3], phases));   // an ordinary phase sets nothing aside
		}

		[Fact]
		public void A_second_option_cannot_be_accepted_after_the_first()
		{
			var phases = new[] { Ph(2, 2, A), Ph(4, 4, P, 2) };
			Assert.Equal("The patient has already chosen another option", HospitalDentalOptionRules.AcceptRefusal(phases[1], phases));
			Assert.Null(HospitalDentalOptionRules.AcceptRefusal(new[] { Ph(2, 2), Ph(4, 4, P, 2) }[1], new[] { Ph(2, 2), Ph(4, 4, P, 2) }));
		}

		[Fact]
		public void An_alternative_is_offered_before_the_choice_and_up_to_four()
		{
			Assert.Equal("The patient has decided this phase; an alternative is offered before the choice",
				HospitalDentalOptionRules.AddRefusal(Ph(2, 2, A), new[] { Ph(2, 2, A) }));
			var chosen = new[] { Ph(2, 2), Ph(4, 4, A, 2) };
			Assert.Equal("The patient has already chosen another option", HospitalDentalOptionRules.AddRefusal(chosen[0], chosen));
			var four = new[] { Ph(2, 2), Ph(3, 3, P, 2), Ph(4, 4, P, 2), Ph(5, 5, P, 2) };
			Assert.Equal("A choice has at most 4 options", HospitalDentalOptionRules.AddRefusal(four[2], four));
			Assert.Null(HospitalDentalOptionRules.AddRefusal(four[0], four.Take(3)));
			// an alternative always joins the choice's key, never an option: the group of option 4 is 2
			Assert.Equal(2, HospitalDentalOptionRules.Group(four[2]));
		}

		[Fact]
		public void Choices_of_two_plans_never_mix()
		{
			var phases = new[] { Ph(2, 2, A, plan: 1), Ph(2 + 100, 2, P, plan: 2), Ph(103, 3, P, optionOf: 102, plan: 2) };
			Assert.Equal(new[] { 2, 102 }, HospitalDentalOptionRules.Counted(phases).OrderBy(x => x));
		}

		[Fact]
		public void Every_new_word_is_in_all_four_resource_files()
		{
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
			{
				var text = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Resources", f));
				foreach (var k in new[] { "The patient has already chosen another option", "The patient has decided this phase; an alternative is offered before the choice",
					"A choice has at most 4 options", "Option {0}", "Set aside: another option was chosen", "Offer an alternative" })
					Assert.Contains($"<data name=\"{k}\"", text);
			}
		}

		private static string RepoRoot()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Resources"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
		}
	}
}
