using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// PageSubject.NameIs is the match a name the reading layer hands back is held to, in the acts that used to
	// find their row only by a printed number (after-care, recall, discount, kit, lab bill). It must find the
	// row a person means by part of a name, in either language; and where the name fits two people, Narrow
	// takes neither and the act offers its own choices. DB-free.
	public class PageSubjectNameIsTests
	{
		[Theory]
		[InlineData("سالم", "سالم أحمد", null, true)]
		[InlineData("أحمد سالم", "سالم أحمد", null, true)]          // any order
		[InlineData("سالم", "سلمان أحمد", null, false)]             // a different name with the same letters is not it
		[InlineData("هند العلي", "هند العلي", "Hind Al-Ali", true)]
		[InlineData("hind", "هند العلي", "Hind Al-Ali", true)]      // the English twin counts
		[InlineData("Hind", "هند العلي", "hind al-ali", true)]      // case is not a name
		[InlineData("سارة", "هند العلي", "Hind Al-Ali", false)]
		[InlineData("", "سالم أحمد", null, false)]                  // nothing typed matches nobody
		[InlineData(null, "سالم أحمد", null, false)]
		public void A_typed_name_matches_only_when_every_word_is_in_the_row(string? typed, string name, string? nameEn, bool expected)
			=> Assert.Equal(expected, PageSubject.NameIs(typed, name, nameEn));

		[Fact]
		public void Narrow_with_NameIs_turns_none_into_the_one_patient_named()
		{
			var rows = new List<(string Ar, string En)> { ("سالم أحمد", "Salem Ahmed"), ("هند العلي", "Hind Al-Ali"), ("كريم يوسف", "Karim Youssef") };
			var hit = PageSubject.Narrow(new List<(string Ar, string En)>(), "سالم", f => f, f => rows.FindAll(r => PageSubject.NameIs(f, r.Ar, r.En)));
			Assert.Single(hit);
			Assert.Equal("سالم أحمد", hit[0].Ar);
		}

		// The fold reads «سالم» and «سالمة» alike (the platform's matchers all do). Two rows fit, so nothing is
		// taken: the act asks with its own choices instead of picking one of two people.
		[Fact]
		public void Narrow_takes_nothing_when_the_name_fits_two_people()
		{
			var rows = new List<string> { "سالم أحمد", "سالمة يوسف" };
			var hit = PageSubject.Narrow(new List<string>(), "سالم", f => f, f => rows.FindAll(r => PageSubject.NameIs(f, r, null)));
			Assert.Empty(hit);
		}

		[Fact]
		public void Narrow_keeps_the_acts_own_single_answer_whatever_was_read()
		{
			var mine = new List<string> { "هند العلي" };
			var kept = PageSubject.Narrow(mine, "سالم", f => f, f => new List<string> { "سالم أحمد" });
			Assert.Same(mine, kept);
		}
	}
}
