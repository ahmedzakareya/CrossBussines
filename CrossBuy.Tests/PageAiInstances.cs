using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// A GUARD THAT SILENTLY SKIPS WHAT IT CANNOT BUILD IS NOT A GUARD.
	//
	// The drift tests construct each assistant and read what it declares. The first version of that
	// construction accepted ONE constructor shape — `(IServiceProvider, IBusinessContextAccessor)` —
	// and `continue`d past everything else. Twelve of the twenty pages have that shape. The other
	// eight take their own services (`IFoodSafetyService`, `CrossDbContext`, a sibling page), so they
	// were skipped, and skipped silently: the test reported green over a set it had chosen itself.
	//
	// That is the same defect the whole AI layer keeps producing — a true statement about a smaller
	// subject than the one anybody was asking about. A drift test that covers 60% of the pages while
	// reading as though it covers all of them is worse than one that covers none, because it is
	// trusted.
	//
	// WHY NULLS ARE SAFE HERE. These tests read only DECLARATIONS — `Page`, `Url`, `Where`, `Module`,
	// `Key`, `Undo`. None of them touches a dependency; a page's services are used when it answers a
	// question, which no test here asks it to do. So a dependency that cannot be built is passed as
	// null, and the page is still able to say where it lives.
	//
	// A constructor that REFUSES null (several guard their arguments) is the one case null cannot
	// cover, so a dependency inside the product's own assembly is built recursively first and null is
	// only the fallback. `HospitalPage(FrontDeskPage)` throws on null and is reached this way.
	//
	// AND IF A PAGE STILL CANNOT BE BUILT, IT IS NAMED. `Unbuildable` carries them out so a test can
	// FAIL on them rather than quietly shrink its own subject again.
	// =================================================================================================
	internal static class PageAiInstances
	{
		private sealed class NoContext : IBusinessContextAccessor
		{
			public System.Threading.Tasks.Task<BusinessContext> GetCurrentAsync(
				System.Threading.CancellationToken ct = default)
				=> throw new InvalidOperationException("no business context in a drift test");
			public System.Threading.Tasks.Task<BusinessContext?> TryGetCurrentAsync(
				System.Threading.CancellationToken ct = default)
				=> System.Threading.Tasks.Task.FromResult<BusinessContext?>(null);
		}

		private static IServiceProvider Sp => new ServiceCollection().BuildServiceProvider();

		/// <summary>Every implementation of <typeparamref name="T"/> the product ships, built.</summary>
		public static IReadOnlyList<T> All<T>() where T : class => Build<T>().Built;

		/// <summary>The ones that could not be built — a test should fail rather than skip these.</summary>
		public static IReadOnlyList<string> Unbuildable<T>() where T : class => Build<T>().Failed;

		private static (List<T> Built, List<string> Failed) Build<T>() where T : class
		{
			var built = new List<T>();
			var failed = new List<string>();

			foreach (var t in typeof(IPageAi).Assembly.GetTypes()
						.Where(t => !t.IsAbstract && !t.IsInterface && typeof(T).IsAssignableFrom(t))
						.OrderBy(t => t.FullName, StringComparer.Ordinal))
			{
				var made = Make(t, 0);
				if (made is T ok) built.Add(ok);
				else failed.Add(t.FullName ?? t.Name);
			}
			return (built, failed);
		}

		/// <summary>Build one type, filling each argument with the best thing available.</summary>
		private static object? Make(Type t, int depth)
		{
			if (depth > 3) return null;   // a dependency chain this deep is not a page declaring itself

			// GREEDIEST FIRST. A page with an optional second constructor usually declares less
			// through the smaller one; taking the widest gives the object its real shape.
			foreach (var ctor in t.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
						.OrderByDescending(c => c.GetParameters().Length))
			{
				var args = ctor.GetParameters().Select(p => Argument(p.ParameterType, depth)).ToArray();
				try { return ctor.Invoke(args); }
				catch { /* try a narrower constructor */ }
			}
			return null;
		}

		private static object? Argument(Type want, int depth)
		{
			if (want == typeof(IServiceProvider)) return Sp;
			if (want == typeof(IBusinessContextAccessor)) return new NoContext();

			// A concrete type of the product's own is worth trying to build — that is how a page
			// that composes a sibling page gets a real one instead of a null it would reject.
			if (want.IsClass && !want.IsAbstract && want.Assembly == typeof(IPageAi).Assembly)
			{
				try { var made = Make(want, depth + 1); if (made != null) return made; }
				catch { /* fall through to null */ }
			}

			if (want.IsValueType) return Activator.CreateInstance(want);
			return null;
		}
	}
}
