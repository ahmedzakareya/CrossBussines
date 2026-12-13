using System;
using System.Linq;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// ONE ASSISTANT FROM ANY SCREEN (IPageAssistant.ActElsewhereAsync). An order typed on the wrong screen
	// is sent to the screen that owns the act, and that screen is found by the act's Page. An act whose
	// Page has no IPageAi surface can never be sent anywhere — the order would fall through to the
	// question layer on every other screen, which is the defect this feature exists to end.
	public class PageAiElsewhereTests
	{
		[Fact]
		public void Every_act_belongs_to_a_screen_the_assistant_can_send_people_to()
		{
			var pages = PageAiInstances.All<IPageAi>().Select(p => p.Page).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var orphans = PageAiInstances.All<IPageAction>()
				.Where(a => !pages.Contains(a.Page))
				.Select(a => $"{a.Key} (page {a.Page})").ToList();

			Assert.True(orphans.Count == 0,
				"These acts name a page with no IPageAi surface, so an order for them said on any other "
				+ "screen has nowhere to be sent: " + string.Join(", ", orphans));
		}

		[Fact]
		public void Every_screen_an_order_can_be_sent_to_has_an_address()
		{
			var actPages = PageAiInstances.All<IPageAction>().Select(a => a.Page).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var noUrl = PageAiInstances.All<IPageAi>()
				.Where(p => actPages.Contains(p.Page) && (string.IsNullOrWhiteSpace(p.Url) || !p.Url.StartsWith("/", StringComparison.Ordinal)))
				.Select(p => p.Page).ToList();

			Assert.True(noUrl.Count == 0,
				"These screens hold acts but have no local URL to carry an order to: " + string.Join(", ", noUrl));
		}
	}
}
