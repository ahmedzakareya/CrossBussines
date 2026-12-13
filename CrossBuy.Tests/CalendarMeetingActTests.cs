using System.Collections.Generic;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	// A meeting by sentence (CalendarMeetingAct). The writer is ICalendarService.SaveAsync and the announcer
	// ICalendarInvitations, called, never changed. What is pinned here is what is new: which sentences reach
	// the act, and which words become the attendees, the subject and the length.
	public class CalendarMeetingActTests
	{
		private static readonly List<ActNaming.Candidate> Everything = PageAiInstances.All<IPageAction>()
			.Select(a => ActNaming.Candidate.Of(a)).ToList();

		private static string? Reached(string text)
		{
			var named = ActNaming.Pick(text, Everything);
			return ActNaming.IsAnInstruction(named, text) ? named.Key : null;
		}

		[Theory]
		[InlineData("احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10")]
		[InlineData("schedule a meeting with the sales team tomorrow at 10")]
		[InlineData("رتب اجتماع مع منى وكريم يوم الخميس الساعة 14:30")]
		[InlineData("book a meeting with Sara on Sunday at 9 about the budget")]
		public void The_sentence_reaches_the_act(string text) => Assert.Equal("calendar.meeting", Reached(text));

		[Theory]
		// Asking is not booking; a clinic appointment is not a meeting; a task is not a meeting.
		[InlineData("متى اجتماعي القادم مع فريق المبيعات؟")]
		[InlineData("احجز موعد لريم عند دكتور سامي بكرة الساعة 10")]
		[InlineData("create a task for Ahmed: call the supplier")]
		public void Nothing_is_planned(string text) => Assert.NotEqual("calendar.meeting", Reached(text));

		[Theory]
		[InlineData("احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10", "فريق المبيعات")]
		[InlineData("schedule a meeting with the sales team tomorrow at 10", "the sales team")]
		[InlineData("رتب اجتماع مع منى وكريم يوم الخميس الساعة 14:30", "منى وكريم")]
		[InlineData("book a meeting with Sara on Sunday at 9 about the budget", "Sara")]
		[InlineData("احجز اجتماع غدا الساعة 10", null)]
		public void The_attendees_are_the_words_after_with(string text, string? who) => Assert.Equal(who, CalendarMeetingAction.WhoIn(text));

		[Theory]
		[InlineData("book a meeting with Sara on Sunday at 9 about the budget", "the budget")]
		[InlineData("احجز اجتماع مع منى غدا الساعة 10 بخصوص ميزانية الربع الأول", "ميزانية الربع الأول")]
		[InlineData("احجز اجتماعًا مع فريق المبيعات غدًا الساعة 10", null)]
		public void The_subject_is_what_follows_about(string text, string? topic) => Assert.Equal(topic, CalendarMeetingAction.TopicIn(text));

		[Theory]
		[InlineData("احجز اجتماع مع منى غدا الساعة 10", 60)]
		[InlineData("احجز اجتماع مع منى غدا الساعة 10 لمدة نصف ساعة", 30)]
		[InlineData("احجز اجتماع مع منى غدا الساعة 10 لمدة ساعتين", 120)]
		[InlineData("book a meeting with Sara tomorrow at 9 for 45 minutes", 45)]
		public void The_length_is_an_hour_unless_said(string text, int minutes) => Assert.Equal(minutes, CalendarMeetingAction.MinutesIn(text));

		[Fact]
		public void It_takes_the_calendar_authority_and_its_page_exists()
		{
			var a = PageAiInstances.All<IPageAction>().First(x => x.Key == "calendar.meeting");
			Assert.Equal("create", a.Action);
			Assert.Equal(CrossBuy.BL.Platform.EntityRegistry.ScopeCalendar, a.Module);
			Assert.Contains(PageAiInstances.All<IPageAi>(), p => p.Page == a.Page);
		}
	}
}
