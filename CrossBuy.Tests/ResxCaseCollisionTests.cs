using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg74 — two keys in one .resx that differ only by letter case collide: resgen keeps the first and drops the second,
	// so a screen asking for the second shows the raw English key (or the first key's words). An exact duplicate is the
	// same trap. Every .resx under CrossBuy/Resources holds each key once, whatever its case. No allow-list.
	// ==========================================================================================
	public class ResxCaseCollisionTests
	{
		private static readonly Regex DataName = new("<data name=\"([^\"]*)\"", RegexOptions.Compiled);

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		[Fact]
		public void No_resource_file_holds_a_key_twice_or_two_keys_that_differ_only_by_case()
		{
			var resources = Path.Combine(Root(), "CrossBuy", "Resources");
			var files = Directory.GetFiles(resources, "*.resx", SearchOption.AllDirectories);
			Assert.True(files.Length > 500, "the resource tree was not found");
			var found = new List<string>();
			foreach (var f in files)
			{
				var names = DataName.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value).ToList();
				foreach (var g in names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
					found.Add(Path.GetRelativePath(resources, f) + ": " + string.Join(" | ", g.Select(n => "\"" + n + "\"")));
			}
			Assert.True(found.Count == 0, "keys that collide (resgen keeps only the first):\n" + string.Join("\n", found));
		}
	}
}
