using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossBuy.Models;
using CrossBuy.Models.Menu;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHERE A SCREEN IS, READ OFF THE PRODUCT — NOT TYPED BESIDE IT.
	//
	// The owner asked «وارد في المستقبل نغير طرق التسجيل او الاجراء نفسه يتغير، ايه الحل؟» — the
	// registration method may change, or the procedure itself may change; what then?
	//
	// Today every screen in the AI layer answers that question from memory. Twenty of them carry a
	// hand-typed pair:
	//
	//     public AskText Where => AskText.Of("المستشفى ← المرضى والاستقبال ← مكتب الاستقبال", "…");
	//     public string  Url   => "/Hospital/FrontDesk";
	//
	// Both were true the day they were typed. Nothing re-checks them. Move the screen, rename the
	// menu entry, tighten its guard — and the assistant goes on saying the old thing in a confident
	// voice, which is this layer's signature defect wearing yet another coat. Worse, it is the one
	// kind nobody reports, because an instruction that sends you to the wrong place reads as YOUR
	// mistake, not the system's.
	//
	// WHAT IS DECLARED AND WHAT IS DERIVED. A screen's IDENTITY has to be declared — there is no way
	// to infer which screen a given assistant belongs to, and guessing it would be exactly the sort
	// of confident invention this layer exists to prevent. So a page still names its controller and
	// action, and that is ALL it names. Everything else is read:
	//
	//     · the URL          — from the routing attributes the request itself is matched against
	//     · the menu path    — from MainMenu, the same structure the sidebar renders
	//     · the permission   — from the [XxxPerm] attribute the request actually passes through
	//
	// So a screen that moves takes its own answer with it, and nobody has to remember that this
	// layer exists while they are moving it.
	//
	// AND WHEN IT CANNOT BE FOUND, IT SAYS SO. A missing screen returns null rather than a plausible
	// guess at a URL. The caller then has a real choice — say nothing, or say "I do not know where
	// that is any more" — and the drift test fails loudly in the meantime. A fabricated path is the
	// one outcome that must never happen: it is indistinguishable from a working one until somebody
	// follows it.
	//
	// STATIC AND LAZY, NOT INJECTED. This is metadata about the assembly and nothing else — no
	// request state, no company, no authority decision. Making it a service would mean every page
	// taking a dependency to ask an unchanging question, and would make it invisible to the tests
	// that construct pages with an empty container.
	// =================================================================================================

	/// <summary>One screen the product serves, as the product itself describes it.</summary>
	/// <param name="Where">The menu path a person would follow, or null when the screen is not on a menu.</param>
	/// <param name="Module">The scope its guard checks, or null when the screen carries no module guard.</param>
	public sealed record ScreenEntry(
		string Controller,
		string Action,
		string Url,
		AskText? Where,
		string? Module,
		string? Permission);

	/// <summary>The one thing a page declares about itself: WHICH screen it is.</summary>
	/// <remarks>
	/// WHAT A PAGE SAYS, AND WHAT IT NO LONGER REPEATS. Before this, a page carried the screen's
	/// menu path and URL as literal text beside the question-answering code — two sentences that
	/// were true when typed and that nothing re-checked. Measuring the twenty against the product
	/// found four already wrong, including a KDS link (`/PosApp/Kitchen`) that routing does not
	/// serve at all: its controller is `[Route("pos")]`, so the screen is at `/pos/kitchen` and
	/// anyone who followed the assistant's link landed on the generic sign-in instead.
	///
	/// Now a page names the controller and action — the one fact nothing else can infer — and the
	/// path and URL are read from the menu and the routing table at the moment of asking.
	///
	/// WHEN THE SCREEN IS GONE, IT SAYS NOTHING RATHER THAN SOMETHING PLAUSIBLE. An empty URL and
	/// a plainly-worded "not on a menu" are both recoverable: a person sees there is no link and
	/// asks. A stale link is not recoverable, because it looks exactly like a working one until
	/// somebody follows it. `PageAiDriftTests` fails the build before either can ship.
	/// </remarks>
	public sealed class Screen
	{
		public string Controller { get; }
		public string Action { get; }

		private Screen(string controller, string action)
		{
			Controller = controller;
			Action = action;
		}

		public static Screen At(string controller, string action) => new(controller, action);

		/// <summary>The URL routing serves this screen at, or "" when nothing serves it.</summary>
		public string Url => ScreenDirectory.Url(Controller, Action) ?? "";

		/// <summary>The menu path to it, or a plain statement that it is not on a menu.</summary>
		public AskText Where => ScreenDirectory.Where(Controller, Action)
			?? AskText.Of("هذه الشاشة ليست ضمن القائمة", "This screen is not on the menu");
	}

	public static class ScreenDirectory
	{
		private static readonly Lazy<IReadOnlyList<ScreenEntry>> Entries = new(Build);

		/// <summary>Every screen found, for tests and for diagnostics.</summary>
		public static IReadOnlyList<ScreenEntry> All => Entries.Value;

		private static readonly Lazy<Dictionary<string, ScreenEntry>> ByKey = new(() =>
		{
			var map = new Dictionary<string, ScreenEntry>(StringComparer.OrdinalIgnoreCase);
			foreach (var e in Entries.Value) map[Key(e.Controller, e.Action)] = e;
			return map;
		});

		private static string Key(string controller, string action) => controller + "/" + action;

		/// <summary>The screen, or null — never a guess.</summary>
		public static ScreenEntry? For(string controller, string action)
			=> ByKey.Value.TryGetValue(Key(controller, action), out var e) ? e : null;

		/// <summary>The path to a screen, or null when it is not on any menu.</summary>
		public static AskText? Where(string controller, string action) => For(controller, action)?.Where;

		/// <summary>The screen's URL, or null when nothing serves it any more.</summary>
		public static string? Url(string controller, string action) => For(controller, action)?.Url;

		// -----------------------------------------------------------------------------------------

		private static IReadOnlyList<ScreenEntry> Build()
		{
			var menu = MenuPaths();
			var found = new List<ScreenEntry>();

			foreach (var c in Controllers())
			{
				var controller = c.Name.EndsWith("Controller", StringComparison.Ordinal)
					? c.Name[..^"Controller".Length] : c.Name;

				// A partial controller's methods are spread over several files; GetMethods on the
				// type sees them all, which is the point of asking the TYPE rather than the file.
				// Reading attributes loads their types, so ONE controller's missing attribute costs
				// that controller's screens and no others — same reason as Controllers() above.
				MethodInfo[] methods;
				string? prefix;
				try
				{
					prefix = c.GetCustomAttributes<RouteAttribute>()
						.Select(r => r.Template).FirstOrDefault();
					methods = c.GetMethods(BindingFlags.Public | BindingFlags.Instance);
				}
				catch { continue; }

				// TWO ROUTING WORLDS, AND THE CONTROLLER PICKS ONE. A `[Route]` on the class makes
				// every action attribute-routed and takes it OUT of the conventional table; without
				// one, the action is reached through `{controller}/{action}` and usually carries no
				// routing attribute at all.
				//
				// Reading only the attributes got this backwards in both directions at once: it
				// built `/StockBalances` for a conventional screen that is served at
				// `/Inventory/StockBalances`, and it skipped `Pos/MenuEngineering` entirely because
				// a conventional action had nothing on it to find. Both were visible only because
				// the twenty hand-written pairs disagreed — the measurement is why this is right.
				bool conventional = prefix == null;

				foreach (var m in methods)
				{
					if (m.DeclaringType != c || m.IsSpecialName) continue;

					List<Attribute> attrs;
					try { attrs = m.GetCustomAttributes().ToList(); }
					catch { continue; }

					if (attrs.OfType<NonActionAttribute>().Any()) continue;
					// A SCREEN IS SOMETHING YOU CAN BE SENT TO. A POST (or PUT/DELETE/PATCH) endpoint
					// is a destination for a form, never for a person, and naming one as "where this
					// is done" would send somebody to a page that cannot be opened.
					if (attrs.OfType<IActionHttpMethodProvider>()
							.SelectMany(h => h.HttpMethods ?? Enumerable.Empty<string>())
							.Any(v => !string.Equals(v, "GET", StringComparison.OrdinalIgnoreCase)))
						continue;
					if (!Returns(m)) continue;

					var template = attrs.OfType<IRouteTemplateProvider>()
						.Select(t => t.Template).FirstOrDefault(t => t != null);

					// An explicit template wins wherever it appears; it is the thing routing reads.
					// Otherwise a conventional action is at {controller}/{action} and an
					// attribute-routed one is at the controller's own prefix.
					var url = template != null
						? Join(conventional ? "" : prefix!, template)
						: conventional ? Join(controller, m.Name) : Join(prefix!, "");
					if (url.Length <= 1) continue;

					var guard = attrs.OfType<ModulePermAttributeBase>().FirstOrDefault();

					menu.TryGetValue(Key(controller, m.Name), out var where);
					found.Add(new ScreenEntry(controller, m.Name, url, where,
						guard?.PermissionScope, guard?.PermissionAction));
				}
			}

			return found;
		}

		/// <summary>Does this method answer a request at all?</summary>
		/// <remarks>
		/// A CONTROLLER'S PUBLIC METHODS ARE NOT ALL SCREENS. Without a routing attribute to go by,
		/// a conventional controller offers no other way to tell an action from a public helper, and
		/// listing a helper as a place a person can be sent is the fabricated path this file exists
		/// to prevent. What every action does have is a result to return.
		/// </remarks>
		private static bool Returns(MethodInfo m)
		{
			var r = m.ReturnType;
			if (r.IsGenericType && r.GetGenericTypeDefinition() == typeof(System.Threading.Tasks.Task<>))
				r = r.GetGenericArguments()[0];
			return typeof(IActionResult).IsAssignableFrom(r);
		}

		/// <summary>Every controller in this assembly, surviving a type that will not load.</summary>
		/// <remarks>
		/// ONE UNLOADABLE TYPE MUST NOT SILENCE EVERY ASSISTANT. `GetTypes()` throws outright when
		/// any type in the assembly fails to load — a missing optional dependency is enough — and
		/// this directory is read while answering a person's question. Throwing there would turn a
		/// loading problem in some unrelated corner of the product into "the assistant is broken",
		/// with nothing on screen to say which. `ex.Types` carries the ones that DID load, so the
		/// screens that can be described still are, and only the rest go missing.
		/// </remarks>
		private static IEnumerable<Type> Controllers()
		{
			Type?[] types;
			try { types = typeof(ScreenDirectory).Assembly.GetTypes(); }
			catch (ReflectionTypeLoadException ex) { types = ex.Types; }

			foreach (var t in types)
			{
				if (t == null || t.IsAbstract) continue;
				bool isController;
				try { isController = typeof(Controller).IsAssignableFrom(t); }
				catch { continue; }   // a half-loaded type cannot answer even this
				if (isController) yield return t;
			}
		}

		private static string Join(string prefix, string template)
		{
			var parts = (prefix + "/" + template).Split('/', StringSplitOptions.RemoveEmptyEntries);
			return "/" + string.Join("/", parts);
		}

		/// <summary>Controller/Action → the menu path, in both languages.</summary>
		/// <remarks>
		/// WALKED FROM THE SAME LISTS THE SIDEBAR RENDERS, so a renamed entry renames the
		/// assistant's answer in the same commit. The module's own name comes from the label map
		/// the notifications already use rather than a second table invented here.
		/// </remarks>
		private static Dictionary<string, AskText> MenuPaths()
		{
			var paths = new Dictionary<string, AskText>(StringComparer.OrdinalIgnoreCase);

			// ORDERED BY NAME, because reflection does not promise an order and the rule below is
			// "the first listing wins". Left unordered, a screen listed in two modules could be
			// described one way today and the other way after an unrelated edit — drift with no
			// edit behind it, which is worse than drift with one.
			var menus = typeof(MainMenu).GetMethods(BindingFlags.Public | BindingFlags.Static)
				.Where(m => m.ReturnType == typeof(List<MenuCategory>) && m.GetParameters().Length == 0)
				.OrderBy(m => m.Name, StringComparer.Ordinal)
				.Select(m =>
				{
					try { return (m.Name, Cats: (List<MenuCategory>)m.Invoke(null, null)!); }
					catch { return (m.Name, Cats: new List<MenuCategory>()); }
				})
				.ToList();

			// TWO PASSES, so a screen that is BOTH its own menu entry and somebody else's alias is
			// described as itself. An alias exists to light the parent up on a drill-down; reading
			// it as the drill-down's own location would send a person to the hub and call it the
			// place the work is done.
			foreach (var pass in new[] { false, true })
				foreach (var (name, cats) in menus)
				{
					var (moduleAr, moduleEn) = NotificationTypes.CategoryNamePair(name);

					foreach (var cat in cats)
						foreach (var item in cat.Items)
						{
							if (string.IsNullOrWhiteSpace(item.Controller)) continue;
							// A PLACEHOLDER IS NOT A PLACE. `Soon` items navigate to a fallback
							// screen, so naming one as the way to do something sends a person
							// somewhere that cannot do it.
							if (item.Soon) continue;

							var actions = pass
								? (IEnumerable<string>)item.Aliases
								: new[] { item.Action };

							foreach (var action in actions)
							{
								if (string.IsNullOrWhiteSpace(action)) continue;
								var key = Key(item.Controller, action);
								if (paths.ContainsKey(key)) continue;   // first listing wins

								paths[key] = AskText.Of(
									Path("←", moduleAr, cat.LabelAr, item.LabelAr),
									Path("→", moduleEn, cat.LabelEn, item.LabelEn));
							}
						}
				}

			// THE EMPLOYEE PORTAL IS A SECOND MENU. Its sidebar is written in _LayoutPeople, not in MainMenu,
			// so a People screen was a URL with no path and its assistant could not say where it lives.
			foreach (var (action, ar, en) in PortalSidebar)
			{
				var key = Key("People", action);
				if (!paths.ContainsKey(key))
					paths[key] = AskText.Of(Path("←", PortalAr, ar), Path("→", PortalEn, en));
			}
			return paths;
		}

		/// <summary>The employee-portal sidebar entries an assistant lives on, with the sidebar's own labels.</summary>
		/// <remarks>
		/// Declared rather than read, because the sidebar is markup. Held to it by
		/// ScreenDirectoryPortalTests: every entry here must be a link in _LayoutPeople, so a renamed or removed
		/// sidebar item fails a test instead of leaving the assistant describing a place that is gone.
		/// The labels are _LayoutPeople's resx values for "People" and the item.
		/// </remarks>
		public const string PortalAr = "الخدمة الذاتية";
		public const string PortalEn = "People";
		public static readonly IReadOnlyList<(string Action, string Ar, string En)> PortalSidebar = new[]
		{
			("Leaves", "الإجازات", "Leaves"),
		};

		/// <summary>«المستشفى ← المرضى والاستقبال ← مكتب الاستقبال» — skipping any part that is blank.</summary>
		/// <remarks>
		/// THE ARROW FOLLOWS THE READER, NOT THE DATA. Arabic reads right to left, so a path that
		/// descends into a menu points LEFT on an Arabic screen and RIGHT on an English one. One
		/// separator for both would have the English arrow pointing back the way it came — which
		/// is what the twenty hand-written pairs already got right, each in its own language, and
		/// what a single derived separator would have quietly undone across all of them at once.
		/// </remarks>
		private static string Path(string arrow, params string?[] parts) =>
			string.Join($" {arrow} ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
	}
}
