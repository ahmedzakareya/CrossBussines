using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg63 — a task screen says a refusal, or a send that failed, in red on the page (under its field, under the button
	// that saved, or in the screen's own refusal box), never in an error toast or a native alert(). The allow-list is EMPTY.
	public class TasksNoErrorToastTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		[Fact]
		public void No_task_screen_raises_an_error_toast()
		{
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", "Tasks"), "*.cshtml", SearchOption.AllDirectories))
			{
				// a native alert() is outside the theme too (Primary, sg63): the screen says it on the page
				var n = Regex.Matches(File.ReadAllText(f), @"CB\.toast\.error|toastr\.error|(?<![\w.])alert\(|window\.alert\(").Count;
				if (n > 0) hits.Add($"Tasks/{Path.GetFileName(f)}: {n}");
			}
			Assert.True(hits.Count == 0, "A task screen raises an error toast; say it in red on the page instead:\n" + string.Join("\n", hits));
		}

		[Fact]
		public void The_task_layout_loads_the_one_field_error_helper_before_the_screens_scripts()
		{
			var layout = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Shared", "_LayoutInventory.cshtml"));
			var helper = layout.IndexOf("~/Backend-assets/js/crossbuy-field-errors.js", StringComparison.Ordinal);
			var scripts = layout.IndexOf("RenderSectionAsync(\"Scripts\"", StringComparison.Ordinal);
			Assert.True(helper > 0, "_LayoutInventory does not load crossbuy-field-errors.js");
			Assert.True(scripts > helper, "the helper must load before the screens' own scripts");
			Assert.Single(Regex.Matches(layout, Regex.Escape("crossbuy-field-errors.js")));
		}

		[Fact]
		public void The_task_screens_own_refusal_box_is_red()
		{
			// sg64 (Primary): the checklist and dependency refusal box was drawn in the theme's primary blue; a refusal is red,
			// in the theme's danger tone, never a hard-coded colour
			var detail = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Tasks", "Detail.cshtml"));
			var i = detail.IndexOf("window.cbShowRefusal = function", StringComparison.Ordinal);
			Assert.True(i > 0, "Detail no longer has cbShowRefusal");
			var body = detail.Substring(i, Math.Min(1500, detail.Length - i));
			Assert.Contains("var tone = \"danger\";", body);
			Assert.DoesNotContain("\"primary\"", body);
		}
	}
}
