using System;
using System.IO;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// The employee portal's sidebar is markup (_LayoutPeople), not MainMenu, so ScreenDirectory declares the portal
	// entries an assistant lives on. These hold that declaration to the markup: an entry the sidebar no longer links
	// to would have the assistant describe a place that is gone.
	public class ScreenDirectoryPortalTests
	{
		private static string RepoRoot()
		{
			var env = Environment.GetEnvironmentVariable("CROSSBUY_REPO_ROOT");
			if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "CrossBuy.sln"))) return env;
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			return dir?.FullName ?? throw new InvalidOperationException("CrossBuy.sln not found above " + AppContext.BaseDirectory);
		}

		[Fact]
		public void Every_declared_portal_entry_is_a_link_in_the_portal_sidebar()
		{
			var layout = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Views", "Shared", "_LayoutPeople.cshtml"));
			foreach (var (action, _, _) in ScreenDirectory.PortalSidebar)
				Assert.True(layout.Contains($"Url.Action(\"{action}\", \"People\")", StringComparison.Ordinal),
					$"People/{action} is declared as a portal menu entry but _LayoutPeople no longer links to it.");
		}

		[Fact]
		public void A_declared_portal_entry_has_a_path()
		{
			foreach (var (action, ar, en) in ScreenDirectory.PortalSidebar)
			{
				var where = ScreenDirectory.Where("People", action);
				Assert.NotNull(where);
				Assert.Contains(ar, where!.Ar);
				Assert.Contains(en, where.En);
			}
		}
	}
}
