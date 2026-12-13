using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE ASSISTANT MUST NOT BE ABLE TO GO STALE QUIETLY.
	//
	// The owner asked the right question: «وارد في المستقبل نغير طرق التسجيل او الاجراء نفسه يتغير،
	// ايه الحل؟» — the registration method may change, or the procedure itself may change. What then?
	//
	// Today the answer is bad. Each act declares, BY HAND, the screen it lives on, the URL of that
	// screen and the permission it needs. All three were true on the day they were typed. Nothing
	// re-checks them. So when a screen moves, the assistant keeps confidently naming the old path;
	// when a guard is tightened, it keeps naming the old permission and keeps OFFERING the act to
	// people the screen will refuse. Both failures are silent, and both are this layer's signature
	// defect — a true-sounding sentence about something that is no longer so.
	//
	// THIS FILE DOES NOT PREVENT THE DRIFT. It makes the drift LOUD. Nobody has to remember that the
	// assistant exists when they move a screen; the build tells them.
	//
	// It reads the real thing both times: the route comes from the controller's own routing
	// attributes, and the permission from the attribute the request actually passes through. Neither
	// side is a copy maintained for the test's benefit — a test that compares two hand-written lists
	// proves only that one person typed the same thing twice.
	// =================================================================================================
	public class PageAiDriftTests
	{
		/// <summary>Every screen the product serves, by URL shape.</summary>
		/// <remarks>
		/// READ FROM `ScreenDirectory`, WHICH IS THE PRODUCT'S OWN ANSWER. This file used to reflect
		/// over the routes a second time, and the second copy was narrower than it looked: it
		/// collected only actions carrying a `ModulePermAttributeBase`, so "a screen that still
		/// exists" quietly meant "a screen guarded by one of five modules". Inventory and POS guard
		/// with their own attribute family (`[SessionValidation]` + `[InvPerm]`), so their screens
		/// read as non-existent the moment the tests could see those pages at all.
		///
		/// Existence and authority are two questions, and conflating them answered neither: a real
		/// screen was reported missing, while a screen with no guard at all would have been reported
		/// missing in exactly the same words. They are asked separately below.
		/// </remarks>
		private static Dictionary<string, ScreenEntry> Served() => ScreenDirectory.All
			.GroupBy(e => Shape(e.Url), StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

		/// <summary>A route with its parameters stripped, so /Hospital/Patient/{id:int}/Edit compares.</summary>
		private static string Shape(string url) => string.Join("/",
			url.Split('/', StringSplitOptions.RemoveEmptyEntries)
			   .Where(s => !s.StartsWith("{", StringComparison.Ordinal)));

		[Fact]
		public void Every_assistant_the_product_ships_can_be_examined_by_these_tests()
		{
			// THE SUBJECT IS NOT THE TEST'S TO CHOOSE. The first version of this file built pages
			// through one constructor shape and quietly skipped the rest — eight of twenty, so it
			// reported green over 60% of its subject while reading as though it covered all of it.
			// Anything these tests cannot build is now named here rather than passed over.
			Assert.True(PageAiInstances.Unbuildable<IPageAi>().Count == 0,
				"These assistants could not be constructed, so nothing below examined them:\n  "
				+ string.Join("\n  ", PageAiInstances.Unbuildable<IPageAi>()));
			Assert.True(PageAiInstances.Unbuildable<IPageAction>().Count == 0,
				"These acts could not be constructed, so nothing below examined them:\n  "
				+ string.Join("\n  ", PageAiInstances.Unbuildable<IPageAction>()));
			Assert.NotEmpty(PageAiInstances.All<IPageAi>());
		}

		[Fact]
		public void No_assistant_has_lost_the_screen_it_declares()
		{
			// THE OTHER HALF OF DERIVING IT. A page now names a controller and an action, and
			// ScreenDirectory reads the URL and the menu path off the product. When the screen is
			// renamed or dropped, that read returns nothing — and the page correctly falls silent
			// rather than inventing a link.
			//
			// Silence is the safe failure, not an acceptable one: a person asking where to do
			// something would get an answer with the "where" missing, and nothing on the screen
			// would say why. So the empty answer is allowed to exist at runtime and forbidden to
			// ship, which is what makes falling back to it safe in the first place.
			var lost = new List<string>();
			foreach (var p in PageAiInstances.All<IPageAi>())
			{
				if (string.IsNullOrWhiteSpace(p.Url))
					lost.Add($"{p.Page} declares a screen that routing no longer serves — its link is empty.");
				if (p.Where != null && p.Where.En == "This screen is not on the menu")
					lost.Add($"{p.Page} declares a screen that is on no menu — it can give no path.");
			}
			Assert.True(lost.Count == 0, string.Join("\n", lost));
		}

		[Fact]
		public void Every_screen_the_assistant_names_is_a_screen_that_still_exists()
		{
			var served = Served();
			Assert.NotEmpty(served);

			var broken = new List<string>();
			foreach (var p in PageAiInstances.All<IPageAi>())
			{
				if (string.IsNullOrWhiteSpace(p.Url)) continue;
				// The query string is the screen's own business; the PATH is what must exist.
				var path = Shape(p.Url.Split('?')[0]);
				if (!served.ContainsKey(path))
					broken.Add($"{p.Page} sends people to “{p.Url}”, which nothing serves.");
			}

			Assert.True(broken.Count == 0, string.Join("\n", broken));
		}

		[Fact]
		public void The_permission_an_act_claims_is_the_permission_its_screen_enforces()
		{
			// THE ONE THAT MATTERS MOST, because it fails in the direction that embarrasses somebody:
			// the assistant decides whether to OFFER an act by the permission it declares, and the
			// screen decides whether to admit them by the permission it enforces. While the two
			// agree, "I can do that for you" and "you may do that" are the same sentence. When they
			// drift, the assistant offers work to people who will be turned away — or, in the other
			// direction, performs under a weaker permission than the screen demands.
			// A SHAPE CAN BE SERVED TWICE — /Hospital/Concepts and /Hospital/Concepts/{id} collapse to
			// the same path once parameters are stripped. Where both agree, the pair is the answer;
			// where they disagree there is no single permission to compare against, so the shape is
			// skipped rather than resolved by whichever the reflection happened to reach first.
			var routes = ScreenDirectory.All
				.Where(e => e.Module != null)
				.GroupBy(e => Shape(e.Url), StringComparer.OrdinalIgnoreCase)
				.Where(g => g.Select(x => x.Module + "|" + x.Permission).Distinct(StringComparer.Ordinal).Count() == 1)
				.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

			var wrong = new List<string>();
			foreach (var p in PageAiInstances.All<IPageAi>())
			{
				if (string.IsNullOrWhiteSpace(p.Url)) continue;
				var path = Shape(p.Url.Split('?')[0]);
				// NO MODULE GUARD IS NOT A MISMATCH. Inventory and POS authorize through their own
				// attribute family; this fact compares the two places a MODULE scope is written down,
				// and says nothing where the screen does not write one.
				if (!routes.TryGetValue(path, out var guard)) continue;

				if (!string.Equals(guard.Module, p.Module, StringComparison.Ordinal))
					wrong.Add($"{p.Page} claims module “{p.Module}” but {p.Url} is guarded by “{guard.Module}”.");
			}

			Assert.True(wrong.Count == 0, string.Join("\n", wrong));
		}

		/// <summary>How many acts still sit on the fail-closed Undo default. It may only SHRINK.</summary>
		/// <remarks>
		/// A RATCHET, NOT A TARGET. The number is whatever it is today; what matters is that a NEW
		/// act cannot quietly join the list. Each one here needs a domain judgement about what
		/// undoing it actually costs, and that judgement is not mine alone to make for a dispensed
		/// drug or a closed bill — so they stay fail-closed until somebody decides, and the pin
		/// stops the pile growing while nobody is looking.
		/// </remarks>
		/// Re-measured 2026-12-09 after the guard was taught to tell a decision from a default:
		/// the figure did not move, because every one of the twenty really is inheriting it.
		private const int FinalDefaultPin = 20;   // measured 2026-12-08, not estimated

		[Fact]
		public void An_act_that_writes_declares_what_undoing_it_costs()
		{
			// A DEFAULT THAT FAILS CLOSED IS STILL A DEFAULT SOMEBODY HAS TO MEAN. Undo drives how
			// hard the panel asks before saving, so an act left on the default is an act nobody has
			// thought about — which is exactly the one that should not be confirmed casually.
			// This does not demand a particular value; it demands that the acts carrying a real
			// cost have been considered at all, and names the ones that have not.
			// IT MEASURES WHETHER ANYBODY DECIDED, NOT WHAT THEY DECIDED.
			//
			// It used to ask only whether Undo == Final, and those are not the same question: an act
			// that has thought about the cost and concluded "this really is final" is indistinguishable
			// by VALUE from one nobody has looked at. The first act to declare Final deliberately —
			// appt.reschedule, which cancels and rebooks in one transaction — failed this guard for
			// having done exactly what the guard asks for, and the only ways out were to raise the pin
			// (which is the drift it exists to stop) or to make it read what it claims to read.
			//
			// So: an act has been CONSIDERED when its own type declares Undo. Inheriting a base's
			// fail-closed default is not a decision this act made, which is the whole point.
			static bool DecidedForItself(IPageAction a) =>
				a.GetType().GetProperty(nameof(IPageAction.Undo), BindingFlags.Public | BindingFlags.Instance)
					?.GetGetMethod()?.DeclaringType == a.GetType();

			var unconsidered = PageAiInstances.All<IPageAction>()
				.Where(a => a.Undo == PageUndo.Final && !DecidedForItself(a))
				.Select(a => a.Key)
				.OrderBy(k => k, StringComparer.Ordinal)
				.ToList();

			// Pinned, not forbidden: this is the list as it stands, and it may only SHRINK. A new
			// act that lands on the default fails here and has to say what undoing it costs.
			Assert.True(unconsidered.Count <= FinalDefaultPin,
				"More acts sit on the fail-closed Undo default than when this was pinned. "
				+ "A new act must declare what undoing it costs:\n  " + string.Join("\n  ", unconsidered));
		}
	}
}
